using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace LaunchScheduler
{
    /// <summary>
    /// Keeps the load list of a scheduled group pointing at the actual cargo.
    ///
    /// Vanilla's leftToLoad tracks specific Thing references, and haulers only fetch those exact Things.
    /// When a hauler splits a stack and later drops it (drafted, interrupted), the split stack is a new
    /// Thing not on the load list. This patch ensures carried and dropped stacks are tracked on matching
    /// scheduled entries, and moves planned cargo out of a boarding pawn's inventory into the pods.
    /// </summary>
    [HarmonyPatch]
    public static class CarriedCargoTracker
    {
        private static readonly HashSet<int> DoneGroupIdsScratch = new HashSet<int>();
        private static readonly List<CompTransporter> GroupScratch = new List<CompTransporter>(8);

        [HarmonyPatch(typeof(Pawn_CarryTracker), "TryStartCarry", new[] { typeof(Thing), typeof(int), typeof(bool) })]
        [HarmonyPostfix]
        public static void TryStartCarry_Postfix(Pawn_CarryTracker __instance, int __result)
        {
            if (__result <= 0 || __instance == null || __instance.pawn == null)
            {
                return;
            }
            Thing carried = __instance.CarriedThing;
            if (carried == null || carried is Pawn)
            {
                return;
            }
            LaunchScheduleManager mgr = LaunchScheduleManager.Current;
            if (mgr == null || !mgr.HasAnySchedule)
            {
                return;
            }
            JobDriver_HaulToTransporter driver = __instance.pawn.jobs != null
                ? __instance.pawn.jobs.curDriver as JobDriver_HaulToTransporter
                : null;
            if (driver == null)
            {
                return;
            }
            CompTransporter transporter = driver.Transporter;
            if (transporter == null || transporter.parent == null || !transporter.parent.Spawned)
            {
                return;
            }
            if (!mgr.HasSchedule(transporter.groupID))
            {
                return;
            }

            GroupScratch.Clear();
            TransporterUtility.GetTransportersInGroup(transporter.groupID, transporter.parent.Map, GroupScratch);
            AddToMatchingEntries(GroupScratch, carried);
            GroupScratch.Clear();
        }

        [HarmonyPatch(typeof(Pawn_CarryTracker), "TryDropCarriedThing",
            new[] { typeof(IntVec3), typeof(ThingPlaceMode), typeof(Thing), typeof(Action<Thing, int>) },
            new[] { ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Out, ArgumentType.Normal })]
        [HarmonyPrefix]
        public static void TryDropCarriedThing_Prefix(Pawn_CarryTracker __instance, out Thing __state)
        {
            __state = __instance != null ? __instance.CarriedThing : null;
        }

        [HarmonyPatch(typeof(Pawn_CarryTracker), "TryDropCarriedThing",
            new[] { typeof(IntVec3), typeof(ThingPlaceMode), typeof(Thing), typeof(Action<Thing, int>) },
            new[] { ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Out, ArgumentType.Normal })]
        [HarmonyPostfix]
        public static void TryDropCarriedThing_Postfix(bool __result, Thing resultingThing, Thing __state)
        {
            AfterDrop(__result, resultingThing, __state);
        }

        [HarmonyPatch(typeof(Pawn_CarryTracker), "TryDropCarriedThing",
            new[] { typeof(IntVec3), typeof(int), typeof(ThingPlaceMode), typeof(Thing), typeof(Action<Thing, int>) },
            new[] { ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Out, ArgumentType.Normal })]
        [HarmonyPrefix]
        public static void TryDropCarriedThingCount_Prefix(Pawn_CarryTracker __instance, out Thing __state)
        {
            __state = __instance != null ? __instance.CarriedThing : null;
        }

        [HarmonyPatch(typeof(Pawn_CarryTracker), "TryDropCarriedThing",
            new[] { typeof(IntVec3), typeof(int), typeof(ThingPlaceMode), typeof(Thing), typeof(Action<Thing, int>) },
            new[] { ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Out, ArgumentType.Normal })]
        [HarmonyPostfix]
        public static void TryDropCarriedThingCount_Postfix(bool __result, Thing resultingThing, Thing __state)
        {
            AfterDrop(__result, resultingThing, __state);
        }

        /// <summary>
        /// When a pawn boards a scheduled pod carrying planned cargo in their inventory (e.g. from
        /// Bulk Load For Transporters), transfer only the quantities still wanted by the group's
        /// load lists into pods with spare mass capacity.
        /// </summary>
        [HarmonyPatch(typeof(CompTransporter), "Notify_ThingAdded")]
        [HarmonyPostfix]
        public static void Notify_ThingAdded_Postfix(CompTransporter __instance, Thing t)
        {
            Pawn p = t as Pawn;
            if (p == null || p.inventory == null || p.inventory.innerContainer.Count == 0)
            {
                return;
            }
            if (__instance == null || __instance.parent == null || !__instance.parent.Spawned)
            {
                return;
            }
            LaunchScheduleManager mgr = LaunchScheduleManager.Current;
            if (mgr == null || !mgr.HasSchedule(__instance.groupID))
            {
                return;
            }

            List<CompTransporter> group = new List<CompTransporter>();
            TransporterUtility.GetTransportersInGroup(__instance.groupID, __instance.parent.Map, group);
            // Prefer the pod the pawn just boarded first, then sibling pods.
            group.Remove(__instance);
            group.Insert(0, __instance);

            ThingOwner<Thing> inv = p.inventory.innerContainer;
            List<Thing> items = new List<Thing>(inv);
            for (int i = 0; i < items.Count; i++)
            {
                Thing item = items[i];
                if (item == null || item.Destroyed)
                {
                    continue;
                }
                float unitMass = item.GetStatValue(StatDefOf.Mass);
                for (int g = 0; g < group.Count && inv.Contains(item); g++)
                {
                    CompTransporter target = group[g];
                    int want = OpenCount(target, item);
                    if (want <= 0)
                    {
                        continue;
                    }
                    int maxTransfer = Mathf.Min(want, item.stackCount);
                    if (g > 0 && unitMass > 0f)
                    {
                        float targetMass = TransporterMassUtility.GetContainerMassFresh(target, IgnorePawnsInventoryMode.DontIgnore);
                        float freeMass = target.MassCapacity - targetMass;
                        int fit = Mathf.FloorToInt(freeMass / unitMass + TransporterMassUtility.UnitMassEpsilon);
                        if (fit <= 0)
                        {
                            continue;
                        }
                        maxTransfer = Mathf.Min(maxTransfer, fit);
                    }
                    if (maxTransfer > 0)
                    {
                        inv.TryTransferToContainer(item, target.innerContainer, maxTransfer);
                        TransporterMassUtility.MarkMassUsageDirty(target);
                    }
                }
            }
        }

        private static int OpenCount(CompTransporter pod, Thing item)
        {
            if (pod == null || pod.leftToLoad == null)
            {
                return 0;
            }
            int n = 0;
            for (int i = 0; i < pod.leftToLoad.Count; i++)
            {
                TransferableOneWay tr = pod.leftToLoad[i];
                if (tr == null || tr.CountToTransfer <= 0 || tr.AnyThing == null || tr.AnyThing is Pawn)
                {
                    continue;
                }
                if (ScheduledCargoReconciler.SameKind(tr.AnyThing, item))
                {
                    n += tr.CountToTransfer;
                }
            }
            return n;
        }

        private static void AfterDrop(bool ok, Thing resultingThing, Thing carried)
        {
            if (!ok || carried == null || carried is Pawn || resultingThing == null || resultingThing.Destroyed || !resultingThing.Spawned)
            {
                return;
            }
            LaunchScheduleManager mgr = LaunchScheduleManager.Current;
            if (mgr == null || !mgr.HasAnySchedule)
            {
                return;
            }
            Map map = resultingThing.Map;
            if (map == null || map.listerThings == null)
            {
                return;
            }

            List<Thing> transporters = map.listerThings.ThingsInGroup(ThingRequestGroup.Transporter);
            DoneGroupIdsScratch.Clear();
            for (int i = 0; i < transporters.Count; i++)
            {
                CompTransporter c = transporters[i].TryGetComp<CompTransporter>();
                if (c == null || c.groupID < 0 || !mgr.HasSchedule(c.groupID) || !DoneGroupIdsScratch.Add(c.groupID))
                {
                    continue;
                }
                GroupScratch.Clear();
                TransporterUtility.GetTransportersInGroup(c.groupID, map, GroupScratch);
                if (ListHolds(GroupScratch, carried))
                {
                    AddToMatchingEntries(GroupScratch, resultingThing);
                }
            }
            DoneGroupIdsScratch.Clear();
            GroupScratch.Clear();
        }

        private static bool ListHolds(List<CompTransporter> group, Thing t)
        {
            for (int g = 0; g < group.Count; g++)
            {
                List<TransferableOneWay> left = group[g].leftToLoad;
                if (left == null)
                {
                    continue;
                }
                for (int i = 0; i < left.Count; i++)
                {
                    if (left[i] != null && left[i].things != null && left[i].things.Contains(t))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static void AddToMatchingEntries(List<CompTransporter> group, Thing t)
        {
            for (int g = 0; g < group.Count; g++)
            {
                List<TransferableOneWay> left = group[g].leftToLoad;
                if (left == null)
                {
                    continue;
                }
                for (int i = 0; i < left.Count; i++)
                {
                    TransferableOneWay tr = left[i];
                    if (tr == null || tr.CountToTransfer <= 0 || tr.things == null || tr.things.Count == 0)
                    {
                        continue;
                    }
                    Thing sample = tr.AnyThing;
                    if (sample == null || sample is Pawn || tr.things.Contains(t))
                    {
                        continue;
                    }
                    if (ScheduledCargoReconciler.SameKind(sample, t))
                    {
                        tr.things.Add(t);
                    }
                }
            }
        }
    }
}
