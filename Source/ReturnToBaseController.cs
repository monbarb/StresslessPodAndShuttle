using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.Sound;

namespace LaunchScheduler
{
    /// <summary>
    /// Handles "Return to base" scheduling and gizmos across map transporters, world-map MapParents,
    /// and player shuttle caravans, sharing a single return-base discovery and landing-spot resolver.
    /// </summary>
    [HarmonyPatch]
    public static class ReturnToBaseController
    {
        public struct ReturnLandingResolution
        {
            public MapParent targetParent;
            public IntVec3 chosenMarker;
            public IntVec3 chosenCenter;
            public Rot4 chosenRot;
            public int markerNum;
            public bool usedFallback;
            public bool noBeaconMode;
        }

        /// <summary>
        /// Resolves a safe landing spot (preferring shuttle landing beacon pads, falling back to open
        /// space when no beacons exist) for a returning shuttle or pod group.
        /// Shared by initial return scheduling, caravan instant return, and pre-launch revalidation.
        /// </summary>
        public static bool TryResolveReturnLanding(
            PlanetTile baseTile,
            IntVec2 craftSize,
            Rot4 preferredRot,
            int excludeGroupID,
            out ReturnLandingResolution resolution,
            out string failReason)
        {
            resolution = default(ReturnLandingResolution);
            failReason = null;

            MapParent targetParent = Find.WorldObjects != null ? Find.WorldObjects.MapParentAt(baseTile) : null;
            if (targetParent == null || !targetParent.HasMap || targetParent.Map == null)
            {
                failReason = "LaunchScheduler_ReturnBaseMissing".Translate();
                return false;
            }

            LandingMarkerMapComponent markerComp = targetParent.Map.GetComponent<LandingMarkerMapComponent>();
            if (markerComp == null)
            {
                failReason = "LaunchScheduler_ReturnNoOpenSpace".Translate();
                return false;
            }

            LaunchScheduleManager mgr = LaunchScheduleManager.Current;
            List<CellRect> reservedRects = mgr != null
                ? mgr.GetReservedLandingRects(baseTile, excludeGroupID)
                : new List<CellRect>();

            IntVec3 chosenMarker = IntVec3.Invalid;
            IntVec3 chosenCenter = IntVec3.Invalid;
            Rot4 chosenRot = preferredRot;
            int markerNum = 0;
            bool usedFallback = false;
            bool noBeaconMode = markerComp.MarkerCount <= 0;

            if (noBeaconMode)
            {
                if (!markerComp.TryFindSafeOpenSpot(craftSize, preferredRot, reservedRects, out chosenCenter))
                {
                    failReason = "LaunchScheduler_ReturnNoOpenSpace".Translate();
                    return false;
                }
            }
            else if (!markerComp.TryResolveLandingCell(
                craftSize,
                preferredRot,
                reservedRects,
                out chosenMarker,
                out chosenCenter,
                out chosenRot,
                out markerNum,
                out usedFallback))
            {
                failReason = "LaunchScheduler_ReturnNoSpace".Translate();
                return false;
            }

            resolution.targetParent = targetParent;
            resolution.chosenMarker = chosenMarker;
            resolution.chosenCenter = chosenCenter;
            resolution.chosenRot = chosenRot;
            resolution.markerNum = markerNum;
            resolution.usedFallback = usedFallback;
            resolution.noBeaconMode = noBeaconMode;
            return true;
        }

        /// <summary>
        /// Finds all player home maps other than <paramref name="excludeMap"/>.
        /// </summary>
        public static List<LaunchScheduleManager.ReturnBaseEntry> FindAllPlayerBases(Map excludeMap)
        {
            List<LaunchScheduleManager.ReturnBaseEntry> results = new List<LaunchScheduleManager.ReturnBaseEntry>();
            List<Map> maps = Find.Maps;
            if (maps == null)
            {
                return results;
            }
            for (int i = 0; i < maps.Count; i++)
            {
                Map m = maps[i];
                if (m == null || !m.IsPlayerHome || m == excludeMap)
                {
                    continue;
                }
                LandingMarkerMapComponent markerComp = m.GetComponent<LandingMarkerMapComponent>();
                int count = markerComp != null ? markerComp.MarkerCount : 0;
                string label = m.Parent != null ? m.Parent.LabelCap.ToString() : m.Tile.ToString();
                results.Add(new LaunchScheduleManager.ReturnBaseEntry
                {
                    tile = m.Tile,
                    label = label,
                    markerCount = count
                });
            }
            return results;
        }

        /// <summary>
        /// Filters candidate bases to those reachable from <paramref name="originTile"/> at <paramref name="launchable"/>'s current fuel.
        /// </summary>
        public static List<LaunchScheduleManager.ReturnBaseEntry> FilterBasesInRange(
            List<LaunchScheduleManager.ReturnBaseEntry> candidates,
            PlanetTile originTile,
            CompLaunchable launchable)
        {
            List<LaunchScheduleManager.ReturnBaseEntry> inRange = new List<LaunchScheduleManager.ReturnBaseEntry>();
            if (candidates == null || launchable == null || !originTile.Valid)
            {
                return inRange;
            }
            float fuel = launchable.FuelLevel;
            for (int i = 0; i < candidates.Count; i++)
            {
                LaunchScheduleManager.ReturnBaseEntry entry = candidates[i];
                // Different layers (e.g. orbit -> surface): vanilla only allows it when the layers are connected.
                if (originTile.Layer != entry.tile.Layer && !originTile.Layer.HasConnectionPathTo(entry.tile.Layer))
                {
                    continue;
                }
                int maxDist = launchable.MaxLaunchDistanceAtFuelLevel(fuel, entry.tile.Layer);
                // canTraverseLayers must be true like vanilla CompLaunchable; otherwise an orbit -> surface
                // distance is always int.MaxValue and every home base is wrongly reported as out of range.
                int dist = Find.WorldGrid.TraversalDistanceBetween(originTile, entry.tile, passImpassable: true, maxDist: int.MaxValue, canTraverseLayers: true);
                if (maxDist < 0 || (dist >= 0 && dist <= maxDist))
                {
                    inRange.Add(entry);
                }
            }
            return inRange;
        }

        /// <summary>
        /// Quick check (zero allocations) for whether any other player home map exists.
        /// </summary>
        public static bool HasAnyOtherPlayerBase(Map excludeMap)
        {
            List<Map> maps = Find.Maps;
            if (maps == null)
            {
                return false;
            }
            for (int i = 0; i < maps.Count; i++)
            {
                Map m = maps[i];
                if (m != null && m.IsPlayerHome && m != excludeMap)
                {
                    return true;
                }
            }
            return false;
        }

        public static void ScheduleReturnToBase(List<CompTransporter> transporters, PlanetTile baseTile)
        {
            if (transporters == null || transporters.Count == 0)
            {
                return;
            }
            CompTransporter primary = transporters[0];
            if (primary == null || primary.parent == null || primary.Map == null || !baseTile.Valid)
            {
                return;
            }

            int groupID = primary.groupID;
            LaunchScheduleManager manager = LaunchScheduleManager.Current;
            if (manager == null || groupID < 0)
            {
                return;
            }

            bool isShuttle = primary.Shuttle != null;
            IntVec2 craftSize = isShuttle ? primary.parent.def.size : IntVec2.One;
            Rot4 preferredRot = isShuttle
                ? (LaunchSchedulerModEntry.Settings != null ? LaunchSchedulerModEntry.Settings.PrimaryShuttleRot : Rot4.East)
                : Rot4.North;

            ReturnLandingResolution res;
            string failReason;
            if (!TryResolveReturnLanding(baseTile, craftSize, preferredRot, groupID, out res, out failReason))
            {
                Messages.Message(failReason, new LookTargets(primary.parent), MessageTypeDefOf.RejectInput, historical: false);
                return;
            }

            TransportersArrivalAction arrivalAction = isShuttle
                ? new TransportersArrivalAction_LandInSpecificCell(res.targetParent, res.chosenCenter, res.chosenRot, true)
                : new TransportersArrivalAction_LandInSpecificCell(res.targetParent, res.chosenCenter);

            string baseLabel = res.targetParent.LabelCap.ToString();
            string destLabel;
            if (res.noBeaconMode)
            {
                destLabel = "LaunchScheduler_ReturnDestOpenSpot".Translate(baseLabel).ToString();
            }
            else if (res.usedFallback)
            {
                destLabel = "LaunchScheduler_ReturnDestFallback".Translate(baseLabel, res.markerNum).ToString();
            }
            else
            {
                destLabel = "LaunchScheduler_ReturnDestMarker".Translate(baseLabel, res.markerNum).ToString();
            }

            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            ScheduledLaunch sched = new ScheduledLaunch
            {
                destinationTile = baseTile,
                arrivalAction = arrivalAction,
                originTile = primary.Map.Tile,
                destinationLabel = destLabel,
                scheduledTick = now,
                timeoutBaseTick = now,
                useReturnMarker = true,
                reservedMarkerCell = res.chosenMarker,
                reservedLandingCenter = res.chosenCenter,
                reservedCraftSize = craftSize,
                reservedCraftRot = res.chosenRot
            };

            manager.SetSchedule(groupID, sched);
            if (res.noBeaconMode)
            {
                Messages.Message(
                    "LaunchScheduler_ReturnScheduledNoBeacon".Translate(baseLabel),
                    new LookTargets(primary.parent),
                    MessageTypeDefOf.CautionInput,
                    historical: false);
            }
            else
            {
                Messages.Message(
                    "LaunchScheduler_ReturnScheduled".Translate(destLabel),
                    new LookTargets(primary.parent),
                    MessageTypeDefOf.PositiveEvent,
                    historical: false);
            }
        }

        private static string FormatReturnBaseOptionLabel(LaunchScheduleManager.ReturnBaseEntry entry)
        {
            return entry.markerCount > 0
                ? "LaunchScheduler_ReturnBaseOption".Translate(entry.label, entry.markerCount).ToString()
                : "LaunchScheduler_ReturnBaseOptionNoBeacon".Translate(entry.label).ToString();
        }

        private static void SelectReturnBaseAndRun(
            Map excludeMap,
            PlanetTile originTile,
            CompLaunchable launchable,
            LookTargets messageTarget,
            Action<PlanetTile> onBaseChosen)
        {
            List<LaunchScheduleManager.ReturnBaseEntry> allBases = FindAllPlayerBases(excludeMap);
            if (allBases.Count == 0)
            {
                Messages.Message("LaunchScheduler_ReturnNoBaseInRange".Translate(), messageTarget, MessageTypeDefOf.RejectInput, historical: false);
                return;
            }
            List<LaunchScheduleManager.ReturnBaseEntry> inRange = FilterBasesInRange(allBases, originTile, launchable);
            if (inRange.Count == 0)
            {
                Messages.Message("LaunchScheduler_ReturnOutOfRange".Translate(), messageTarget, MessageTypeDefOf.RejectInput, historical: false);
                return;
            }
            if (inRange.Count == 1)
            {
                onBaseChosen(inRange[0].tile);
                return;
            }

            List<FloatMenuOption> opts = new List<FloatMenuOption>(inRange.Count);
            for (int i = 0; i < inRange.Count; i++)
            {
                LaunchScheduleManager.ReturnBaseEntry entry = inRange[i];
                opts.Add(new FloatMenuOption(FormatReturnBaseOptionLabel(entry), () => onBaseChosen(entry.tile)));
            }
            Find.WindowStack.Add(new FloatMenu(opts));
        }

        public static Command_Action BuildReturnToBaseGizmo(CompTransporter instance)
        {
            if (instance == null || instance.parent == null || instance.parent.Map == null)
            {
                return null;
            }
            CompLaunchable launchable = instance.Launchable;
            if (launchable == null)
            {
                return null;
            }
            // On a player home base, hide "Return to base" unless another player home base exists.
            if (instance.parent.Map.IsPlayerHome && !HasAnyOtherPlayerBase(instance.parent.Map))
            {
                return null;
            }

            return new Command_Action
            {
                defaultLabel = "LaunchScheduler_ReturnToBase".Translate(),
                defaultDesc = "LaunchScheduler_ReturnToBaseDesc".Translate(),
                icon = LaunchSchedulerMod.ReturnToBaseTex,
                action = () =>
                {
                    Map originMap = instance.parent != null ? instance.parent.Map : null;
                    PlanetTile originTile = originMap != null ? originMap.Tile : PlanetTile.Invalid;
                    LookTargets target = instance.parent != null ? new LookTargets(instance.parent) : LookTargets.Invalid;
                    SelectReturnBaseAndRun(originMap, originTile, launchable, target,
                        tile => OpenReturnLoadDialog(instance, tile));
                }
            };
        }

        private static void OpenReturnLoadDialog(CompTransporter primary, PlanetTile baseTile)
        {
            if (primary == null || primary.Map == null || !baseTile.Valid)
            {
                return;
            }
            Map map = primary.Map;
            if (primary.LoadingInProgressOrReadyToLaunch && primary.groupID >= 0)
            {
                List<CompTransporter> existingGroup = new List<CompTransporter>();
                TransporterUtility.GetTransportersInGroup(primary.groupID, map, existingGroup);
                if (existingGroup.Count == 0)
                {
                    existingGroup.Add(primary);
                }
                SoundDefOf.Tick_Tiny.PlayOneShotOnCamera();
                ScheduleDialogContext.OpenReturnBaseDialog(map, existingGroup, baseTile);
                return;
            }

            List<CompTransporter> group = new List<CompTransporter>();
            if (!primary.Groupable)
            {
                group.Add(primary);
            }
            else
            {
                bool wantShuttle = primary.Shuttle != null;
                List<object> selected = Find.Selector.SelectedObjectsListForReading;
                for (int i = 0; i < selected.Count; i++)
                {
                    ThingWithComps twc = selected[i] as ThingWithComps;
                    if (twc == null || twc.Map != map)
                    {
                        continue;
                    }
                    CompTransporter ct = twc.GetComp<CompTransporter>();
                    if (ct == null
                        || !ct.Groupable
                        || ct.LoadingInProgressOrReadyToLaunch
                        || (ct.Shuttle != null) != wantShuttle
                        || ct.Launchable == null)
                    {
                        continue;
                    }
                    if (!group.Contains(ct))
                    {
                        group.Add(ct);
                    }
                }
                if (group.Count == 0)
                {
                    group.Add(primary);
                }
            }

            SoundDefOf.Tick_Tiny.PlayOneShotOnCamera();
            ScheduleDialogContext.OpenReturnBaseDialog(map, group, baseTile);
        }

        [HarmonyPatch(typeof(Caravan), "GetGizmos")]
        [HarmonyPostfix]
        public static void Caravan_GetGizmos_Postfix(Caravan __instance, ref IEnumerable<Gizmo> __result)
        {
            __result = AppendCaravanReturnToBaseGizmo(__instance, __result);
        }

        private static IEnumerable<Gizmo> AppendCaravanReturnToBaseGizmo(Caravan caravan, IEnumerable<Gizmo> gizmos)
        {
            if (gizmos != null)
            {
                foreach (Gizmo g in gizmos)
                {
                    yield return g;
                }
            }

            if (caravan == null || !caravan.IsPlayerControlled || !caravan.Tile.Valid)
            {
                yield break;
            }
            Building_PassengerShuttle shuttleBuilding = caravan.Shuttle;
            if (shuttleBuilding == null)
            {
                yield break;
            }
            CompLaunchable launchable = shuttleBuilding.TryGetComp<CompLaunchable>();
            if (launchable == null)
            {
                yield break;
            }

            yield return new Command_Action
            {
                defaultLabel = "LaunchScheduler_ReturnToBase".Translate(),
                defaultDesc = "LaunchScheduler_ReturnToBaseDesc".Translate(),
                icon = LaunchSchedulerMod.ReturnToBaseCaravanTex,
                action = () =>
                {
                    SelectReturnBaseAndRun(
                        null,
                        caravan.Tile,
                        launchable,
                        new LookTargets(caravan),
                        tile => LaunchCaravanShuttleToBase(caravan, shuttleBuilding, tile));
                }
            };
        }

        private static void LaunchCaravanShuttleToBase(Caravan caravan, Building_PassengerShuttle shuttleBuilding, PlanetTile baseTile)
        {
            IntVec2 craftSize = shuttleBuilding.def.size;
            Rot4 preferredRot = LaunchSchedulerModEntry.Settings != null
                ? LaunchSchedulerModEntry.Settings.PrimaryShuttleRot
                : Rot4.East;

            ReturnLandingResolution res;
            string failReason;
            if (!TryResolveReturnLanding(baseTile, craftSize, preferredRot, -1, out res, out failReason))
            {
                Messages.Message(failReason, new LookTargets(caravan), MessageTypeDefOf.RejectInput, historical: false);
                return;
            }

            TransportersArrivalAction arrivalAction =
                new TransportersArrivalAction_LandInSpecificCell(res.targetParent, res.chosenCenter, res.chosenRot, true);

            LaunchScheduleManager mgr = LaunchScheduleManager.Current;
            if (mgr != null)
            {
                mgr.RegisterInFlightReservation(new ScheduledLaunch
                {
                    destinationTile = baseTile,
                    arrivalAction = arrivalAction,
                    useReturnMarker = true,
                    reservedMarkerCell = res.chosenMarker,
                    reservedLandingCenter = res.chosenCenter,
                    reservedCraftSize = craftSize,
                    reservedCraftRot = res.chosenRot
                });
            }

            CaravanShuttleUtility.LaunchShuttle(caravan, baseTile, arrivalAction);
        }

        [HarmonyPatch(typeof(MapParent), "GetGizmos")]
        [HarmonyPostfix]
        public static void MapParent_GetGizmos_Postfix(MapParent __instance, ref IEnumerable<Gizmo> __result)
        {
            __result = AppendWorldMapReturnToBaseGizmo(__instance, __result);
        }

        private static IEnumerable<Gizmo> AppendWorldMapReturnToBaseGizmo(MapParent mapParent, IEnumerable<Gizmo> gizmos)
        {
            if (gizmos != null)
            {
                foreach (Gizmo g in gizmos)
                {
                    yield return g;
                }
            }

            if (mapParent == null || !mapParent.HasMap || mapParent.Map == null || mapParent.Map.IsPlayerHome)
            {
                yield break;
            }
            if (Find.World == null || mapParent.Map.listerThings == null)
            {
                yield break;
            }

            List<CompTransporter> shuttles = null;
            List<Thing> things = mapParent.Map.listerThings.ThingsInGroup(ThingRequestGroup.Transporter);
            for (int i = 0; i < things.Count; i++)
            {
                ThingWithComps twc = things[i] as ThingWithComps;
                if (twc == null || !twc.Spawned || twc.Faction != Faction.OfPlayer)
                {
                    continue;
                }
                CompTransporter ct = twc.GetComp<CompTransporter>();
                if (ct != null && ct.Shuttle != null && ct.Launchable != null)
                {
                    if (shuttles == null)
                    {
                        shuttles = new List<CompTransporter>(2);
                    }
                    shuttles.Add(ct);
                }
            }
            if (shuttles == null || shuttles.Count == 0)
            {
                yield break;
            }

            if (shuttles.Count == 1)
            {
                Command_Action cmd = BuildReturnToBaseGizmo(shuttles[0]);
                if (cmd != null)
                {
                    yield return cmd;
                }
                yield break;
            }

            yield return new Command_Action
            {
                defaultLabel = "LaunchScheduler_ReturnToBase".Translate(),
                defaultDesc = "LaunchScheduler_ReturnToBaseDesc".Translate(),
                icon = LaunchSchedulerMod.ReturnToBaseTex,
                action = () =>
                {
                    List<FloatMenuOption> options = new List<FloatMenuOption>(shuttles.Count);
                    for (int i = 0; i < shuttles.Count; i++)
                    {
                        CompTransporter ct = shuttles[i];
                        Command_Action sub = BuildReturnToBaseGizmo(ct);
                        if (sub == null)
                        {
                            continue;
                        }
                        string label = ct.parent.LabelCap.ToString();
                        Action subAction = sub.action;
                        options.Add(new FloatMenuOption(label, subAction));
                    }
                    if (options.Count > 0)
                    {
                        Find.WindowStack.Add(new FloatMenu(options));
                    }
                }
            };
        }
    }
}
