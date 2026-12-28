using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LaunchScheduler
{
    /// <summary>
    /// Non-mutating ThingOwner view combining already-loaded innerContainer contents
    /// with items/pawns scheduled in leftToLoad. Used during destination selection
    /// and pre-load validation so Odyssey shuttles and transport pods expose all
    /// valid arrival options before pawns finish boarding.
    /// </summary>
    public sealed class PlannedThingOwner : ThingOwner
    {
        private readonly List<Thing> items;

        public PlannedThingOwner(IThingHolder owner, List<Thing> items) : base(owner)
        {
            this.items = items ?? new List<Thing>();
        }

        public override int Count
        {
            get { return items.Count; }
        }

        public override int IndexOf(Thing item)
        {
            return items.IndexOf(item);
        }

        protected override Thing GetAt(int index)
        {
            return items[index];
        }

        public override bool TryAdd(Thing item, bool canMergeWithExistingStacks = true)
        {
            return false;
        }

        public override int TryAdd(Thing item, int count, bool canMergeWithExistingStacks = true)
        {
            return 0;
        }

        public override bool Remove(Thing item)
        {
            return false;
        }
    }

    public sealed class PlannedTransporterHolder : IThingHolder
    {
        private readonly CompTransporter transporter;
        private readonly PlannedThingOwner plannedOwner;

        public PlannedTransporterHolder(CompTransporter transporter)
        {
            this.transporter = transporter;
            List<Thing> combined = new List<Thing>();
            HashSet<Thing> seen = new HashSet<Thing>();

            if (transporter != null)
            {
                if (transporter.innerContainer != null)
                {
                    for (int i = 0; i < transporter.innerContainer.Count; i++)
                    {
                        Thing t = transporter.innerContainer[i];
                        if (t != null && seen.Add(t))
                        {
                            combined.Add(t);
                        }
                    }
                }

                if (transporter.leftToLoad != null)
                {
                    for (int i = 0; i < transporter.leftToLoad.Count; i++)
                    {
                        TransferableOneWay tr = transporter.leftToLoad[i];
                        if (tr == null || tr.CountToTransfer <= 0 || tr.things == null)
                        {
                            continue;
                        }

                        int remaining = tr.CountToTransfer;
                        for (int j = 0; j < tr.things.Count && remaining > 0; j++)
                        {
                            Thing t = tr.things[j];
                            if (t != null && !t.Destroyed && seen.Add(t))
                            {
                                combined.Add(t);
                                remaining -= t.stackCount;
                            }
                        }
                    }
                }
            }

            // Use the real transporter as Owner when available so callers inspecting owner.Owner as CompTransporter succeed.
            IThingHolder ownerHolder = transporter != null ? (IThingHolder)transporter : this;
            plannedOwner = new PlannedThingOwner(ownerHolder, combined);
        }

        public IThingHolder ParentHolder
        {
            get { return transporter != null ? transporter.ParentHolder : null; }
        }

        public void GetChildHolders(List<IThingHolder> outChildren)
        {
            ThingOwnerUtility.AppendThingHoldersFromThings(outChildren, GetDirectlyHeldThings());
        }

        public ThingOwner GetDirectlyHeldThings()
        {
            return plannedOwner;
        }

        // Reentrant stack of active planned-view group IDs (supports nested calls such as
        // WrapActionWithPlannedView -> OnDestinationChosen -> ValidateLaunchConditions).
        [ThreadStatic]
        private static Stack<int> activeViewStack;

        // Per-scope cache of built PlannedThingOwners to avoid rebuilding on repeated GetDirectlyHeldThings calls.
        [ThreadStatic]
        private static Dictionary<CompTransporter, PlannedThingOwner> activeOwnerCache;

        public static void BeginPlannedView(int groupID)
        {
            if (activeViewStack == null)
            {
                activeViewStack = new Stack<int>(4);
            }
            activeViewStack.Push(groupID);
            if (activeOwnerCache != null)
            {
                activeOwnerCache.Clear();
            }
        }

        public static void EndPlannedView()
        {
            if (activeViewStack != null && activeViewStack.Count > 0)
            {
                activeViewStack.Pop();
            }
            if (activeOwnerCache != null)
            {
                activeOwnerCache.Clear();
            }
        }

        public static void ResetThreadState()
        {
            if (activeViewStack != null)
            {
                activeViewStack.Clear();
            }
            if (activeOwnerCache != null)
            {
                activeOwnerCache.Clear();
            }
        }

        public static bool ShouldOverride(CompTransporter ct)
        {
            if (ct == null || activeViewStack == null || activeViewStack.Count == 0)
            {
                return false;
            }
            int activeGroupId = activeViewStack.Peek();
            return activeGroupId >= 0 && ct.groupID == activeGroupId;
        }

        internal static ThingOwner GetOrCreatePlannedOwner(CompTransporter ct)
        {
            if (activeOwnerCache == null)
            {
                activeOwnerCache = new Dictionary<CompTransporter, PlannedThingOwner>(4);
            }
            PlannedThingOwner cached;
            if (!activeOwnerCache.TryGetValue(ct, out cached))
            {
                cached = new PlannedTransporterHolder(ct).plannedOwner;
                activeOwnerCache[ct] = cached;
            }
            return cached;
        }

        public static List<IThingHolder> BuildList(List<CompTransporter> group)
        {
            List<IThingHolder> result = new List<IThingHolder>();
            if (group == null)
            {
                return result;
            }
            for (int i = 0; i < group.Count; i++)
            {
                if (group[i] != null)
                {
                    result.Add(new PlannedTransporterHolder(group[i]));
                }
            }
            return result;
        }
    }

    [HarmonyPatch(typeof(CompTransporter), "GetDirectlyHeldThings")]
    public static class CompTransporter_GetDirectlyHeldThings_PlannedPatch
    {
        [HarmonyPrefix]
        public static bool Prefix(CompTransporter __instance, ref ThingOwner __result)
        {
            if (PlannedTransporterHolder.ShouldOverride(__instance))
            {
                __result = PlannedTransporterHolder.GetOrCreatePlannedOwner(__instance);
                return false;
            }
            return true;
        }
    }
}
