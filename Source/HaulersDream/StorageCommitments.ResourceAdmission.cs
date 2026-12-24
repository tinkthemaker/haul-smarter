using System;
using System.Collections.Generic;
using HaulersDream.Core;
using RimWorld;
using Verse;
using Verse.AI;

namespace HaulersDream
{
    internal static partial class StorageCommitments
    {
        internal enum ResourceAllowance { Unsupported, Observed, Deferred }

        [ThreadStatic] private static int resourceTransferDepth;
        // A split/merge callback can query storage after the source changed but before its actual
        // recipient is known. No positive allocation is justified in that synchronous interval.
        internal static IDisposable BeginResourceTransfer()
        {
            resourceTransferDepth++;
            return new ResourceTransferScope();
        }

        private sealed class ResourceTransferScope : IDisposable
        {
            private bool disposed;
            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                resourceTransferDepth--;
            }
        }

        private static IEnumerable<StorageClaimRow> ResourceClaimOrder(StorageClaimRow[] rows)
        {
            // Attribute exact active work before unconverted retained-inventory rows. Otherwise an
            // older def-wide row can spend its quantity on the new source instead of its old cargo.
            foreach (var row in rows) { StorageProgressWork.Charge(StorageWorkKind.Attribution); if (row.WorkOwner != null) yield return row; }
            foreach (var row in rows) { StorageProgressWork.Charge(StorageWorkKind.Attribution); if (row.WorkOwner == null) yield return row; }
        }

        private static IEnumerable<StorageParcelEvidence.Entry> ResourceParcelOrder(
            List<StorageParcelEvidence.Entry> entries, bool native)
        {
            // A duplicate source may already be reserved without being admitted. Actual native
            // hands consume this activation's amount before any pending source, regardless of ID.
            if (native) foreach (var entry in entries) { StorageProgressWork.Charge(StorageWorkKind.Attribution); if (entry.Held) yield return entry; }
            foreach (var entry in entries) { StorageProgressWork.Charge(StorageWorkKind.Attribution); if (!native || !entry.Held) yield return entry; }
        }

        private static bool SameResourceParcel(ResourceResponsibility portion, Pawn pawn, Thing subject)
            => ReferenceEquals(portion.Row.Pawn, pawn) && ReferenceEquals(portion.Entry.Subject, subject);

        private static bool UnresolvedResourceBlocks(ResourceResponsibilitySnapshot snapshot,
            ISlotGroup group, Pawn pawn, Thing subject)
        {
            foreach (var portion in snapshot.Portions)
                if (ReferenceEquals(portion.Row.Group, UnresolvedHeldDestination)
                    && portion.Row.WorkOwner is HeldCargoOwner unresolved
                    && ReferenceEquals(unresolved.CandidateGroup, group)
                    && !(portion.Entry.Held && SameResourceParcel(portion, pawn, subject))) return true;
            return false;
        }

        // Shared by immediate admission and the synchronous native search view. Exact bulk/
        // retained owners, full physical quantities and destination restrictions stay identical.
        private static StorageAllocationObservationDemand PriorResourceDemand(ResourceResponsibility portion)
        {
            object exact = portion.Row.WorkOwner is BulkParcelOwner || portion.Row.WorkOwner is HeldCargoOwner
                ? portion.Row.WorkOwner : null;
            var entry = portion.Entry;
            return new StorageAllocationObservationDemand(exact ?? (object)entry.OwnerJob ?? portion.Row.Pawn,
                exact ?? entry.Subject, entry.Subject, (Pawn)portion.Row.Pawn, portion.Units,
                StorageFilterContext.Unload, entry.Destination, entry.OwnerJob, startsRefill: false);
        }

        // Reconstruct physical allocations from the one authoritative intent ledger and fresh
        // exact parcels. The scratch allocation never survives the observation that justifies it.
        // Existing quantities are protected; exact destinations stay in their eligibility.
        // Fresh tentative placements may be rematched only if all those quantities survive.
        // This permits a real deposit to replace a vacancy with its actual compatible stack without
        // retaining a second stale snapshot of the world or publishing during a work-giver probe.
        internal static ResourceAllowance ResourceUnitsFor(Pawn pawn, ISlotGroup group, Thing subject,
            int desired, IntVec3? destination, Job ownJob, out int allowed)
        {
            allowed = 0;
            // A deferred reader result is too late if policy/custody was already read here.
            if (!UnityData.IsInMainThread) return ResourceAllowance.Deferred;
            if (ResourceQueriesBlocked()) return ResourceAllowance.Deferred;
            if (!ActiveOn(pawn?.Map)) return ResourceAllowance.Unsupported;
            object owner = (object)ownJob ?? pawn;
            var request = new StorageAllocationObservationDemand(owner, subject, subject, pawn, desired,
                StorageFilterContext.Unload, destination, ownJob, startsRefill: !IsDelivering(pawn, subject));
            return ResourceUnitsFor(pawn, group, request, null, null, out allowed);
        }

        // Explicit bulk commands have their own established master/map setting boundary. This
        // purely observational overload is also used by those callers after their command gate.
        internal static ResourceAllowance ResourceUnitsFor(Pawn pawn, ISlotGroup group,
            StorageAllocationObservationDemand requested, IReadOnlyList<StorageAllocationObservationDemand> planned,
            IReadOnlyList<IntVec3> preferredCells, out int allowed)
            => ResourceUnitsForLoad(pawn, group, requested, planned, preferredCells, null, out allowed);

        internal static ResourceAllowance ResourceUnitsForLoad(Pawn pawn, ISlotGroup group,
            StorageAllocationObservationDemand requested, IReadOnlyList<StorageAllocationObservationDemand> planned,
            IReadOnlyList<IntVec3> preferredCells, LoadRecoveryTicket ticket, out int allowed)
        {
            allowed = 0;
            if (!UnityData.IsInMainThread || ResourceQueriesBlocked(ticket)) return ResourceAllowance.Deferred;
            if (StorageProgressWork.ActiveFor(pawn?.Map) != null)
            {
                try
                {
                    var status = NearbyOrFullUnits(pawn, group, requested, planned, preferredCells, ticket, out allowed);
                    if (status == ResourceAllowance.Deferred) StorageProgressWork.NeedDiscovery(pawn?.Map, group, "admission-deferred");
                    return status;
                }
                catch (StorageWorkExhausted)
                { StorageProgressWork.NeedDiscovery(pawn?.Map, group, "admission-work"); return ResourceAllowance.Deferred; }
            }
            using (var work = StorageProgressWork.Begin(pawn?.Map, group, StorageWorkLane.Mandatory, "immediate-admission"))
            using (StorageProgressWork.Enter(work))
            {
                try
                {
                    var status = NearbyOrFullUnits(pawn, group, requested, planned, preferredCells, ticket, out allowed);
                    if (status == ResourceAllowance.Deferred) StorageProgressWork.NeedDiscovery(pawn?.Map, group, "admission-deferred");
                    return status;
                }
                catch (StorageWorkExhausted)
                { StorageProgressWork.NeedDiscovery(pawn?.Map, group, "admission-work"); return ResourceAllowance.Deferred; }
            }
        }

        // The first, cheap look reads this many cells, and stops at this many possible cells per parcel. Checking a
        // parcel against a cell is the expensive part, and a hauler can carry two dozen parcels.
        private const int QuickCells = 64;
        private const int QuickChoices = 3;

        // Look at a few cells first. If everything already promised AND this whole request fit in those, they fit
        // in the full storage too, since more cells and choices can only add room; so a complete yes from the small look is
        // final. Any other answer (partly, no, or unsure) is decided by the full look exactly as before.
        // The full look costs several milliseconds and one hauling decision can ask dozens of times.
        private static ResourceAllowance NearbyOrFullUnits(Pawn pawn, ISlotGroup group,
            StorageAllocationObservationDemand requested, IReadOnlyList<StorageAllocationObservationDemand> planned,
            IReadOnlyList<IntVec3> preferredCells, LoadRecoveryTicket ticket, out int allowed)
        {
            var status = ResourceUnitsForLoadCore(pawn, group, requested, planned, preferredCells, ticket, true, out allowed);
            return status == ResourceAllowance.Observed && allowed >= requested.Units ? status
                : ResourceUnitsForLoadCore(pawn, group, requested, planned, preferredCells, ticket, false, out allowed);
        }

        private static StorageAllocationObservationLimits QuickLimits(StorageAllocationObservationLimits full)
            => new StorageAllocationObservationLimits(full.Members, QuickCells, full.GridThings, full.Predicates, full.Demands,
                choicesPerDemand: QuickChoices);

        // The more parcels are promised, the fewer cells the ordinary look can afford: with 46 parcels it saw only 16
        // cells, could not place them all, and refused every pawn. Looking at many cells but only a few choices per
        // parcel costs about the same and scales with large mixed loads.
        private const int CrowdedDemands = 12;
        private const int FewestChoices = 6;
        private static StorageAllocationObservationLimits RoomyLimits(StorageAllocationObservationLimits full, int demands)
            => demands <= CrowdedDemands ? full : new StorageAllocationObservationLimits(full.Members, full.Cells,
                full.GridThings, full.Predicates, full.Demands, full.StartMember, full.StartCell,
                Math.Max(FewestChoices, full.Predicates / (demands * 24)));

        // A pawn's chosen cell can stop working while it is on its way (filled, reserved, burning). It will then use
        // another cell of the same storage, so its promise needs room somewhere here, not in that one cell. Holding
        // on to the dead cell made the promise impossible to keep, which refused every other hauler until it arrived.
        private static StorageAllocationObservationResult ObservePromises(Map map, ISlotGroup group,
            List<StorageAllocationObservationDemand> demands, StorageAllocationObservationLimits limits,
            IReadOnlyList<IntVec3> preferred, LoadRecoveryTicket ticket, Func<int, bool> isPromise)
        {
            var observation = StorageAllocationObservation.ObserveForLoad(map, group, demands, limits, preferred, ticket);
            if (observation.Invalidated || !observation.CertifiedSubset || observation.Requests.Count != demands.Count)
                return observation;
            bool changed = false;
            for (int i = 0; i < demands.Count; i++)
            {
                var demand = demands[i];
                if (!demand.Destination.HasValue || !isPromise(i) || observation.Requests[i].EligibleCells.Count > 0) continue;
                demands[i] = new StorageAllocationObservationDemand(demand.Owner, demand.Parcel, demand.Subject, demand.Pawn,
                    demand.Units, demand.Context, null, demand.OwnJob, demand.PriorityFloor, demand.RequireBetterPriority,
                    demand.StartsRefill);
                changed = true;
            }
            return changed ? StorageAllocationObservation.ObserveForLoad(map, group, demands, limits, preferred, ticket)
                : observation;
        }

        // Exact destinations must be read; remembered cells only help, so they fill up to half of what is left.
        private static List<IntVec3> QuickPreferred(List<IntVec3> required, List<IntVec3> hints)
        {
            var result = new List<IntVec3>();
            foreach (var cell in required) if (!result.Contains(cell)) result.Add(cell);
            int room = Math.Max(0, QuickCells - result.Count) / 2;
            for (int i = 0; i < hints.Count && room > 0; i++)
                if (!result.Contains(hints[i])) { result.Add(hints[i]); room--; }
            return result;
        }

        private static ResourceAllowance ResourceUnitsForLoadCore(Pawn pawn, ISlotGroup group,
            StorageAllocationObservationDemand requested, IReadOnlyList<StorageAllocationObservationDemand> planned,
            IReadOnlyList<IntVec3> preferredCells, LoadRecoveryTicket ticket, bool quick, out int allowed)
        {
            allowed = 0;
            if (!UnityData.IsInMainThread) return ResourceAllowance.Deferred;
            if (ResourceQueriesBlocked(ticket)) return ResourceAllowance.Deferred;
            var map = pawn?.Map;
            var subject = requested?.Subject;
            if (seamDisabled) return ResourceAllowance.Unsupported;
            if (map == null || group == null || subject?.def?.category != ThingCategory.Item
                || !ReferenceEquals(requested.Pawn, pawn))
                return ResourceAllowance.Unsupported;
            if (resourceTransferDepth > 0) return ResourceAllowance.Deferred;
            if (requested.Units <= 0) return ResourceAllowance.Observed;

            var demands = new List<StorageAllocationObservationDemand>();
            var work = StorageProgressWork.ActiveFor(map);
            var progress = work?.Owner.Queue.Get(group);
            if (progress != null) work.Owner.Members(group, progress);
            var hints = progress == null ? new List<IntVec3>() : work.Owner.Hints(progress);
            var preferred = quick ? new List<IntVec3>() : hints;
            if (preferredCells != null) preferred.AddRange(preferredCells);
            if (requested.Destination.HasValue && !preferred.Contains(requested.Destination.Value))
                preferred.Add(requested.Destination.Value);
            var replacements = new List<StorageAllocationObservationDemand> { requested };
            if (planned != null)
                foreach (var request in planned)
                    if (request != null && ReferenceEquals(request.Pawn, pawn)) replacements.Add(request);
            var responsibility = ObserveResourceResponsibilitiesForLoad(map, ticket);
            // A marker is not proof that native exclusivity can coexist with numeric owners.
            // Its exact physical owner retains the immediate, freshly observed delivery path.
            if (UnresolvedResourceBlocks(responsibility, group, pawn, subject)) return ResourceAllowance.Deferred;
            if (!responsibility.Current) return ResourceAllowance.Deferred;
            if (quick)
            {
                // Cargo already in hand is settled by its own full reading below; never pay for that twice.
                foreach (var portion in responsibility.Portions)
                    if (portion.Entry.Held && ReferenceEquals(portion.Row.Group, group)
                        && SameResourceParcel(portion, pawn, subject)) return ResourceAllowance.Deferred;
            }
            else if ((planned == null || planned.Count == 0)
                && TryHeldDeliveryAllowance(pawn, group, requested, responsibility, preferred, ticket,
                    out ResourceAllowance deliveryStatus, out allowed)) return deliveryStatus;
            foreach (var portion in responsibility.Portions)
            {
                var row = portion.Row;
                if (!ReferenceEquals(row.Group, group)) continue;
                var carrier = (Pawn)row.Pawn;
                var entry = portion.Entry;
                bool replacing = false;
                if (ReferenceEquals(carrier, pawn))
                    foreach (var request in replacements)
                        if (request.Parcel is BulkParcelOwner || request.Parcel is HeldCargoOwner
                            ? ReferenceEquals(row.WorkOwner, request.Parcel)
                            : ReferenceEquals(entry.Subject, request.Subject)) { replacing = true; break; }
                if (replacing) continue;
                demands.Add(PriorResourceDemand(portion));
                if (entry.Destination.HasValue && !preferred.Contains(entry.Destination.Value))
                    preferred.Add(entry.Destination.Value);
            }
            if (!responsibility.Current) return ResourceAllowance.Deferred;
            int existingCount = demands.Count;
            if (planned != null) demands.AddRange(planned);
            int requestedIndex = demands.Count;
            demands.Add(requested);
            var limits = work == null ? new StorageAllocationObservationLimits() : StorageProgressWork.Limits(progress);
            if (quick)
            {
                foreach (var demand in demands)
                    if (demand?.Destination is IntVec3 exact) preferred.Add(exact);
                preferred = QuickPreferred(preferred, hints);
                if (preferred.Count > QuickCells) return ResourceAllowance.Deferred;
                limits = QuickLimits(limits);
            }
            else limits = RoomyLimits(limits, demands.Count);
            var observation = ObservePromises(map, group, demands, limits, preferred, ticket, i => i < existingCount);
            // The small look must leave the search position and work estimates of the full one alone.
            if (!quick) work?.Owner.ObserveProgress(progress, observation);
            if (observation.Invalidated || !responsibility.Current) return ResourceAllowance.Deferred;
            // Never reinterpret an unreviewed provider as native spare capacity. Native callers keep
            // their whole-cell reservation when this seam cannot take responsibility.
            foreach (var issue in observation.Issues)
                if (issue.Status == StorageAllocationObservationStatus.Unsupported)
                    return ResourceAllowance.Unsupported;
            if (!observation.CertifiedSubset || observation.Requests.Count != demands.Count) return ResourceAllowance.Deferred;
            var options = new StorageAllocationOptions(observationComplete: observation.Complete);
            var existing = new List<StorageAllocationRequest>();
            for (int i = 0; i < existingCount; i++) existing.Add(observation.Requests[i]);
            var prior = AllocateResources(observation.Cells, StorageAllocationState.Empty,
                existing, CompatibleResource, observation.ObservedEligible, options);
            if (!prior.CanPublish) return ResourceAllowance.Deferred;
            foreach (var demand in existing)
                if (AdmittedResourceUnits(prior, demand) != demand.Units) return ResourceAllowance.Deferred;
            var priorState = prior.State;
            if (requestedIndex > existingCount)
            {
                var overlay = new List<StorageAllocationRequest>();
                for (int i = existingCount; i < requestedIndex; i++) overlay.Add(observation.Requests[i]);
                var proposed = AllocateResources(observation.Cells, priorState,
                    overlay, CompatibleResource, observation.ObservedEligible, options);
                if (!proposed.CanPublish) return ResourceAllowance.Deferred;
                foreach (var request in overlay)
                    if (AdmittedResourceUnits(proposed, request) != request.Units) return ResourceAllowance.Deferred;
                priorState = proposed.State;
            }
            var finalRequest = observation.Requests[requestedIndex];
            var result = AllocateResources(observation.Cells, priorState,
                new[] { finalRequest }, CompatibleResource, observation.ObservedEligible, options);
            // These prior slices were reconstructed only for this observation, not published
            // cell leases. A preferred exact candidate can otherwise occupy itself with a
            // flexible prior parcel before the incoming parcel is considered. Retry that
            // tentative matching together; every prior/planned quantity must survive, and
            // their real destination restrictions remain in the observed eligibility edges.
            if (requestedIndex > 0 && result.CanPublish && AdmittedResourceUnits(result, finalRequest) < finalRequest.Units)
            {
                var rematched = AllocateResources(observation.Cells, StorageAllocationState.Empty,
                    observation.Requests, CompatibleResource, observation.ObservedEligible, options);
                bool preservesPrior = rematched.CanPublish;
                for (int i = 0; preservesPrior && i < requestedIndex; i++)
                    preservesPrior = AdmittedResourceUnits(rematched, observation.Requests[i]) == observation.Requests[i].Units;
                if (preservesPrior && AdmittedResourceUnits(rematched, finalRequest) > AdmittedResourceUnits(result, finalRequest))
                    result = rematched;
            }
            using var finalPass = work?.FinalPass();
            if (!result.CanPublish || !(quick ? observation.StillCurrent() : FreshProgress(observation, group))
                || !responsibility.Current || ResourceQueriesBlocked(ticket) || resourceTransferDepth > 0)
                return ResourceAllowance.Deferred;
            if (!quick) work?.Owner.ObserveProgress(progress, observation);
            work?.Owner.Remember(progress, observation.CellLocations, result.State);
            allowed = (int)Math.Min(int.MaxValue, AdmittedResourceUnits(result, finalRequest));
            return allowed > 0 || observation.Complete ? ResourceAllowance.Observed : ResourceAllowance.Deferred;
        }

        private static bool CompatibleResource(object target, object incoming)
            => target is Thing stack && incoming is Thing subject && !stack.Destroyed && !subject.Destroyed
                && stack.CanStackWith(subject);

        // Full retained demand is not a promise that all of it still fits. An actual owner may
        // deliver its deterministic physical slice while excess stays represented in inventory.
        // New ground-source proposals continue through the stricter all-prior-demand check above.
        private static bool TryHeldDeliveryAllowance(Pawn pawn, ISlotGroup group,
            StorageAllocationObservationDemand requested, ResourceResponsibilitySnapshot snapshot,
            IReadOnlyList<IntVec3> preferred, LoadRecoveryTicket ticket,
            out ResourceAllowance status, out int allowed)
        {
            status = ResourceAllowance.Deferred; allowed = 0;
            var portions = new List<ResourceResponsibility>();
            bool owns = false;
            foreach (var portion in snapshot.Portions)
            {
                if (!ReferenceEquals(portion.Row.Group, group)) continue;
                portions.Add(portion);
                if (portion.Entry.Held && ReferenceEquals(portion.Row.Pawn, pawn)
                    && ReferenceEquals(portion.Entry.Subject, requested.Subject)) owns = true;
            }
            if (!owns) return false;
            StorageProgressWork.Sort(portions, (left, right) =>
            {
                // Already withdrawn hands precede retained inventory. Otherwise a partial
                // withdrawal's older source identity could take its own hand parcel's room.
                int leftPhase = left.Entry.Held ? (left.Entry.OwnerJob != null ? 0 : 1) : 2;
                int rightPhase = right.Entry.Held ? (right.Entry.OwnerJob != null ? 0 : 1) : 2;
                int phase = leftPhase.CompareTo(rightPhase);
                if (phase != 0) return phase;
                int carrier = ((Pawn)left.Row.Pawn).thingIDNumber.CompareTo(((Pawn)right.Row.Pawn).thingIDNumber);
                if (carrier != 0) return carrier;
                int subject = left.Entry.Subject.thingIDNumber.CompareTo(right.Entry.Subject.thingIDNumber);
                return subject != 0 ? subject : left.RowIndex.CompareTo(right.RowIndex);
            }, StorageWorkKind.Attribution);
            var demands = new List<StorageAllocationObservationDemand>();
            foreach (var portion in portions)
            {
                object owner = portion.Row.WorkOwner ?? (object)portion.Entry.OwnerJob ?? portion.Row.Pawn;
                // One exact portion per row/parcel. Legacy entries can share a def-wide owner.
                object parcel = portion.Row.WorkOwner is BulkParcelOwner || portion.Row.WorkOwner is HeldCargoOwner
                    ? portion.Row.WorkOwner : (object)portion.Entry.Subject;
                bool callerParcel = portion.Entry.Held && ReferenceEquals(portion.Row.Pawn, pawn)
                    && ReferenceEquals(portion.Entry.Subject, requested.Subject);
                demands.Add(new StorageAllocationObservationDemand(owner, parcel, portion.Entry.Subject,
                    (Pawn)portion.Row.Pawn, portion.Units,
                    callerParcel ? requested.Context : StorageFilterContext.Unload,
                    callerParcel ? requested.Destination ?? portion.Entry.Destination : portion.Entry.Destination,
                    callerParcel ? requested.OwnJob : portion.Entry.OwnerJob,
                    callerParcel ? requested.PriorityFloor : StoragePriority.Unstored,
                    callerParcel && requested.RequireBetterPriority,
                    callerParcel && requested.StartsRefill));
            }
            var work = StorageProgressWork.Active;
            var progress = work?.Owner.Queue.Get(group);
            var observation = ObservePromises(pawn.Map, group, demands, RoomyLimits(work == null
                    ? new StorageAllocationObservationLimits() : StorageProgressWork.Limits(progress), demands.Count),
                preferred, ticket, i => !(portions[i].Entry.Held && ReferenceEquals(portions[i].Row.Pawn, pawn)
                    && ReferenceEquals(portions[i].Entry.Subject, requested.Subject)));
            work?.Owner.ObserveProgress(progress, observation);
            if (observation.Invalidated || !snapshot.Current || ResourceQueriesBlocked(ticket)) return true;
            foreach (var issue in observation.Issues)
                if (issue.Status == StorageAllocationObservationStatus.Unsupported)
                { status = ResourceAllowance.Unsupported; return true; }
            if (!observation.CertifiedSubset || observation.Requests.Count != demands.Count) return true;
            var allocation = AllocateResources(observation.Cells, StorageAllocationState.Empty,
                observation.Requests, CompatibleResource, observation.ObservedEligible,
                new StorageAllocationOptions(observationComplete: observation.Complete, settleForPartial: true));
            using var finalPass = work?.FinalPass();
            if (!allocation.CanPublish || !FreshProgress(observation, group)
                || !snapshot.Current || ResourceQueriesBlocked(ticket) || resourceTransferDepth > 0) return true;
            long assigned = 0;
            for (int i = 0; i < portions.Count; i++)
                if (portions[i].Entry.Held && ReferenceEquals(portions[i].Row.Pawn, pawn)
                    && ReferenceEquals(portions[i].Entry.Subject, requested.Subject))
                    assigned += AdmittedResourceUnits(allocation, observation.Requests[i]);
            allowed = (int)Math.Min(requested.Units, Math.Min(int.MaxValue, assigned));
            work?.Owner.Remember(progress, observation.CellLocations, allocation.State);
            status = allowed > 0 || observation.Complete ? ResourceAllowance.Observed : ResourceAllowance.Deferred;
            return true;
        }

    }
}
