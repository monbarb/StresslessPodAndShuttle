using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.Sound;

namespace LaunchScheduler
{
    /// <summary>
    /// Hooks CompTransporter tick, cancellation, inspect string, gizmos, and the self-load safety net.
    /// </summary>
    [HarmonyPatch]
    public static class TransporterLifecyclePatches
    {
        private static readonly List<CompTransporter> GizmoGroupScratch = new List<CompTransporter>(8);

        [HarmonyPatch(typeof(CompTransporter), "CompTick")]
        [HarmonyPostfix]
        public static void CompTransporter_CompTick_Postfix(CompTransporter __instance)
        {
            if (__instance.groupID < 0)
            {
                return;
            }
            LaunchScheduleManager mgr = LaunchScheduleManager.Current;
            if (mgr != null && mgr.HasSchedule(__instance.groupID))
            {
                mgr.TryProcessScheduledGroup(__instance);
            }
        }

        // Safety net: a loader must never pick itself as the thing to load. Vanilla's fallback
        // ("a pawn on the list who needs carrying") does not skip the loader itself, which can
        // create a holder loop that freezes ThingOwnerUtility.GetRootMap.
        [HarmonyPatch(typeof(LoadTransportersJobUtility), "FindThingToLoad")]
        [HarmonyPostfix]
        public static void LoadTransportersJobUtility_FindThingToLoad_Postfix(Pawn p, ref ThingCount __result)
        {
            if (p != null && __result.Thing == p)
            {
                __result = default(ThingCount);
            }
        }

        [HarmonyPatch(typeof(CompTransporter), "CancelLoad", new[] { typeof(Map) })]
        [HarmonyPrefix]
        public static void CompTransporter_CancelLoad_Prefix(CompTransporter __instance)
        {
            if (__instance.groupID >= 0 && LaunchScheduleManager.Current != null)
            {
                LaunchScheduleManager.Current.RemoveSchedule(__instance.groupID);
            }
        }

        [HarmonyPatch(typeof(CompTransporter), "CompInspectStringExtra")]
        [HarmonyPostfix]
        public static void CompTransporter_CompInspectStringExtra_Postfix(CompTransporter __instance, ref string __result)
        {
            if (__instance.groupID < 0 || LaunchScheduleManager.Current == null)
            {
                return;
            }

            ScheduledLaunch schedule = LaunchScheduleManager.Current.GetSchedule(__instance.groupID);
            if (schedule == null)
            {
                return;
            }

            string line = "LaunchScheduler_InspectScheduled".Translate(schedule.destinationLabel ?? schedule.destinationTile.ToString());
            __result = string.IsNullOrEmpty(__result) ? line : __result + "\n" + line;
        }

        [HarmonyPatch(typeof(CompTransporter), "CompGetGizmosExtra")]
        [HarmonyPostfix]
        public static void CompTransporter_CompGetGizmosExtra_Postfix(CompTransporter __instance, ref IEnumerable<Gizmo> __result)
        {
            __result = AppendScheduleGizmos(__instance, __result);
        }

        private static IEnumerable<Gizmo> AppendScheduleGizmos(CompTransporter instance, IEnumerable<Gizmo> gizmos)
        {
            foreach (Gizmo gizmo in gizmos)
            {
                yield return gizmo;
            }

            if (instance == null || instance.parent == null || instance.parent.Faction != Faction.OfPlayer)
            {
                yield break;
            }

            if (instance.Launchable == null)
            {
                yield break;
            }

            LaunchScheduleManager manager = LaunchScheduleManager.Current;
            bool isScheduled = instance.LoadingInProgressOrReadyToLaunch
                && instance.groupID >= 0
                && manager != null
                && manager.HasSchedule(instance.groupID);

            if (isScheduled)
            {
                int targetGroupID = instance.groupID;
                ScheduledLaunch sched = manager.GetSchedule(targetGroupID);
                if (sched != null && sched.launchCountdownStartTick < 0)
                {
                    Map targetMap = instance.Map;
                    bool anyLoaded = HasAnyLoadedCargo(targetGroupID, targetMap);

                    Command_Action launchNowCmd = new Command_Action
                    {
                        defaultLabel = "LaunchScheduler_LaunchNow".Translate(),
                        defaultDesc = "LaunchScheduler_LaunchNowDesc".Translate(),
                        icon = LaunchSchedulerMod.ScheduleLaunchTex,
                        action = () =>
                        {
                            SoundDefOf.Tick_High.PlayOneShotOnCamera();
                            if (LaunchScheduleManager.Current != null)
                            {
                                LaunchScheduleManager.Current.ForceLaunchPartialGroup(sched, targetGroupID, targetMap);
                            }
                        }
                    };
                    if (!anyLoaded)
                    {
                        launchNowCmd.Disable("LaunchScheduler_TimeoutNothingLoaded".Translate());
                    }
                    yield return launchNowCmd;
                }

                yield return new Command_Action
                {
                    defaultLabel = "LaunchScheduler_CancelSchedule".Translate(),
                    defaultDesc = "LaunchScheduler_CancelScheduleDesc".Translate(),
                    icon = LaunchSchedulerMod.CancelScheduleTex,
                    action = () =>
                    {
                        SoundDefOf.Designate_Cancel.PlayOneShotOnCamera();
                        if (LaunchScheduleManager.Current != null)
                        {
                            LaunchScheduleManager.Current.RemoveSchedule(targetGroupID);
                        }
                    }
                };
                yield break;
            }

            if (instance.Shuttle != null && !instance.Shuttle.ShowLoadingGizmos)
            {
                yield break;
            }

            if (!instance.LoadingInProgressOrReadyToLaunch)
            {
                int selectedTransporters = CountSelectedLaunchableTransporters();
                bool isGroup = instance.Groupable && selectedTransporters > 1;

                Command_ScheduleLoad cmd = new Command_ScheduleLoad
                {
                    transComp = instance,
                    defaultLabel = (isGroup ? "LaunchScheduler_ScheduleGroup" : "LaunchScheduler_ScheduleLaunch").Translate(),
                    defaultDesc = (isGroup ? "LaunchScheduler_ScheduleGroupDesc" : "LaunchScheduler_ScheduleLaunchDesc").Translate(),
                    icon = LaunchSchedulerMod.ScheduleLaunchTex
                };

                string disableReason;
                if (!LaunchValidationUtility.CanScheduleLoad(instance, out disableReason))
                {
                    cmd.Disable(disableReason);
                }
                yield return cmd;

                Command_Action retCmd = ReturnToBaseController.BuildReturnToBaseGizmo(instance);
                if (retCmd != null)
                {
                    yield return retCmd;
                }
            }
            else if (instance.groupID >= 0)
            {
                int existingGroupID = instance.groupID;
                Map map = instance.Map;
                yield return new Command_Action
                {
                    defaultLabel = "LaunchScheduler_ScheduleLaunch".Translate(),
                    defaultDesc = "LaunchScheduler_ScheduleLaunchDesc".Translate(),
                    icon = LaunchSchedulerMod.ScheduleLaunchTex,
                    action = () =>
                    {
                        if (map == null)
                        {
                            return;
                        }
                        List<CompTransporter> group = new List<CompTransporter>();
                        TransporterUtility.GetTransportersInGroup(existingGroupID, map, group);
                        if (group.Count == 0)
                        {
                            group.Add(instance);
                        }
                        ScheduleDialogContext.OpenScheduledDialog(map, group);
                    }
                };

                Command_Action retCmd = ReturnToBaseController.BuildReturnToBaseGizmo(instance);
                if (retCmd != null)
                {
                    yield return retCmd;
                }
            }
        }

        private static bool HasAnyLoadedCargo(int groupID, Map map)
        {
            if (groupID < 0 || map == null)
            {
                return false;
            }
            GizmoGroupScratch.Clear();
            TransporterUtility.GetTransportersInGroup(groupID, map, GizmoGroupScratch);
            bool anyLoaded = false;
            for (int i = 0; i < GizmoGroupScratch.Count; i++)
            {
                CompTransporter ct = GizmoGroupScratch[i];
                if (ct != null && ct.innerContainer != null && ct.innerContainer.Count > 0)
                {
                    anyLoaded = true;
                    break;
                }
            }
            GizmoGroupScratch.Clear();
            return anyLoaded;
        }

        private static int CountSelectedLaunchableTransporters()
        {
            int count = 0;
            List<object> selected = Find.Selector.SelectedObjectsListForReading;
            for (int i = 0; i < selected.Count; i++)
            {
                ThingWithComps twc = selected[i] as ThingWithComps;
                if (twc != null
                    && twc.GetComp<CompTransporter>() != null
                    && twc.GetComp<CompLaunchable>() != null)
                {
                    count++;
                }
            }
            return count;
        }
    }
}
