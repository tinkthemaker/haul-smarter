using System;
using System.Collections.Generic;
using HarmonyLib;
using HaulersDream.Core;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace HaulersDream
{
    /// <summary>
    /// The "Hauling: ..." line in the inspect pane: why the selected item is not being hauled.
    ///
    /// <para>Runs from the UI, so it must not touch the simulation. It never builds a job, never draws from Rand
    /// and never asks a storage question on behalf of a pawn through StoreUtility's cell search: those calls open
    /// this mod's own admission bookkeeping, and an answer cached because one player clicked an item would make
    /// multiplayer clients disagree. Everything here is read from public state instead.</para>
    /// </summary>
    internal static class HaulReasonLine
    {
        private const float RefreshSeconds = 1f;
        private const string Key = "HaulersDream.WhyNotHauled.";

        private static Thing shownFor;
        private static float shownUntil;
        private static string shown;

        static HaulReasonLine() => CacheRegistry.Register(Clear);

        private static void Clear()
        {
            shownFor = null;
            shown = null;
        }

        /// <summary>The line for <paramref name="thing"/>, or null when there is nothing to explain.</summary>
        internal static string For(Thing thing)
        {
            float now = Time.realtimeSinceStartup;
            if (ReferenceEquals(thing, shownFor) && now < shownUntil)
                return shown;
            shownFor = thing;
            shownUntil = now + RefreshSeconds;
            shown = null; // stays null for the whole interval if the read below throws
            string reason = Explain(thing);
            return shown = reason == null ? null : (Key + "Line").Translate(reason).ToString();
        }

        private static string Explain(Thing t)
        {
            var map = t.Map;
            if (map == null || t.def.category != ThingCategory.Item || !t.def.EverHaulable || t.Position.Fogged(map))
                return null;

            var storage = new StorageLook(t, map);
            map.reservationManager.TryGetReserver(t, Faction.OfPlayer, out var reserver);
            int pause = HaulChurnGuard.BackoffTicksLeft(t);
            var facts = new HaulItemFacts
            {
                Stored = t.IsInValidStorage(),
                Forbidden = t.IsForbidden(Faction.OfPlayer),
                Burning = t.IsBurning(),
                Reserved = reserver != null,
                NeedsOrder = !t.def.alwaysHaulable && !t.IsInAnyStorage()
                    && map.designationManager.DesignationOn(t, DesignationDefOf.Haul) == null,
                KeptForBill = KeptForBill(t),
                Paused = pause > 0,
                Storage = storage.State,
            };
            if (HaulReasonPolicy.TryItemReason(facts, out var reason))
            {
                switch (reason)
                {
                    case HaulReason.None: return null;
                    case HaulReason.Reserved: return Say(reason, reserver.LabelShortCap);
                    case HaulReason.StorageFull: return Say(reason, storage.Names);
                    case HaulReason.Paused: return Say(reason, pause.ToStringTicksToPeriod());
                    default: return Say(reason);
                }
            }

            var haulers = new List<Pawn>();
            var verdicts = new List<HaulerVerdict>();
            foreach (var pawn in map.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer))
            {
                if (pawn.workSettings == null || !pawn.workSettings.EverWork
                    || WorkCapabilityProbe.IsDisabled(pawn, WorkTypeDefOf.Hauling)
                    || !pawn.workSettings.WorkIsActive(WorkTypeDefOf.Hauling))
                    continue;
                haulers.Add(pawn);
                verdicts.Add(new HaulerVerdict(BlockFor(pawn, t, storage), Available(pawn)));
            }
            reason = HaulReasonPolicy.HaulersReason(verdicts, out int who, out int able);
            if (who < 0)
                return Say(reason);
            string name = haulers[who].LabelShortCap;
            return able == 1 ? Say(reason, name) : (Key + reason + "Many").Translate(name, able - 1).ToString();
        }

        private static string Say(HaulReason reason) => (Key + reason).Translate().ToString();
        private static string Say(HaulReason reason, string detail) => (Key + reason).Translate(detail).ToString();

        /// <summary>The same exemption the game makes: work in progress stays beside its bench.</summary>
        private static bool KeptForBill(Thing t)
            => t is UnfinishedThing unfinished && unfinished.BoundBill != null
               && unfinished.BoundBill.billStack.FirstShouldDoNow == unfinished.BoundBill
               && (!(unfinished.BoundBill.billStack.billGiver is Building bench)
                   || (bench.Spawned && bench.OccupiedRect().ExpandedBy(1).Contains(t.Position)));

        private static bool Available(Pawn pawn)
        {
            if (pawn.Downed || pawn.Drafted || pawn.InMentalState || !pawn.Awake() || pawn.IsFormingCaravan())
                return false;
            return !pawn.IsColonyMech || pawn.GetMechWorkMode() == MechWorkModeDefOf.Work;
        }

        private static HaulerBlock BlockFor(Pawn pawn, Thing t, StorageLook storage)
        {
            if (!pawn.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation))
                return HaulerBlock.NoHands;
            if (t.Position.IsForbidden(pawn))
                return HaulerBlock.ItemOutsideArea;
            if (!pawn.CanReach(t, PathEndMode.ClosestTouch, pawn.NormalMaxDanger()))
                return HaulerBlock.ItemUnreachable;
            if (t.def.IsNutritionGivingIngestible && t.def.ingestible.HumanEdible
                && !t.IsSociallyProper(pawn, forPrisoner: false, animalsCare: true))
                return HaulerBlock.PrisonerFood;
            return storage.BlockFor(pawn);
        }

        /// <summary>Which storage would take one item, walked no further than the questions asked need.</summary>
        private sealed class StorageLook
        {
            private const int NamesShown = 2;

            private readonly Thing thing;
            private readonly Map map;
            private readonly StoragePriority current;
            private readonly bool containerOpen;
            private readonly List<SlotGroup> open = new List<SlotGroup>();
            private readonly List<string> names = new List<string>();
            private readonly List<IntVec3> cells = new List<IntVec3>();
            private int nextGroup, nextCell;

            internal readonly HaulStorageState State;

            internal string Names => names.Count <= NamesShown ? names.ToCommaList()
                : names.GetRange(0, NamesShown).ToCommaList() + ", …";

            internal StorageLook(Thing thing, Map map)
            {
                this.thing = thing;
                this.map = map;
                current = StoreUtility.CurrentStoragePriorityOf(thing);
                bool accepts = false, kind = false, promised = false;

                foreach (var destination in map.haulDestinationManager.AllHaulDestinationsListInPriorityOrder)
                {
                    var settings = destination.GetStoreSettings();
                    if (settings == null || settings.Priority <= current)
                        break;
                    if (!destination.HaulDestinationEnabled || (destination is Thing owner && owner.Faction != Faction.OfPlayer)
                        || (destination is Building_Grave && !thing.CanBeBuried()))
                        continue;
                    if (!destination.Accepts(thing))
                    {
                        kind |= destination is ISlotGroupParent && settings.AllowedToAccept(thing.def);
                        continue;
                    }
                    accepts = true;
                    var group = (destination as ISlotGroupParent)?.GetSlotGroup();
                    AddName(destination, group);
                    if (group == null || !HasGoodCell(group) || !StorageRefillHysteresisCompat.AllowsRefill(group))
                        continue;
                    if (RoomAfterPromises(group)) open.Add(group);
                    else promised = true;
                }
                containerOpen = StoreUtility.TryFindBestBetterNonSlotGroupStorageFor(thing, null, map, current,
                    Faction.OfPlayer, out _);
                State = open.Count > 0 || containerOpen ? HaulStorageState.Open
                    : promised ? HaulStorageState.Promised
                    : accepts ? HaulStorageState.Full
                    : kind ? HaulStorageState.KindOnly
                    : HaulStorageState.NoneAccepts;
            }

            private void AddName(IHaulDestination destination, SlotGroup group)
            {
                if (names.Count > NamesShown) return;
                string name = group?.StorageGroup != null ? group.StorageGroup.RenamableLabel
                    : destination is ISlotGroupParent parent ? parent.SlotYielderLabel()
                    : (destination as Thing)?.LabelShort;
                if (!name.NullOrEmpty() && !names.Contains(name)) names.Add(name);
            }

            // No carrier: the plain availability question, which the mod's own bookkeeping leaves alone.
            private bool Good(IntVec3 cell) => StoreUtility.IsGoodStoreCell(cell, map, thing, null, Faction.OfPlayer);

            private bool HasGoodCell(SlotGroup group)
            {
                var list = group.CellsList;
                for (int i = 0; i < list.Count; i++)
                    if (Good(list[i])) return true;
                return false;
            }

            /// <summary>Whether room remains once every load already promised to this storage has arrived. A close
            /// estimate, not the allocator's exact answer: it does not match loads to particular cells.</summary>
            private bool RoomAfterPromises(SlotGroup slotGroup)
            {
                var group = BulkHaul.BudgetGroupOf(slotGroup);
                Dictionary<ThingDef, long> promises = null;
                foreach (var row in HaulersDreamGameComponent.storageClaims)
                {
                    // An exclusive cell is already reserved, so it does not count as a good cell either.
                    if (row.ExclusiveCellAllocation != null || !ReferenceEquals(row.Group, group) || !(row.Def is ThingDef def))
                        continue;
                    // A promise is only as good as what its pawn is really bringing.
                    int bringing = StorageClaimLedger.EffectiveClaim(row,
                        (pawn, _) => StorageEvidence.UnitsOf(pawn as Pawn, def, new List<StorageEvidence.PawnCargo>()));
                    if (bringing <= 0) continue;
                    promises = promises ?? new Dictionary<ThingDef, long>();
                    promises.TryGetValue(def, out long units);
                    promises[def] = units + bringing;
                }
                if (promises == null) return true;

                int freeSlots = 0;
                var topUp = new Dictionary<ThingDef, long>();
                foreach (var cell in group.CellsList)
                {
                    if (!Good(cell)) continue;
                    freeSlots += Math.Max(0, cell.GetMaxItemsAllowedInCell(map) - cell.GetItemCount(map));
                    foreach (var stack in map.thingGrid.ThingsListAtFast(cell))
                    {
                        if (stack.def.category != ThingCategory.Item || stack.stackCount >= stack.def.stackLimit
                            || (stack.def == thing.def && !stack.CanStackWith(thing)))
                            continue;
                        topUp.TryGetValue(stack.def, out long space);
                        topUp[stack.def] = space + stack.def.stackLimit - stack.stackCount;
                    }
                }
                long slotsForOthers = 0;
                foreach (var promise in promises)
                {
                    if (promise.Key == thing.def) continue;
                    topUp.TryGetValue(promise.Key, out long space);
                    slotsForOthers += HaulReasonPolicy.SlotsNeeded(promise.Value, space, promise.Key.stackLimit);
                }
                topUp.TryGetValue(thing.def, out long own);
                promises.TryGetValue(thing.def, out long ownPromised);
                return HaulReasonPolicy.RoomLeft(own, freeSlots, slotsForOthers, thing.def.stackLimit, ownPromised);
            }

            /// <summary>The next usable cell not seen yet, added to <see cref="cells"/>.</summary>
            private bool FindAnotherCell()
            {
                for (; nextGroup < open.Count; nextGroup++, nextCell = 0)
                {
                    var list = open[nextGroup].CellsList;
                    while (nextCell < list.Count)
                    {
                        var cell = list[nextCell++];
                        if (!Good(cell)) continue;
                        cells.Add(cell);
                        return true;
                    }
                }
                return false;
            }

            internal HaulerBlock BlockFor(Pawn pawn)
            {
                bool allowed = false;
                var tried = new HashSet<District>(); // every cell of a district is reachable or none is
                for (int i = 0; i < cells.Count || FindAnotherCell(); i++)
                {
                    var cell = cells[i];
                    if (cell.IsForbidden(pawn)) continue;
                    allowed = true;
                    var district = cell.GetDistrict(map);
                    if (district != null && !tried.Add(district)) continue;
                    if (map.reachability.CanReach(thing.Position, cell, PathEndMode.ClosestTouch, TraverseParms.For(pawn)))
                        return HaulerBlock.None;
                }
                if (containerOpen && StoreUtility.TryFindBestBetterNonSlotGroupStorageFor(thing, pawn, map, current,
                        pawn.Faction, out _))
                    return HaulerBlock.None;
                return allowed || containerOpen ? HaulerBlock.StorageUnreachable : HaulerBlock.StorageOutsideArea;
            }
        }
    }

    [HarmonyPatch(typeof(Thing), nameof(Thing.GetInspectStringLowPriority))]
    internal static class Patch_Thing_GetInspectStringLowPriority_HaulReason
    {
        private static void Postfix(Thing __instance, ref string __result)
        {
            var settings = HaulersDreamMod.Settings;
            if (settings == null || !settings.showHaulReason || !ReferenceEquals(Find.Selector?.SingleSelectedThing, __instance))
                return;
            try
            {
                string line = HaulReasonLine.For(__instance);
                if (line != null)
                    __result = __result.NullOrEmpty() ? line : __result.TrimEndNewlines() + "\n" + line;
            }
            catch (Exception ex)
            {
                HDGuard.SeamDegraded(ex, "Thing.GetInspectStringLowPriority (HD hauling reason)", null,
                    "kept the item's normal description.");
            }
        }
    }
}
