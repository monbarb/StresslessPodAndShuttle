using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace LaunchScheduler
{
    /// <summary>
    /// Adds right-click quick boarding options when one or more controllable colonists are selected
    /// and the player right-clicks a transport pod or Odyssey shuttle:
    /// - Checks mass capacity upfront before issuing EnterTransporter.
    /// - Distributes multi-selected colonists across available pods in the same contiguous lane.
    /// - Offers "Board" and "Board and schedule launch".
    /// </summary>
    [HarmonyPatch(typeof(ThingWithComps), "GetFloatMenuOptions", new[] { typeof(Pawn) })]
    public static class QuickBoardPatch
    {
        [HarmonyPostfix]
        public static IEnumerable<FloatMenuOption> Postfix(IEnumerable<FloatMenuOption> __result, ThingWithComps __instance, Pawn selPawn)
        {
            // Fast zero-allocation exit for every non-transporter right-click in the game.
            if (__instance == null || !__instance.Spawned || __instance.Faction != Faction.OfPlayer)
            {
                return __result;
            }
            CompTransporter ct = __instance.GetComp<CompTransporter>();
            if (ct == null)
            {
                return __result;
            }
            if (selPawn == null || !selPawn.IsColonistPlayerControlled || selPawn.Dead || selPawn.Downed)
            {
                return __result;
            }
            return AppendQuickBoardOptions(__result, __instance, ct, selPawn);
        }

        private static IEnumerable<FloatMenuOption> AppendQuickBoardOptions(
            IEnumerable<FloatMenuOption> existing,
            ThingWithComps thing,
            CompTransporter ct,
            Pawn selPawn)
        {
            bool hasVanillaEnter = false;
            string enterShuttleWord = "EnterShuttle".Translate().ToString();

            if (existing != null)
            {
                foreach (FloatMenuOption opt in existing)
                {
                    if (opt != null && !opt.Label.NullOrEmpty() && !enterShuttleWord.NullOrEmpty()
                        && opt.Label.Contains(enterShuttleWord))
                    {
                        hasVanillaEnter = true;
                    }
                    yield return opt;
                }
            }

            if (!selPawn.CanReach(thing, PathEndMode.Touch, Danger.Deadly))
            {
                yield break;
            }

            CompLaunchable launchable = ct.Launchable;
            if (launchable != null && ct.Shuttle == null)
            {
                CompLaunchable_TransportPod podLaunchable = launchable as CompLaunchable_TransportPod;
                if (launchable.RequiresFuelingPort && podLaunchable != null && !podLaunchable.ConnectedToFuelingPort)
                {
                    yield break;
                }
            }

            List<Pawn> boarders = CollectSelectedBoarders(ct, selPawn);
            if (boarders.Count == 0)
            {
                yield break;
            }

            List<CompTransporter> lanePods = PodLaneFinder.CollectLanePods(ct);
            Dictionary<CompTransporter, List<Pawn>> plan;
            bool canFit = TryPlanDistribution(lanePods, boarders, out plan);

            string targetLabel = thing.LabelShort;
            CompTransporter target = ct;

            // Show QuickBoard when vanilla has no single-pawn "Enter shuttle" option, OR when multiple colonists are selected.
            if (!hasVanillaEnter || boarders.Count > 1)
            {
                string menuLabel = boarders.Count > 1
                    ? "LaunchScheduler_QuickBoardMulti".Translate(targetLabel, boarders.Count).ToString()
                    : "LaunchScheduler_QuickBoard".Translate(targetLabel).ToString();

                if (!canFit)
                {
                    yield return new FloatMenuOption(
                        menuLabel + " (" + "LaunchScheduler_QuickBoardOverweight".Translate().ToString() + ")",
                        null);
                }
                else
                {
                    Dictionary<CompTransporter, List<Pawn>> capturedPlan = plan;
                    yield return new FloatMenuOption(menuLabel, delegate
                    {
                        ExecutePlan(target, capturedPlan, false);
                    });
                }
            }

            bool alreadyScheduled = target.groupID >= 0
                && LaunchScheduleManager.Current != null
                && LaunchScheduleManager.Current.HasSchedule(target.groupID);

            if (launchable != null && !alreadyScheduled)
            {
                string schedLabel = boarders.Count > 1
                    ? "LaunchScheduler_QuickBoardScheduleMulti".Translate(targetLabel, boarders.Count).ToString()
                    : "LaunchScheduler_QuickBoardSchedule".Translate(targetLabel).ToString();

                if (!canFit)
                {
                    yield return new FloatMenuOption(
                        schedLabel + " (" + "LaunchScheduler_QuickBoardOverweight".Translate().ToString() + ")",
                        null,
                        LaunchSchedulerMod.QuickScheduleClockTex,
                        Color.white);
                }
                else
                {
                    Dictionary<CompTransporter, List<Pawn>> capturedPlan = plan;
                    yield return new FloatMenuOption(
                        schedLabel,
                        delegate
                        {
                            int groupId = ExecutePlan(target, capturedPlan, true);
                            if (target.parent != null && target.parent.Spawned && target.Launchable != null && groupId >= 0 && target.Map != null)
                            {
                                LoadDialogPatches.BeginScheduledDestinationSelection(target.Launchable, groupId, target.Map);
                            }
                        },
                        LaunchSchedulerMod.QuickScheduleClockTex,
                        Color.white);
                }
            }
        }

        private static List<Pawn> CollectSelectedBoarders(CompTransporter transporter, Pawn fallback)
        {
            List<Pawn> result = new List<Pawn>();
            if (Find.Selector != null)
            {
                List<object> selected = Find.Selector.SelectedObjectsListForReading;
                for (int i = 0; i < selected.Count; i++)
                {
                    Pawn p = selected[i] as Pawn;
                    if (p != null
                        && p.Spawned
                        && p.Map == transporter.Map
                        && p.IsColonistPlayerControlled
                        && !p.Dead
                        && !p.Downed
                        && p.CanReach(transporter.parent, PathEndMode.Touch, Danger.Deadly))
                    {
                        if (!result.Contains(p))
                        {
                            result.Add(p);
                        }
                    }
                }
            }
            if (result.Count == 0 && fallback != null)
            {
                result.Add(fallback);
            }
            return result;
        }

        private static float GetTransporterMassUsed(CompTransporter ct)
        {
            float used = TransporterMassUtility.GetContainerMassFresh(ct, IgnorePawnsInventoryMode.IgnoreIfAssignedToUnload);
            if (ct.leftToLoad != null)
            {
                for (int i = 0; i < ct.leftToLoad.Count; i++)
                {
                    TransferableOneWay tr = ct.leftToLoad[i];
                    if (tr == null || tr.CountToTransfer <= 0 || !tr.HasAnyThing)
                    {
                        continue;
                    }
                    if (tr.AnyThing is Pawn)
                    {
                        int remaining = tr.CountToTransfer;
                        if (tr.things != null)
                        {
                            for (int j = 0; j < tr.things.Count && remaining > 0; j++)
                            {
                                Pawn p = tr.things[j] as Pawn;
                                if (p == null)
                                {
                                    continue;
                                }
                                // Avoid double-counting a pawn already inside innerContainer.
                                if (ct.innerContainer != null && ct.innerContainer.Contains(p))
                                {
                                    remaining--;
                                    continue;
                                }
                                used += TransporterMassUtility.GetPawnMass(p, IgnorePawnsInventoryMode.IgnoreIfAssignedToUnload);
                                remaining--;
                            }
                        }
                    }
                    else
                    {
                        used += tr.AnyThing.GetStatValue(StatDefOf.Mass) * tr.CountToTransfer;
                    }
                }
            }
            return used;
        }

        private static bool IsAlreadyInAnyPod(List<CompTransporter> pods, Pawn p)
        {
            for (int i = 0; i < pods.Count; i++)
            {
                CompTransporter ct = pods[i];
                if (ct.innerContainer != null && ct.innerContainer.Contains(p))
                {
                    return true;
                }
                if (AlreadyQueued(ct, p))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Assigns pawns across the lane's pods (heaviest first) so no pod exceeds MassCapacity.
        /// Prefers lanePods[0] (clicked pod) first whenever it fits.
        /// </summary>
        private static bool TryPlanDistribution(
            List<CompTransporter> lanePods,
            List<Pawn> pawns,
            out Dictionary<CompTransporter, List<Pawn>> plan)
        {
            plan = new Dictionary<CompTransporter, List<Pawn>>();
            if (lanePods == null || lanePods.Count == 0 || pawns == null || pawns.Count == 0)
            {
                return false;
            }

            float[] free = new float[lanePods.Count];
            for (int i = 0; i < lanePods.Count; i++)
            {
                free[i] = lanePods[i].MassCapacity - GetTransporterMassUsed(lanePods[i]);
                plan[lanePods[i]] = new List<Pawn>();
            }

            List<Pawn> toBoard = new List<Pawn>();
            List<float> masses = new List<float>();
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn p = pawns[i];
                if (p == null || IsAlreadyInAnyPod(lanePods, p))
                {
                    continue;
                }
                toBoard.Add(p);
                masses.Add(TransporterMassUtility.GetPawnMass(p, IgnorePawnsInventoryMode.IgnoreIfAssignedToUnload));
            }

            // Selection sort descending by mass (small list, C# 4.0 compatible).
            for (int i = 0; i < toBoard.Count - 1; i++)
            {
                int best = i;
                for (int j = i + 1; j < toBoard.Count; j++)
                {
                    if (masses[j] > masses[best])
                    {
                        best = j;
                    }
                }
                if (best != i)
                {
                    Pawn tp = toBoard[i];
                    toBoard[i] = toBoard[best];
                    toBoard[best] = tp;
                    float tm = masses[i];
                    masses[i] = masses[best];
                    masses[best] = tm;
                }
            }

            if (toBoard.Count == 0)
            {
                return true;
            }

            for (int i = 0; i < toBoard.Count; i++)
            {
                Pawn p = toBoard[i];
                float m = masses[i];

                // All selected boarders already passed CanReach(lanePods[0]) in CollectSelectedBoarders.
                int chosenIdx = -1;
                if (free[0] + TransporterMassUtility.MassEpsilon >= m)
                {
                    chosenIdx = 0;
                }
                else
                {
                    float bestFree = -1f;
                    for (int k = 1; k < lanePods.Count; k++)
                    {
                        if (free[k] + TransporterMassUtility.MassEpsilon >= m
                            && free[k] > bestFree
                            && p.CanReach(lanePods[k].parent, PathEndMode.Touch, Danger.Deadly))
                        {
                            bestFree = free[k];
                            chosenIdx = k;
                        }
                    }
                }

                if (chosenIdx < 0)
                {
                    return false;
                }

                free[chosenIdx] -= m;
                plan[lanePods[chosenIdx]].Add(p);
            }

            return true;
        }

        private static int ExecutePlan(CompTransporter clickedPod, Dictionary<CompTransporter, List<Pawn>> plan, bool unifyGroupForLaunch)
        {
            if (clickedPod == null || clickedPod.parent == null || !clickedPod.parent.Spawned || clickedPod.parent.Destroyed)
            {
                return -1;
            }
            if (plan == null || plan.Count == 0)
            {
                return -1;
            }

            int sharedGroupId = clickedPod.groupID;
            if (sharedGroupId < 0)
            {
                sharedGroupId = Find.UniqueIDsManager.GetNextTransporterGroupID();
            }

            // Ensure clickedPod belongs to sharedGroupId even if all newly assigned pawns spilled into sibling pods
            // or all selected pawns were already queued/aboard.
            if (unifyGroupForLaunch)
            {
                clickedPod.groupID = sharedGroupId;
            }

            foreach (KeyValuePair<CompTransporter, List<Pawn>> kvp in plan)
            {
                CompTransporter pod = kvp.Key;
                List<Pawn> assigned = kvp.Value;
                if (pod == null || pod.parent == null || !pod.parent.Spawned || pod.parent.Destroyed)
                {
                    continue;
                }
                if (assigned == null || assigned.Count == 0)
                {
                    continue;
                }

                if (unifyGroupForLaunch)
                {
                    pod.groupID = sharedGroupId;
                }
                else if (pod.groupID < 0)
                {
                    pod.groupID = Find.UniqueIDsManager.GetNextTransporterGroupID();
                }

                for (int i = 0; i < assigned.Count; i++)
                {
                    Pawn p = assigned[i];
                    if (p == null || !p.Spawned || p.Dead || p.Downed || p.Map != pod.Map)
                    {
                        continue;
                    }
                    if (!AlreadyQueued(pod, p))
                    {
                        TransferableOneWay tr = new TransferableOneWay();
                        tr.things.Add(p);
                        tr.AdjustTo(1);
                        pod.AddToTheToLoadList(tr, 1);
                    }
                    Job enterJob = JobMaker.MakeJob(JobDefOf.EnterTransporter, pod.parent);
                    p.jobs.TryTakeOrderedJob(enterJob, JobTag.Misc);
                }
            }

            return sharedGroupId;
        }

        private static bool AlreadyQueued(CompTransporter transporter, Pawn pawn)
        {
            if (transporter.leftToLoad == null)
            {
                return false;
            }
            for (int i = 0; i < transporter.leftToLoad.Count; i++)
            {
                TransferableOneWay tr = transporter.leftToLoad[i];
                if (tr != null && tr.things != null && tr.things.Contains(pawn))
                {
                    return true;
                }
            }
            return false;
        }
    }
}
