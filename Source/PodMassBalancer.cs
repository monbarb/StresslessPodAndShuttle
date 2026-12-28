using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace LaunchScheduler
{
    /// <summary>
    /// Vanilla splits a pod group's cargo by entry count rather than mass, which can overload one pod
    /// while leaving another empty.
    ///
    /// After vanilla assigns cargo on a fresh load (all pods empty), this patch re-assigns items and
    /// pawns by mass:
    ///   Try 0: First Fit Decreasing (heaviest first) into pods ordered by launcher fuel (most first),
    ///          leaving a small headroom margin when possible so pawns boarding with extra items do not
    ///          push a pod over capacity. Unused pods stay on their launchers.
    ///   Try 1: Worst-fit with pawns spread first, then items heaviest first.
    ///   Try 2: Worst-fit with pawns and items mixed, heaviest first.
    ///
    /// Also provides pre-launch overweight rebalancing across pods in a scheduled group.
    /// </summary>
    [HarmonyPatch(typeof(Dialog_LoadTransporters), "AssignTransferablesToRandomTransporters")]
    public static class PodMassBalancer
    {
        private const float HeadroomFraction = 0.03f;
        private const float MinHeadroomKg = 2f;

        private static readonly FieldInfo TransportersField =
            AccessTools.Field(typeof(Dialog_LoadTransporters), "transporters");

        private static readonly FieldInfo TransferablesField =
            AccessTools.Field(typeof(Dialog_LoadTransporters), "transferables");

        private static bool warnedMissingDialogFields;

        private sealed class Entry
        {
            public TransferableOneWay tr;
            public float unitMass;
            public bool isPawn;
        }

        // Run after other mods' rebalancing (e.g. Bulk Load For Transporters, which counts a pawn
        // as its body mass only, ignoring gear and inventory, and so can still put two pawns in one pod).
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        public static void Postfix(Dialog_LoadTransporters __instance)
        {
            Rebalance(__instance);
        }

        /// <summary>
        /// Before loading starts: if the chosen cargo cannot be split so that every pod stays within
        /// its own capacity, refuse upfront (vanilla only checks total capacity across all pods).
        /// </summary>
        public static void CheckForErrors_Postfix(Dialog_LoadTransporters __instance, ref bool __result)
        {
            if (!__result)
            {
                return;
            }
            List<CompTransporter> pods;
            List<KeyValuePair<TransferableOneWay, int>>[] plan;
            float[] assignedMass;
            float overflowKg;
            if (!TryBuildPlan(__instance, out pods, out plan, out assignedMass, out overflowKg))
            {
                return;
            }
            if (overflowKg > TransporterMassUtility.MassEpsilon)
            {
                float maxPodCap = 0f;
                for (int i = 0; i < pods.Count; i++)
                {
                    if (pods[i].MassCapacity > maxPodCap)
                    {
                        maxPodCap = pods[i].MassCapacity;
                    }
                }
                Messages.Message(
                    "LaunchScheduler_PodOverCapacity".Translate(overflowKg.ToString("F1"), maxPodCap.ToString("F0")),
                    MessageTypeDefOf.RejectInput,
                    historical: false);
                __result = false;
            }
        }

        private static bool TryBuildPlan(
            Dialog_LoadTransporters dialog,
            out List<CompTransporter> pods,
            out List<KeyValuePair<TransferableOneWay, int>>[] plan,
            out float[] assignedMass,
            out float overflowKg)
        {
            pods = null;
            plan = null;
            assignedMass = null;
            overflowKg = 0f;

            if (dialog == null)
            {
                return false;
            }
            if (TransportersField == null || TransferablesField == null)
            {
                if (!warnedMissingDialogFields)
                {
                    warnedMissingDialogFields = true;
                    Log.Warning("[LaunchScheduler] Dialog_LoadTransporters private fields not found; pod mass balancing disabled.");
                }
                return false;
            }

            pods = TransportersField.GetValue(dialog) as List<CompTransporter>;
            List<TransferableOneWay> transferables = TransferablesField.GetValue(dialog) as List<TransferableOneWay>;
            if (pods == null || pods.Count < 2 || transferables == null)
            {
                return false;
            }
            for (int i = 0; i < pods.Count; i++)
            {
                if (pods[i] == null || pods[i].Shuttle != null || pods[i].innerContainer == null || pods[i].innerContainer.Count > 0)
                {
                    return false;
                }
            }

            List<Entry> entries = new List<Entry>();
            for (int i = 0; i < transferables.Count; i++)
            {
                TransferableOneWay tr = transferables[i];
                if (tr == null || !tr.HasAnyThing || tr.CountToTransfer <= 0)
                {
                    continue;
                }
                Pawn p = tr.AnyThing as Pawn;
                Entry e = new Entry();
                e.tr = tr;
                e.isPawn = p != null;
                e.unitMass = p != null
                    ? TransporterMassUtility.GetPawnMass(p, IgnorePawnsInventoryMode.IgnoreIfAssignedToUnload)
                    : tr.AnyThing.GetStatValue(StatDefOf.Mass);
                entries.Add(e);
            }
            if (entries.Count == 0)
            {
                return false;
            }

            // Try 0: First Fit Decreasing into pods ordered by launcher fuel (most first).
            List<Entry> byMassDesc = new List<Entry>(entries);
            byMassDesc.Sort((a, b) => b.unitMass.CompareTo(a.unitMass));
            int[] byFuel = PodsByFuel(pods);

            float overflow0;
            float[] assigned0;
            List<KeyValuePair<TransferableOneWay, int>>[] plan0 =
                PackFirstFit(byMassDesc, pods, byFuel, true, out assigned0, out overflow0);
            if (overflow0 > TransporterMassUtility.MassEpsilon)
            {
                plan0 = PackFirstFit(byMassDesc, pods, byFuel, false, out assigned0, out overflow0);
            }
            if (overflow0 <= TransporterMassUtility.MassEpsilon)
            {
                plan = plan0;
                assignedMass = assigned0;
                overflowKg = 0f;
                return true;
            }

            // Try 1: Worst-fit with pawns first (spread across pods), then items heaviest first.
            entries.Sort((a, b) =>
            {
                if (a.isPawn != b.isPawn)
                {
                    return b.isPawn.CompareTo(a.isPawn);
                }
                return b.unitMass.CompareTo(a.unitMass);
            });
            float overflow1;
            float[] assigned1;
            List<KeyValuePair<TransferableOneWay, int>>[] plan1 = PackWorstFit(entries, pods, out assigned1, out overflow1);
            if (overflow1 <= TransporterMassUtility.MassEpsilon)
            {
                plan = plan1;
                assignedMass = assigned1;
                overflowKg = 0f;
                return true;
            }

            // Try 2: Worst-fit with pawns and items mixed, heaviest first (reuses byMassDesc).
            float overflow2;
            float[] assigned2;
            List<KeyValuePair<TransferableOneWay, int>>[] plan2 = PackWorstFit(byMassDesc, pods, out assigned2, out overflow2);
            if (overflow2 < overflow1)
            {
                plan = plan2;
                assignedMass = assigned2;
                overflowKg = overflow2;
            }
            else
            {
                plan = plan1;
                assignedMass = assigned1;
                overflowKg = overflow1;
            }
            return true;
        }

        private static List<KeyValuePair<TransferableOneWay, int>>[] PackWorstFit(
            List<Entry> entries,
            List<CompTransporter> pods,
            out float[] assignedMass,
            out float overflow)
        {
            overflow = 0f;
            int n = pods.Count;
            float[] free = new float[n];
            assignedMass = new float[n];
            List<KeyValuePair<TransferableOneWay, int>>[] plan = new List<KeyValuePair<TransferableOneWay, int>>[n];
            for (int i = 0; i < n; i++)
            {
                free[i] = pods[i].MassCapacity;
                plan[i] = new List<KeyValuePair<TransferableOneWay, int>>();
            }

            for (int k = 0; k < entries.Count; k++)
            {
                Entry e = entries[k];
                int remaining = e.tr.CountToTransfer;
                while (remaining > 0)
                {
                    int best = FindMostFreeIndex(free);
                    int amount;
                    if (e.isPawn || e.unitMass <= 0f)
                    {
                        amount = e.isPawn ? 1 : remaining;
                        if (e.isPawn && e.unitMass > free[best] + TransporterMassUtility.MassEpsilon)
                        {
                            overflow += e.unitMass;
                        }
                    }
                    else
                    {
                        int fit = (int)(free[best] / e.unitMass + TransporterMassUtility.UnitMassEpsilon);
                        amount = fit > 0 ? Math.Min(remaining, fit) : remaining;
                        if (fit <= 0)
                        {
                            overflow += e.unitMass * amount;
                        }
                    }
                    float delta = e.unitMass * amount;
                    plan[best].Add(new KeyValuePair<TransferableOneWay, int>(e.tr, amount));
                    free[best] -= delta;
                    assignedMass[best] += delta;
                    remaining -= amount;
                }
            }
            return plan;
        }

        private static int[] PodsByFuel(List<CompTransporter> pods)
        {
            int n = pods.Count;
            float[] fuel = new float[n];
            List<int> order = new List<int>(n);
            for (int i = 0; i < n; i++)
            {
                CompLaunchable l = pods[i].Launchable;
                fuel[i] = l != null ? l.FuelLevel : 0f;
                order.Add(i);
            }
            order.Sort((a, b) => fuel[b] != fuel[a] ? fuel[b].CompareTo(fuel[a]) : a.CompareTo(b));
            return order.ToArray();
        }

        private static List<KeyValuePair<TransferableOneWay, int>>[] PackFirstFit(
            List<Entry> entries,
            List<CompTransporter> pods,
            int[] order,
            bool headroom,
            out float[] assignedMass,
            out float overflow)
        {
            overflow = 0f;
            int n = pods.Count;
            float[] free = new float[n];
            assignedMass = new float[n];
            List<KeyValuePair<TransferableOneWay, int>>[] plan = new List<KeyValuePair<TransferableOneWay, int>>[n];
            for (int i = 0; i < n; i++)
            {
                float cap = pods[i].MassCapacity;
                free[i] = headroom ? cap - Mathf.Max(MinHeadroomKg, cap * HeadroomFraction) : cap;
                plan[i] = new List<KeyValuePair<TransferableOneWay, int>>();
            }

            for (int k = 0; k < entries.Count; k++)
            {
                Entry e = entries[k];
                int remaining = e.tr.CountToTransfer;
                if (e.isPawn || e.unitMass <= 0f)
                {
                    int amount = e.isPawn ? 1 : remaining;
                    int count = e.isPawn ? remaining : 1;
                    for (int c = 0; c < count; c++)
                    {
                        int at = -1;
                        for (int o = 0; o < n; o++)
                        {
                            if (e.unitMass <= free[order[o]] + TransporterMassUtility.MassEpsilon)
                            {
                                at = order[o];
                                break;
                            }
                        }
                        if (at < 0)
                        {
                            at = order[0];
                            overflow += e.unitMass * amount;
                        }
                        float delta = e.unitMass * amount;
                        plan[at].Add(new KeyValuePair<TransferableOneWay, int>(e.tr, amount));
                        free[at] -= delta;
                        assignedMass[at] += delta;
                    }
                    continue;
                }

                for (int o = 0; o < n && remaining > 0; o++)
                {
                    int i = order[o];
                    int fit = (int)(free[i] / e.unitMass + TransporterMassUtility.UnitMassEpsilon);
                    if (fit <= 0)
                    {
                        continue;
                    }
                    int amount = Math.Min(remaining, fit);
                    float delta = e.unitMass * amount;
                    plan[i].Add(new KeyValuePair<TransferableOneWay, int>(e.tr, amount));
                    free[i] -= delta;
                    assignedMass[i] += delta;
                    remaining -= amount;
                }
                if (remaining > 0)
                {
                    float delta = e.unitMass * remaining;
                    overflow += delta;
                    plan[order[0]].Add(new KeyValuePair<TransferableOneWay, int>(e.tr, remaining));
                    free[order[0]] -= delta;
                    assignedMass[order[0]] += delta;
                }
            }
            return plan;
        }

        private static void Rebalance(Dialog_LoadTransporters dialog)
        {
            List<CompTransporter> pods;
            List<KeyValuePair<TransferableOneWay, int>>[] plan;
            float[] assignedMass;
            float overflowKg;
            if (!TryBuildPlan(dialog, out pods, out plan, out assignedMass, out overflowKg))
            {
                return;
            }

            int n = pods.Count;
            for (int i = 0; i < n; i++)
            {
                if (pods[i].leftToLoad != null)
                {
                    pods[i].leftToLoad.Clear();
                }
            }
            for (int i = 0; i < n; i++)
            {
                for (int j = 0; j < plan[i].Count; j++)
                {
                    pods[i].AddToTheToLoadList(plan[i][j].Key, plan[i][j].Value);
                }
            }

            if (Prefs.DevMode)
            {
                StringBuilder sb = new StringBuilder("[LaunchScheduler] Pod cargo by mass:");
                for (int i = 0; i < n; i++)
                {
                    sb.Append(" [" + i + "] " + assignedMass[i].ToString("F1") + "/" + pods[i].MassCapacity.ToString("F0") + "kg");
                }
                Log.Message(sb.ToString());
            }
        }

        private static int FindMostFreeIndex(float[] free)
        {
            int best = 0;
            for (int i = 1; i < free.Length; i++)
            {
                if (free[i] > free[best])
                {
                    best = i;
                }
            }
            return best;
        }

        /// <summary>
        /// Right before liftoff: if any pod in the group ended up heavier than its capacity
        /// (for example a pawn boarded with extra cargo in their inventory), shift excess items
        /// to sibling pods with spare capacity. Items are never dropped onto the ground automatically:
        /// if excess remains, ValidateLaunchConditions aborts the launch safely.
        /// Pawns are never moved. Returns true if any cargo was redistributed.
        /// </summary>
        public static bool BalanceOverweight(List<CompTransporter> group)
        {
            if (group == null || group.Count < 2)
            {
                return false;
            }

            int n = group.Count;
            float[] masses = new float[n];
            bool anyOverweight = false;
            Thing lookTargetThing = null;

            for (int g = 0; g < n; g++)
            {
                CompTransporter pod = group[g];
                if (pod == null || pod.parent == null || !pod.parent.Spawned)
                {
                    masses[g] = float.MaxValue;
                    continue;
                }
                if (lookTargetThing == null)
                {
                    lookTargetThing = pod.parent;
                }
                masses[g] = TransporterMassUtility.GetContainerMassFresh(pod, IgnorePawnsInventoryMode.DontIgnore);
                if (masses[g] > pod.MassCapacity + TransporterMassUtility.MassEpsilon)
                {
                    anyOverweight = true;
                }
            }

            if (!anyOverweight)
            {
                return false;
            }

            float moved = 0f;
            List<ThingOwner> owners = new List<ThingOwner>();
            List<Thing> candidates = new List<Thing>();

            for (int g = 0; g < n; g++)
            {
                CompTransporter pod = group[g];
                if (pod == null || pod.parent == null || !pod.parent.Spawned)
                {
                    continue;
                }
                if (masses[g] <= pod.MassCapacity + TransporterMassUtility.MassEpsilon)
                {
                    continue;
                }

                // Move surplus out of boarded passengers' inventories first, then pod cargo last.
                owners.Clear();
                for (int i = 0; i < pod.innerContainer.Count; i++)
                {
                    Pawn p = pod.innerContainer[i] as Pawn;
                    if (p != null && p.inventory != null && p.inventory.innerContainer.Count > 0)
                    {
                        owners.Add(p.inventory.innerContainer);
                    }
                }
                owners.Add(pod.innerContainer);

                for (int o = 0; o < owners.Count; o++)
                {
                    ThingOwner owner = owners[o];
                    candidates.Clear();
                    for (int i = 0; i < owner.Count; i++)
                    {
                        if (!(owner[i] is Pawn))
                        {
                            candidates.Add(owner[i]);
                        }
                    }
                    candidates.SortByDescending(t => t.GetStatValue(StatDefOf.Mass));

                    for (int i = 0; i < candidates.Count; i++)
                    {
                        float excess = masses[g] - pod.MassCapacity;
                        if (excess <= TransporterMassUtility.MassEpsilon)
                        {
                            break;
                        }
                        Thing t = candidates[i];
                        if (t == null || t.Destroyed)
                        {
                            continue;
                        }
                        float unit = t.GetStatValue(StatDefOf.Mass);
                        if (unit <= 0f)
                        {
                            continue;
                        }

                        int need = Mathf.Min(t.stackCount, Mathf.CeilToInt(excess / unit - TransporterMassUtility.UnitMassEpsilon));
                        while (need > 0 && owner.Contains(t))
                        {
                            int targetIdx = FindMostFreePodIndex(group, masses, g);
                            if (targetIdx < 0)
                            {
                                break;
                            }
                            CompTransporter target = group[targetIdx];
                            int fit = Mathf.FloorToInt((target.MassCapacity - masses[targetIdx]) / unit + TransporterMassUtility.UnitMassEpsilon);
                            if (fit <= 0)
                            {
                                // Never drop items onto the ground automatically before launch.
                                // Leave the cargo inside so ValidateLaunchConditions blocks/aborts the launch instead.
                                break;
                            }

                            // Measure actual transferred count via stack delta (TryTransferToContainer's return
                            // value can be smaller when merging into an existing stack).
                            int before = t.stackCount;
                            owner.TryTransferToContainer(t, target.innerContainer, Mathf.Min(need, fit));
                            int done = owner.Contains(t) ? before - t.stackCount : before;
                            if (done <= 0)
                            {
                                break;
                            }
                            float deltaMass = unit * done;
                            moved += deltaMass;
                            masses[g] -= deltaMass;
                            masses[targetIdx] += deltaMass;
                            need -= done;
                            TransporterMassUtility.MarkMassUsageDirty(target);
                        }
                    }
                }
                TransporterMassUtility.MarkMassUsageDirty(pod);
            }

            if (moved > TransporterMassUtility.MassEpsilon)
            {
                Messages.Message(
                    "LaunchScheduler_Rebalanced".Translate(moved.ToString("F0")),
                    lookTargetThing != null ? new LookTargets(lookTargetThing) : LookTargets.Invalid,
                    MessageTypeDefOf.NeutralEvent,
                    historical: false);
                return true;
            }
            return false;
        }

        private static int FindMostFreePodIndex(List<CompTransporter> group, float[] masses, int exceptIndex)
        {
            int bestIdx = -1;
            float bestFree = 0f;
            for (int g = 0; g < group.Count; g++)
            {
                if (g == exceptIndex)
                {
                    continue;
                }
                CompTransporter c = group[g];
                if (c == null || c.parent == null || !c.parent.Spawned)
                {
                    continue;
                }
                float free = c.MassCapacity - masses[g];
                if (free > bestFree)
                {
                    bestFree = free;
                    bestIdx = g;
                }
            }
            return bestIdx;
        }
    }

    [HarmonyPatch(typeof(Dialog_LoadTransporters), "CheckForErrors")]
    public static class PodCapacityPreCheck
    {
        [HarmonyPostfix]
        public static void Postfix(Dialog_LoadTransporters __instance, ref bool __result)
        {
            PodMassBalancer.CheckForErrors_Postfix(__instance, ref __result);
        }
    }
}
