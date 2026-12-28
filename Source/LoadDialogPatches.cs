using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LaunchScheduler
{
    /// <summary>
    /// Hooks Dialog_LoadTransporters and WorldTargeter to drive the one-flow auto-launch sequence,
    /// background world pre-warming, and planned-contents destination menus.
    /// </summary>
    [HarmonyPatch]
    public static class LoadDialogPatches
    {
        private static readonly ConditionalWeakTable<Dialog_LoadTransporters, object> ScheduledDialogs =
            new ConditionalWeakTable<Dialog_LoadTransporters, object>();

        private sealed class ReturnBaseBox
        {
            public PlanetTile tile;
        }

        private static readonly ConditionalWeakTable<Dialog_LoadTransporters, ReturnBaseBox> ReturnBaseDialogs =
            new ConditionalWeakTable<Dialog_LoadTransporters, ReturnBaseBox>();

        private static readonly FieldInfo DialogTransportersField =
            AccessTools.Field(typeof(Dialog_LoadTransporters), "transporters");

        private static CompLaunchable scheduledTargetingLaunchable;
        private static int scheduledTargetingGroupID = -1;
        private static Map scheduledTargetingMap;

        public static void ClearRuntimeState()
        {
            ClearScheduledTargetingContext();
            ScheduleDialogContext.Reset();
        }

        [HarmonyPatch(typeof(Dialog_LoadTransporters), MethodType.Constructor, new[] { typeof(Map), typeof(List<CompTransporter>) })]
        [HarmonyPostfix]
        public static void Dialog_LoadTransporters_Ctor_Postfix(Dialog_LoadTransporters __instance)
        {
            if (ScheduleDialogContext.NextReturnBaseTile.Valid)
            {
                ReturnBaseDialogs.Add(__instance, new ReturnBaseBox { tile = ScheduleDialogContext.NextReturnBaseTile });
            }
            else if (ScheduleDialogContext.NextDialogIsScheduled)
            {
                ScheduledDialogs.Add(__instance, new object());
            }
            // Pre-warm world draw layers in the background even for manual pod/shuttle loads.
            WorldPrewarmHelper.StartPrewarm();
        }

        [HarmonyPatch(typeof(Dialog_LoadTransporters), "DoWindowContents")]
        [HarmonyPostfix]
        public static void Dialog_LoadTransporters_DoWindowContents_Postfix()
        {
            // Throttle to once per rendered frame (Repaint only) so the 1.5 ms budget is never multiplied by IMGUI passes.
            if (WorldPrewarmHelper.IsActive && Event.current != null && Event.current.type == EventType.Repaint)
            {
                WorldPrewarmHelper.Step(1.5);
            }
        }

        [HarmonyPatch(typeof(Window), "PostClose")]
        [HarmonyPostfix]
        public static void Window_PostClose_Postfix(Window __instance)
        {
            if (__instance is Dialog_LoadTransporters)
            {
                if (WorldPrewarmHelper.IsActive)
                {
                    WorldPrewarmHelper.StopAndCleanup();
                }
                ShiftMultiSelectPatch.ClearCache();
            }
        }

        [HarmonyPatch(typeof(Dialog_LoadTransporters), "TryAccept")]
        [HarmonyPostfix]
        public static void Dialog_LoadTransporters_TryAccept_Postfix(Dialog_LoadTransporters __instance, bool __result)
        {
            if (__result)
            {
                HandleDialogAccepted(__instance);
            }
        }

        [HarmonyPatch(typeof(Dialog_LoadTransporters), "DebugTryLoadInstantly")]
        [HarmonyPostfix]
        public static void Dialog_LoadTransporters_DebugTryLoadInstantly_Postfix(Dialog_LoadTransporters __instance)
        {
            if (__instance == null || DialogTransportersField == null)
            {
                return;
            }
            List<CompTransporter> transporters = DialogTransportersField.GetValue(__instance) as List<CompTransporter>;
            if (transporters == null || transporters.Count == 0)
            {
                return;
            }
            bool loaded = false;
            for (int i = 0; i < transporters.Count; i++)
            {
                CompTransporter ct = transporters[i];
                if (ct != null && ct.groupID >= 0 && ct.innerContainer != null && ct.innerContainer.Count > 0)
                {
                    loaded = true;
                    break;
                }
            }
            if (!loaded)
            {
                return;
            }
            HandleDialogAccepted(__instance);
        }

        private static void HandleDialogAccepted(Dialog_LoadTransporters dialog)
        {
            if (dialog == null)
            {
                return;
            }
            if (WorldPrewarmHelper.IsActive)
            {
                WorldPrewarmHelper.StopAndCleanup();
            }
            if (DialogTransportersField == null)
            {
                return;
            }

            ReturnBaseBox returnBox;
            if (ReturnBaseDialogs.TryGetValue(dialog, out returnBox))
            {
                ReturnBaseDialogs.Remove(dialog);
                List<CompTransporter> returnTransporters = DialogTransportersField.GetValue(dialog) as List<CompTransporter>;
                if (returnTransporters != null && returnTransporters.Count > 0)
                {
                    ReturnToBaseController.ScheduleReturnToBase(returnTransporters, returnBox.tile);
                }
                return;
            }

            object dummy;
            if (!ScheduledDialogs.TryGetValue(dialog, out dummy))
            {
                return;
            }
            ScheduledDialogs.Remove(dialog);

            List<CompTransporter> transporters = DialogTransportersField.GetValue(dialog) as List<CompTransporter>;
            if (transporters == null || transporters.Count == 0)
            {
                return;
            }

            CompTransporter primary = transporters[0];
            CompLaunchable launchable = primary != null ? primary.Launchable : null;
            if (launchable == null)
            {
                return;
            }

            BeginScheduledDestinationSelection(launchable, primary.groupID, primary.Map);
        }

        public static void BeginScheduledDestinationSelection(CompLaunchable launchable, int groupID, Map map)
        {
            if (launchable == null || groupID < 0 || map == null)
            {
                return;
            }

            scheduledTargetingLaunchable = launchable;
            scheduledTargetingGroupID = groupID;
            scheduledTargetingMap = map;

            launchable.StartChoosingDestination((PlanetTile destinationTile, TransportersArrivalAction arrivalAction) =>
            {
                ClearScheduledTargetingContext();
                OnDestinationChosen(launchable, groupID, map, destinationTile, arrivalAction);
            });
        }

        private static void ClearScheduledTargetingContext()
        {
            scheduledTargetingLaunchable = null;
            scheduledTargetingGroupID = -1;
            scheduledTargetingMap = null;
        }

        [HarmonyPatch(typeof(WorldTargeter), "StopTargeting")]
        [HarmonyPostfix]
        public static void WorldTargeter_StopTargeting_Postfix()
        {
            ClearScheduledTargetingContext();
        }

        [HarmonyPatch(typeof(CompLaunchable), "GetTransportersFloatMenuOptionsAt")]
        [HarmonyPrefix]
        public static bool CompLaunchable_GetTransportersFloatMenuOptionsAt_Prefix(
            CompLaunchable __instance,
            PlanetTile tile,
            Action<PlanetTile, TransportersArrivalAction> launchAction,
            bool isShuttle,
            ref IEnumerable<FloatMenuOption> __result)
        {
            if (__instance == null
                || __instance != scheduledTargetingLaunchable
                || scheduledTargetingGroupID < 0
                || scheduledTargetingMap == null
                || !Find.Maps.Contains(scheduledTargetingMap))
            {
                return true;
            }

            List<CompTransporter> group = new List<CompTransporter>();
            TransporterUtility.GetTransportersInGroup(scheduledTargetingGroupID, scheduledTargetingMap, group);
            if (group.Count == 0)
            {
                return true;
            }

            List<IThingHolder> plannedPods = PlannedTransporterHolder.BuildList(group);
            __result = BuildPlannedFloatMenuOptions(plannedPods, group, tile, launchAction, isShuttle);
            return false;
        }

        private static IEnumerable<FloatMenuOption> BuildPlannedFloatMenuOptions(
            List<IThingHolder> pods,
            List<CompTransporter> realGroup,
            PlanetTile tile,
            Action<PlanetTile, TransportersArrivalAction> launchAction,
            bool isShuttle)
        {
            bool anything = false;
            if (TransportersArrivalAction_FormCaravan.CanFormCaravanAt(pods, tile)
                && !Find.WorldObjects.AnySettlementBaseAt(tile)
                && !Find.WorldObjects.AnySiteAt(tile))
            {
                anything = true;
                yield return new FloatMenuOption("FormCaravanHere".Translate(), () =>
                {
                    launchAction(tile, new TransportersArrivalAction_FormCaravan(
                        isShuttle ? "MessageShuttleArrived" : "MessageTransportPodsArrived"));
                });
            }

            int groupIdForView = (realGroup != null && realGroup.Count > 0 && realGroup[0] != null)
                ? realGroup[0].groupID
                : -1;

            List<WorldObject> worldObjects = Find.WorldObjects.AllWorldObjects;
            for (int i = 0; i < worldObjects.Count; i++)
            {
                WorldObject wo = worldObjects[i];
                if (wo == null || wo.Tile != tile)
                {
                    continue;
                }

                // Pass realGroup while temporarily exposing planned contents via CompTransporter.GetDirectlyHeldThings
                // so both vanilla and third-party mods see the real CompTransporter/CompShuttle and all planned pawns.
                List<FloatMenuOption> collected = CollectWorldObjectOptions(wo, realGroup, launchAction, isShuttle, groupIdForView);
                for (int k = 0; k < collected.Count; k++)
                {
                    anything = true;
                    yield return collected[k];
                }
            }

            if (!anything && !Find.World.Impassable(tile))
            {
                yield return new FloatMenuOption("TransportPodsContentsWillBeLost".Translate(), () =>
                {
                    string msg = "LaunchScheduler_ConfirmContentsWillBeLost".Translate();
                    Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
                        msg,
                        () => launchAction(tile, null),
                        destructive: true));
                });
            }
        }

        private static List<FloatMenuOption> CollectWorldObjectOptions(
            WorldObject wo,
            List<CompTransporter> realGroup,
            Action<PlanetTile, TransportersArrivalAction> launchAction,
            bool isShuttle,
            int groupIdForView)
        {
            List<FloatMenuOption> options = new List<FloatMenuOption>();
            PlannedTransporterHolder.BeginPlannedView(groupIdForView);
            try
            {
                IEnumerable<FloatMenuOption> source = isShuttle
                    ? wo.GetShuttleFloatMenuOptions(realGroup, launchAction)
                    : wo.GetTransportersFloatMenuOptions(realGroup, launchAction);
                if (source != null)
                {
                    foreach (FloatMenuOption opt in source)
                    {
                        if (opt != null)
                        {
                            options.Add(WrapActionWithPlannedView(opt, groupIdForView));
                        }
                    }
                }
            }
            finally
            {
                PlannedTransporterHolder.EndPlannedView();
            }
            return options;
        }

        /// <summary>
        /// Third-party landing-spot options re-check acceptance inside opt.action when clicked.
        /// Run opt.action inside a reentrant planned view so unboarded pawns are still visible.
        /// </summary>
        private static FloatMenuOption WrapActionWithPlannedView(FloatMenuOption opt, int groupIdForView)
        {
            if (opt == null || opt.action == null || groupIdForView < 0)
            {
                return opt;
            }
            Action original = opt.action;
            opt.action = () =>
            {
                PlannedTransporterHolder.BeginPlannedView(groupIdForView);
                try
                {
                    original();
                }
                finally
                {
                    PlannedTransporterHolder.EndPlannedView();
                }
            };
            return opt;
        }

        private static void OnDestinationChosen(
            CompLaunchable launchable,
            int groupID,
            Map map,
            PlanetTile destinationTile,
            TransportersArrivalAction arrivalAction)
        {
            if (groupID < 0 || map == null || !Find.Maps.Contains(map))
            {
                Messages.Message(
                    "LaunchScheduler_PreCheckFailed".Translate("LaunchScheduler_ReasonNotSpawned".Translate()),
                    MessageTypeDefOf.RejectInput,
                    historical: false);
                CameraJumper.TryHideWorld();
                return;
            }

            List<CompTransporter> group = new List<CompTransporter>();
            TransporterUtility.GetTransportersInGroup(groupID, map, group);
            if (group.Count == 0)
            {
                Messages.Message(
                    "LaunchScheduler_PreCheckFailed".Translate("LaunchScheduler_ReasonNotSpawned".Translate()),
                    MessageTypeDefOf.RejectInput,
                    historical: false);
                CameraJumper.TryHideWorld();
                return;
            }

            string failReason;
            if (!LaunchValidationUtility.ValidateLaunchConditions(
                    launchable,
                    group,
                    destinationTile,
                    arrivalAction,
                    false,
                    out failReason))
            {
                Messages.Message(
                    "LaunchScheduler_PreCheckFailed".Translate(failReason),
                    new LookTargets(launchable.parent),
                    MessageTypeDefOf.RejectInput,
                    historical: false);
                CameraJumper.TryHideWorld();
                return;
            }

            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            string destLabel = LaunchValidationUtility.BuildDestinationLabel(destinationTile);
            ScheduledLaunch schedule = new ScheduledLaunch
            {
                destinationTile = destinationTile,
                arrivalAction = arrivalAction,
                originTile = map.Tile,
                destinationLabel = destLabel,
                scheduledTick = now,
                timeoutBaseTick = now
            };

            if (LaunchScheduleManager.Current != null)
            {
                LaunchScheduleManager.Current.SetSchedule(groupID, schedule);
            }
            CameraJumper.TryHideWorld();
        }
    }
}
