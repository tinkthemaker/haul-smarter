using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace HaulersDream
{
    /// <summary>
    /// "Tunnelers ARE deep drills" (<c>MrKociak.BiotechTunnelersAreDeepDrills</c>): makes a tunneler's drilling an
    /// ordinary deep-drill yield for Hauler's Dream.
    ///
    /// <para>The mod has its own job driver, unrelated to <c>JobDriver_OperateDeepDrill</c>, and finishes a drilling
    /// job by creating the ore ONE UNIT at a time, each with its own <c>GenPlace.TryPlaceThing</c> call. Without this
    /// class HD does not recognise the producer, so the ore is left on the ground; recognising the driver alone would
    /// run the whole placement and scoop path once per unit. So the units of one drilling job are gathered into
    /// normal stacks while the mod's spawn method runs, and each finished stack is placed once, where HD's usual
    /// deep-drill handling (<see cref="YieldRouter"/>) sees it like any other yield.</para>
    ///
    /// <para>The gathering does not depend on HD's settings: with deep-drill hauling off, or for a mech that may not
    /// haul, the stacks simply land on the ground as vanilla placement would leave them. Reflection-only, and inert
    /// when the mod is absent.</para>
    /// </summary>
    internal static class TunnelerDrillCompat
    {
        internal static readonly Type DriverType = AccessTools.TypeByName("RimWorld.JobDriver_TunnelerDeepDrill");

        // Runs once per finished drilling job and makes every placement of that job. Resolved without the
        // "not found" warning so a renamed method only turns the gathering off.
        internal static readonly MethodInfo SpawnYield = DriverType?.GetMethod("SubstractAndSpawnResourceWorkSpeedMultiplied",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, Type.EmptyTypes, null);

        internal static bool IsDrillDriver(Type driver) => DriverType != null && DriverType.IsAssignableFrom(driver);

        /// <summary>The drilling job whose units are being gathered.</summary>
        internal sealed class Batch
        {
            internal IntVec3 Cell;
            internal Map Map;
            internal readonly List<Thing> Stacks = new List<Thing>();
        }

        [ThreadStatic] private static Batch current;

        internal static Batch Begin(Pawn pawn)
        {
            // Nothing to gather into without a map; the mod's own method then runs untouched.
            current = pawn?.Map == null ? null : new Batch { Cell = pawn.Position, Map = pawn.Map };
            return current;
        }

        /// <summary>Take a unit the running drilling job is placing into its gathered stacks. False when the
        /// placement is not one of that job's units, so it proceeds normally.</summary>
        internal static bool TryGather(Thing thing, IntVec3 center, Map map, ThingPlaceMode mode, out Thing gathered)
        {
            gathered = null;
            var batch = current;
            if (batch == null || mode != ThingPlaceMode.Near || map != batch.Map || center != batch.Cell
                || thing.Spawned || thing.holdingOwner != null || thing.def.category != ThingCategory.Item)
                return false;
            // Only the newest stack of a kind can have room left, so look from the end.
            for (int i = batch.Stacks.Count - 1; i >= 0; i--)
            {
                var stack = batch.Stacks[i];
                if (stack.stackCount < stack.def.stackLimit && stack.TryAbsorbStack(thing, respectStackLimit: true))
                {
                    gathered = stack;
                    return true;
                }
            }
            batch.Stacks.Add(thing);
            gathered = thing;
            return true;
        }

        /// <summary>Place the gathered stacks. Gathering ends first, so these placements take the normal route.</summary>
        internal static void End(Batch batch)
        {
            current = null;
            if (batch == null)
                return;
            foreach (var stack in batch.Stacks)
                GenPlace.TryPlaceThing(stack, batch.Cell, batch.Map, ThingPlaceMode.Near);
        }
    }

    [HarmonyPatch]
    internal static class Patch_TunnelerDrill_GatherYield
    {
        static bool Prepare() => TunnelerDrillCompat.SpawnYield != null;
        static MethodBase TargetMethod() => TunnelerDrillCompat.SpawnYield;

        static void Prefix(JobDriver __instance, out TunnelerDrillCompat.Batch __state)
            => __state = TunnelerDrillCompat.Begin(__instance.pawn);

        // A finalizer, not a postfix: the mod has already taken the units out of the ground, so what was gathered
        // must still be placed if its method throws part-way. Void, so the exception itself is preserved.
        static void Finalizer(TunnelerDrillCompat.Batch __state) => TunnelerDrillCompat.End(__state);
    }
}
