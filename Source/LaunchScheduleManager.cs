using System.Collections.Generic;
using System.Text;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;
using Verse.Sound;

namespace LaunchScheduler
{
    public class LaunchScheduleManager : WorldComponent
    {
        private const int TransporterCacheIntervalTicks = 30;
        private const int SanitizeIntervalTicks = 30;
        private const int InFlightReservationFallbackTicks = 60000;
        private const int InFlightGracePeriodTicks = 300;

        public class InFlightMarkerReservation : IExposable
        {
            public PlanetTile tile = PlanetTile.Invalid;
            public IntVec3 center = IntVec3.Invalid;
            public IntVec2 craftSize = IntVec2.One;
            public Rot4 craftRot = Rot4.East;
            public int expireTick = -1;

            public void ExposeData()
            {
                Scribe_Values.Look(ref tile, "tile", PlanetTile.Invalid);
                Scribe_Values.Look(ref center, "center", IntVec3.Invalid);
                Scribe_Values.Look(ref craftSize, "craftSize", IntVec2.One);
                Scribe_Values.Look(ref craftRot, "craftRot", Rot4.East);
                Scribe_Values.Look(ref expireTick, "expireTick", -1);
            }
        }

        public struct ReturnBaseEntry
        {
            public PlanetTile tile;
            public string label;
            public int markerCount;
        }

        private Dictionary<int, ScheduledLaunch> schedules = new Dictionary<int, ScheduledLaunch>();
        private List<InFlightMarkerReservation> inFlightReservations = new List<InFlightMarkerReservation>();
        private List<int> tmpKeys;
        private List<ScheduledLaunch> tmpValues;

        private readonly List<CompTransporter> cachedMapTransporters = new List<CompTransporter>();
        private int cachedTransporterMapId = -1;
        private int cachedTransporterTick = -9999;

        private readonly List<CompTransporter> tickGroupScratch = new List<CompTransporter>(8);

        public static LaunchScheduleManager Current
        {
            get
            {
                return Find.World != null ? Find.World.GetComponent<LaunchScheduleManager>() : null;
            }
        }

        public bool HasAnySchedule
        {
            get
            {
                return schedules != null && schedules.Count > 0;
            }
        }

        public LaunchScheduleManager(World world) : base(world)
        {
            LaunchSchedulerMod.ClearAllRuntimeCaches();
        }

        private void RefreshMapTransportersIfNeeded(Map map, int ticksGame)
        {
            if (cachedTransporterMapId == map.uniqueID
                && ticksGame - cachedTransporterTick < TransporterCacheIntervalTicks
                && ticksGame >= cachedTransporterTick)
            {
                return;
            }
            cachedTransporterMapId = map.uniqueID;
            cachedTransporterTick = ticksGame;
            cachedMapTransporters.Clear();

            List<Thing> things = map.listerThings.ThingsInGroup(ThingRequestGroup.Transporter);
            for (int i = 0; i < things.Count; i++)
            {
                ThingWithComps twc = things[i] as ThingWithComps;
                if (twc == null || !twc.Spawned || twc.Faction != Faction.OfPlayer)
                {
                    continue;
                }
                CompTransporter ct = twc.GetComp<CompTransporter>();
                if (ct != null)
                {
                    cachedMapTransporters.Add(ct);
                }
            }
        }

        public override void WorldComponentUpdate()
        {
            base.WorldComponentUpdate();
            if (Verse.Current.ProgramState != ProgramState.Playing || WorldRendererUtility.WorldRendered)
            {
                return;
            }
            Map map = Find.CurrentMap;
            if (map == null)
            {
                return;
            }

            bool paused = Find.TickManager.Paused;
            float tickRate = Find.TickManager.TickRateMultiplier;
            float dtTicks = paused ? 0f : (Time.deltaTime * 60f * tickRate);
            int ticksGame = Find.TickManager.TicksGame;

            if (schedules != null && schedules.Count > 0)
            {
                foreach (KeyValuePair<int, ScheduledLaunch> kvp in schedules)
                {
                    ScheduledLaunch sched = kvp.Value;
                    if (sched != null && sched.launchCountdownStartTick >= 0)
                    {
                        // Advance sub-tick visual timer at render FPS, clamped tightly to game ticks.
                        float exactTickElapsed = Mathf.Max(0f, ticksGame - sched.launchCountdownStartTick);
                        sched.visualElapsedTicks = Mathf.Clamp(
                            sched.visualElapsedTicks + dtTicks,
                            exactTickElapsed,
                            exactTickElapsed + 1f);
                    }
                }
            }

            RefreshMapTransportersIfNeeded(map, ticksGame);
            for (int i = 0; i < cachedMapTransporters.Count; i++)
            {
                CompTransporter ct = cachedMapTransporters[i];
                if (ct == null || ct.parent == null || !ct.parent.Spawned || ct.Map != map)
                {
                    continue;
                }

                ScheduledLaunch sched = null;
                if (ct.groupID >= 0 && schedules != null)
                {
                    schedules.TryGetValue(ct.groupID, out sched);
                }

                AutoLaunchCountdownOverlay.DrawOccupantBadgeIfNeeded(ct, sched != null);

                if (sched != null)
                {
                    AutoLaunchCountdownOverlay.DrawScheduledOverlay(ct, sched);
                }
                else
                {
                    AutoLaunchCountdownOverlay.DrawUnscheduledMassRingIfNeeded(ct);
                }
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Collections.Look(ref schedules, "schedules", LookMode.Value, LookMode.Deep, ref tmpKeys, ref tmpValues);
            Scribe_Collections.Look(ref inFlightReservations, "inFlightReservations", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (schedules == null)
                {
                    schedules = new Dictionary<int, ScheduledLaunch>();
                }
                if (inFlightReservations == null)
                {
                    inFlightReservations = new List<InFlightMarkerReservation>();
                }
                LaunchSchedulerMod.ClearAllRuntimeCaches();
            }
        }

        public bool HasSchedule(int groupID)
        {
            return groupID >= 0 && schedules != null && schedules.ContainsKey(groupID);
        }

        public ScheduledLaunch GetSchedule(int groupID)
        {
            if (groupID < 0 || schedules == null)
            {
                return null;
            }
            ScheduledLaunch schedule;
            schedules.TryGetValue(groupID, out schedule);
            return schedule;
        }

        public void SetSchedule(int groupID, ScheduledLaunch schedule)
        {
            if (groupID < 0 || schedule == null)
            {
                return;
            }
            schedules[groupID] = schedule;
            if (schedule.useReturnMarker && schedule.destinationTile.Valid)
            {
                NotifyTileReservationsChanged(schedule.destinationTile);
            }
        }

        public bool RemoveSchedule(int groupID)
        {
            if (groupID < 0 || schedules == null)
            {
                return false;
            }
            ScheduledLaunch existing;
            bool hadReturnMarker = schedules.TryGetValue(groupID, out existing)
                && existing != null
                && existing.useReturnMarker
                && existing.destinationTile.Valid;
            PlanetTile notifyTile = hadReturnMarker ? existing.destinationTile : PlanetTile.Invalid;

            bool removed = schedules.Remove(groupID);
            if (removed && notifyTile.Valid)
            {
                NotifyTileReservationsChanged(notifyTile);
            }
            return removed;
        }

        public void RegisterInFlightReservation(ScheduledLaunch schedule)
        {
            if (schedule == null || !schedule.useReturnMarker || !schedule.destinationTile.Valid || !schedule.reservedLandingCenter.IsValid)
            {
                return;
            }
            if (inFlightReservations == null)
            {
                inFlightReservations = new List<InFlightMarkerReservation>();
            }
            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            inFlightReservations.Add(new InFlightMarkerReservation
            {
                tile = schedule.destinationTile,
                center = schedule.reservedLandingCenter,
                craftSize = schedule.reservedCraftSize,
                craftRot = schedule.reservedCraftRot,
                expireTick = now + InFlightReservationFallbackTicks
            });
            NotifyTileReservationsChanged(schedule.destinationTile);
        }

        public void ReleaseInFlightReservationAt(PlanetTile tile, IntVec3 pos)
        {
            ReleaseInFlightReservationAt(tile, pos, IntVec2.One, Rot4.North);
        }

        public void ReleaseInFlightReservationAt(PlanetTile tile, IntVec3 pos, IntVec2 craftSize, Rot4 craftRot)
        {
            if (inFlightReservations == null || inFlightReservations.Count == 0 || !tile.Valid)
            {
                return;
            }
            CellRect landedRect = pos.IsValid ? GenAdj.OccupiedRect(pos, craftRot, craftSize) : CellRect.Empty;
            bool anyRemoved = false;
            for (int i = inFlightReservations.Count - 1; i >= 0; i--)
            {
                InFlightMarkerReservation r = inFlightReservations[i];
                if (r == null)
                {
                    inFlightReservations.RemoveAt(i);
                    continue;
                }
                if (r.tile == tile)
                {
                    CellRect resRect = GenAdj.OccupiedRect(r.center, r.craftRot, r.craftSize);
                    if (resRect.Contains(pos) || (landedRect.Width > 0 && landedRect.Height > 0 && resRect.Overlaps(landedRect)))
                    {
                        inFlightReservations.RemoveAt(i);
                        anyRemoved = true;
                    }
                }
            }
            if (anyRemoved)
            {
                NotifyTileReservationsChanged(tile);
            }
        }

        private static void NotifyTileReservationsChanged(PlanetTile tile)
        {
            if (!tile.Valid || Find.WorldObjects == null)
            {
                return;
            }
            MapParent mp = Find.WorldObjects.MapParentAt(tile);
            if (mp == null || !mp.HasMap || mp.Map == null)
            {
                return;
            }
            LandingMarkerMapComponent markerComp = mp.Map.GetComponent<LandingMarkerMapComponent>();
            if (markerComp != null)
            {
                markerComp.NotifyReservationsChanged();
            }
        }

        private static bool ScheduleGroupStillExists(int groupID, PlanetTile excludeTile)
        {
            if (groupID < 0 || Find.Maps == null)
            {
                return false;
            }
            List<Map> maps = Find.Maps;
            for (int i = 0; i < maps.Count; i++)
            {
                Map m = maps[i];
                if (m == null || m.Tile == excludeTile || m.listerThings == null)
                {
                    continue;
                }
                List<Thing> things = m.listerThings.ThingsInGroup(ThingRequestGroup.Transporter);
                for (int j = 0; j < things.Count; j++)
                {
                    ThingWithComps twc = things[j] as ThingWithComps;
                    if (twc == null || !twc.Spawned)
                    {
                        continue;
                    }
                    CompTransporter ct = twc.GetComp<CompTransporter>();
                    if (ct != null && ct.groupID == groupID)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool HasActiveIncomingFlightTo(PlanetTile tile)
        {
            if (!tile.Valid)
            {
                return false;
            }
            if (Find.WorldObjects != null && Find.WorldObjects.TravellingTransporters != null)
            {
                List<TravellingTransporters> travelling = Find.WorldObjects.TravellingTransporters;
                for (int i = 0; i < travelling.Count; i++)
                {
                    TravellingTransporters tt = travelling[i];
                    if (tt != null && tt.destinationTile == tile)
                    {
                        return true;
                    }
                }
            }
            // Cover the brief liftoff window where a shuttle is still a FlyShipLeaving skyfaller on another map.
            if (Find.Maps != null)
            {
                List<Map> maps = Find.Maps;
                for (int i = 0; i < maps.Count; i++)
                {
                    Map m = maps[i];
                    if (m == null || m.Tile == tile || m.listerThings == null)
                    {
                        continue;
                    }
                    List<Thing> active = m.listerThings.ThingsInGroup(ThingRequestGroup.ActiveTransporter);
                    for (int j = 0; j < active.Count; j++)
                    {
                        FlyShipLeaving f = active[j] as FlyShipLeaving;
                        if (f != null && f.Spawned)
                        {
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        private void PruneStaleInFlightReservations(PlanetTile tile, int now)
        {
            if (inFlightReservations == null || inFlightReservations.Count == 0)
            {
                return;
            }
            bool checkedFlight = false;
            bool hasIncomingFlight = false;
            int graceThreshold = InFlightReservationFallbackTicks - InFlightGracePeriodTicks;
            for (int i = inFlightReservations.Count - 1; i >= 0; i--)
            {
                InFlightMarkerReservation r = inFlightReservations[i];
                if (r == null || (r.expireTick > 0 && now >= r.expireTick))
                {
                    inFlightReservations.RemoveAt(i);
                    continue;
                }
                if (r.tile == tile)
                {
                    bool withinGrace = r.expireTick > 0 && (r.expireTick - now) > graceThreshold;
                    if (!withinGrace)
                    {
                        if (!checkedFlight)
                        {
                            checkedFlight = true;
                            hasIncomingFlight = HasActiveIncomingFlightTo(tile);
                        }
                        if (!hasIncomingFlight)
                        {
                            inFlightReservations.RemoveAt(i);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Returns true if any active scheduled launch or in-flight return reservation targets
        /// a landing spot inside the given pad rectangle on the given tile.
        /// </summary>
        public bool IsPadReserved(PlanetTile tile, CellRect padRect)
        {
            if (!tile.Valid)
            {
                return false;
            }
            if (schedules != null && schedules.Count > 0)
            {
                List<int> staleGroups = null;
                foreach (KeyValuePair<int, ScheduledLaunch> kvp in schedules)
                {
                    ScheduledLaunch s = kvp.Value;
                    if (s != null && s.useReturnMarker && s.destinationTile == tile && s.reservedLandingCenter.IsValid)
                    {
                        if (!ScheduleGroupStillExists(kvp.Key, tile))
                        {
                            if (staleGroups == null)
                            {
                                staleGroups = new List<int>();
                            }
                            staleGroups.Add(kvp.Key);
                            continue;
                        }
                        if (padRect.Contains(s.reservedLandingCenter)
                            || padRect.Overlaps(GenAdj.OccupiedRect(s.reservedLandingCenter, s.reservedCraftRot, s.reservedCraftSize)))
                        {
                            RemoveStaleGroups(staleGroups);
                            return true;
                        }
                    }
                }
                RemoveStaleGroups(staleGroups);
            }
            if (inFlightReservations != null && inFlightReservations.Count > 0)
            {
                int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
                PruneStaleInFlightReservations(tile, now);
                for (int i = 0; i < inFlightReservations.Count; i++)
                {
                    InFlightMarkerReservation r = inFlightReservations[i];
                    if (r != null && r.tile == tile && r.center.IsValid)
                    {
                        if (padRect.Contains(r.center)
                            || padRect.Overlaps(GenAdj.OccupiedRect(r.center, r.craftRot, r.craftSize)))
                        {
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        private void RemoveStaleGroups(List<int> staleGroups)
        {
            if (staleGroups == null)
            {
                return;
            }
            for (int i = 0; i < staleGroups.Count; i++)
            {
                schedules.Remove(staleGroups[i]);
            }
        }

        /// <summary>
        /// Collects occupied rectangles already reserved on the given PlanetTile by other active schedules
        /// or currently in-flight return launches.
        /// </summary>
        public List<CellRect> GetReservedLandingRects(PlanetTile tile, int excludeGroupID)
        {
            List<CellRect> rects = new List<CellRect>();
            if (!tile.Valid)
            {
                return rects;
            }
            if (schedules != null)
            {
                foreach (KeyValuePair<int, ScheduledLaunch> kvp in schedules)
                {
                    if (kvp.Key == excludeGroupID)
                    {
                        continue;
                    }
                    ScheduledLaunch s = kvp.Value;
                    if (s != null && s.useReturnMarker && s.destinationTile == tile && s.reservedLandingCenter.IsValid)
                    {
                        if (ScheduleGroupStillExists(kvp.Key, tile))
                        {
                            rects.Add(GenAdj.OccupiedRect(s.reservedLandingCenter, s.reservedCraftRot, s.reservedCraftSize));
                        }
                    }
                }
            }
            if (inFlightReservations != null && inFlightReservations.Count > 0)
            {
                int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
                PruneStaleInFlightReservations(tile, now);
                for (int i = 0; i < inFlightReservations.Count; i++)
                {
                    InFlightMarkerReservation r = inFlightReservations[i];
                    if (r != null && r.tile == tile && r.center.IsValid)
                    {
                        rects.Add(GenAdj.OccupiedRect(r.center, r.craftRot, r.craftSize));
                    }
                }
            }
            return rects;
        }

        public static List<ReturnBaseEntry> FindAllReturnBases(CompLaunchable launchable)
        {
            Map originMap = (launchable != null && launchable.parent != null) ? launchable.parent.Map : null;
            return ReturnToBaseController.FindAllPlayerBases(originMap);
        }

        public static List<ReturnBaseEntry> FindReturnBasesInRange(CompLaunchable launchable)
        {
            if (launchable == null || launchable.parent == null || !launchable.parent.Spawned || launchable.parent.Map == null)
            {
                return new List<ReturnBaseEntry>();
            }
            List<ReturnBaseEntry> all = ReturnToBaseController.FindAllPlayerBases(launchable.parent.Map);
            return ReturnToBaseController.FilterBasesInRange(all, launchable.parent.Map.Tile, launchable);
        }

        /// <summary>
        /// Re-validates (and if needed re-assigns) the landing beacon / open-spot reservation right before launch.
        /// </summary>
        public bool RevalidateReturnMarkerBeforeLaunch(
            ScheduledLaunch schedule,
            int groupID,
            List<CompTransporter> group,
            out string failReason)
        {
            failReason = null;
            if (schedule == null || !schedule.useReturnMarker)
            {
                return true;
            }

            MapParent targetParent = Find.WorldObjects != null ? Find.WorldObjects.MapParentAt(schedule.destinationTile) : null;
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

            List<CellRect> reservedRects = GetReservedLandingRects(schedule.destinationTile, groupID);
            if (schedule.reservedLandingCenter.IsValid
                && markerComp.CanLandCraftAt(schedule.reservedLandingCenter, schedule.reservedCraftSize, schedule.reservedCraftRot, reservedRects))
            {
                return true;
            }

            ReturnToBaseController.ReturnLandingResolution res;
            if (!ReturnToBaseController.TryResolveReturnLanding(
                schedule.destinationTile,
                schedule.reservedCraftSize,
                schedule.reservedCraftRot,
                groupID,
                out res,
                out failReason))
            {
                return false;
            }

            schedule.reservedMarkerCell = res.chosenMarker;
            schedule.reservedLandingCenter = res.chosenCenter;
            schedule.reservedCraftRot = res.chosenRot;
            bool isShuttle = group != null && group.Count > 0 && group[0] != null && group[0].Shuttle != null;
            schedule.arrivalAction = isShuttle
                ? new TransportersArrivalAction_LandInSpecificCell(res.targetParent, res.chosenCenter, res.chosenRot, true)
                : new TransportersArrivalAction_LandInSpecificCell(res.targetParent, res.chosenCenter);
            NotifyTileReservationsChanged(schedule.destinationTile);
            return true;
        }

        /// <summary>True when pawn is already inside a transporter belonging to an active scheduled launch.</summary>
        public bool IsInScheduledPod(Pawn pawn)
        {
            if (pawn == null || schedules == null || schedules.Count == 0)
            {
                return false;
            }
            CompTransporter ct = pawn.ParentHolder as CompTransporter;
            return ct != null && ct.groupID >= 0 && schedules.ContainsKey(ct.groupID);
        }

        /// <summary>True when pawn is tracked in any active scheduled launch's plannedPawns list.</summary>
        public bool IsPlannedForScheduledLaunch(Pawn pawn)
        {
            if (pawn == null || schedules == null || schedules.Count == 0)
            {
                return false;
            }
            foreach (KeyValuePair<int, ScheduledLaunch> kvp in schedules)
            {
                ScheduledLaunch sched = kvp.Value;
                if (sched != null && sched.plannedPawns != null && sched.plannedPawns.Contains(pawn))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Called from CompTransporter.CompTick when the transporter belongs to a scheduled group.
        /// Processes each scheduled group at most once per tick, checks completion, runs the 1-second
        /// visual countdown, and performs final validation before launching.
        /// </summary>
        public void TryProcessScheduledGroup(CompTransporter transporter)
        {
            if (transporter == null || transporter.groupID < 0)
            {
                return;
            }

            int groupID = transporter.groupID;
            ScheduledLaunch schedule;
            if (!schedules.TryGetValue(groupID, out schedule) || schedule == null)
            {
                return;
            }

            int currentTick = Find.TickManager.TicksGame;
            if (schedule.lastProcessedTick == currentTick)
            {
                // Run once per group per tick regardless of how many pods belong to the group.
                return;
            }
            schedule.lastProcessedTick = currentTick;

            if (Find.WindowStack.IsOpen<Dialog_LoadTransporters>()
                || Find.WorldTargeter.IsTargeting
                || Find.Targeter.IsTargeting
                || schedule.timeoutDialogOpen)
            {
                return;
            }

            if (!transporter.LoadingInProgressOrReadyToLaunch)
            {
                schedule.launchCountdownStartTick = -1;
                return;
            }

            Map map = transporter.Map;
            if (map == null || !Find.Maps.Contains(map))
            {
                RemoveSchedule(groupID);
                Messages.Message(
                    "LaunchScheduler_AutoLaunchAborted".Translate("LaunchScheduler_ReasonNotSpawned".Translate()),
                    MessageTypeDefOf.RejectInput,
                    historical: false);
                return;
            }

            tickGroupScratch.Clear();
            TransporterUtility.GetTransportersInGroup(groupID, map, tickGroupScratch);
            if (tickGroupScratch.Count == 0)
            {
                RemoveSchedule(groupID);
                return;
            }

            // Keep planned pawns together at most once every 60 ticks per group.
            if (schedule.lastKeeperTick < 0 || currentTick - schedule.lastKeeperTick >= PlannedPawnKeeper.Interval)
            {
                schedule.lastKeeperTick = currentTick;
                RunKeeper(schedule, groupID, tickGroupScratch, map);
            }
            if (schedule.keeperHold)
            {
                schedule.launchCountdownStartTick = -1;
                CheckTimeoutAndPrompt(schedule, groupID, tickGroupScratch, map, currentTick);
                return;
            }

            if (transporter.AnyInGroupHasAnythingLeftToLoad)
            {
                if (currentTick % SanitizeIntervalTicks == 0)
                {
                    ScheduledCargoReconciler.SanitizeScheduledLeftToLoad(tickGroupScratch, map);
                }

                if (transporter.AnyInGroupHasAnythingLeftToLoad)
                {
                    schedule.launchCountdownStartTick = -1;
                    CheckTimeoutAndPrompt(schedule, groupID, tickGroupScratch, map, currentTick);
                    return;
                }
            }

            if (LaunchValidationUtility.HasPawnsWaitingToBoard(groupID, map))
            {
                schedule.launchCountdownStartTick = -1;
                CheckTimeoutAndPrompt(schedule, groupID, tickGroupScratch, map, currentTick);
                return;
            }

            if (LaunchValidationUtility.AnyOnCooldown(tickGroupScratch))
            {
                schedule.launchCountdownStartTick = -1;
                return;
            }

            if (transporter.Shuttle != null && !transporter.Shuttle.HasPilot)
            {
                schedule.launchCountdownStartTick = -1;
                return;
            }

            // Loading is finished. Drop empty pods (if others have cargo) and rebalance overweight cargo.
            int leftBehind = DropEmptyPods(tickGroupScratch, map);
            if (leftBehind > 0)
            {
                tickGroupScratch.Clear();
                TransporterUtility.GetTransportersInGroup(groupID, map, tickGroupScratch);
                if (tickGroupScratch.Count == 0)
                {
                    RemoveSchedule(groupID);
                    return;
                }
                if (transporter.groupID != groupID)
                {
                    transporter = tickGroupScratch[0];
                }
                if (LaunchSchedulerModEntry.Settings != null && LaunchSchedulerModEntry.Settings.debugMessages)
                {
                    Messages.Message(
                        "LaunchScheduler_EmptyPodsLeftBehind".Translate(leftBehind),
                        new LookTargets(transporter.parent),
                        MessageTypeDefOf.NeutralEvent,
                        historical: false);
                }
            }

            PodMassBalancer.BalanceOverweight(tickGroupScratch);

            CompLaunchable primaryLaunchable = transporter.Launchable ?? tickGroupScratch[0].Launchable;
            string failReason;
            if (!LaunchValidationUtility.ValidateLaunchConditions(
                    primaryLaunchable,
                    tickGroupScratch,
                    schedule.destinationTile,
                    schedule.arrivalAction,
                    true,
                    out failReason))
            {
                AbortSchedule(groupID, transporter.parent, failReason);
                return;
            }

            // Run a 1-second (60-tick) radial clock countdown before liftoff.
            if (schedule.launchCountdownStartTick < 0)
            {
                schedule.launchCountdownStartTick = currentTick;
                schedule.visualElapsedTicks = 0f;
                PlayAutoLaunchEffects(map, CollectLaunchPositions(tickGroupScratch));
                return;
            }

            if (currentTick - schedule.launchCountdownStartTick < ScheduledLaunch.CountdownDurationTicks)
            {
                return;
            }

            // Final pawn check right before liftoff.
            schedule.lastKeeperTick = currentTick;
            RunKeeper(schedule, groupID, tickGroupScratch, map);
            if (schedule.keeperHold)
            {
                schedule.launchCountdownStartTick = -1;
                return;
            }

            if (schedule.useReturnMarker)
            {
                string markerFail;
                if (!RevalidateReturnMarkerBeforeLaunch(schedule, groupID, tickGroupScratch, out markerFail))
                {
                    AbortSchedule(groupID, transporter.parent, markerFail);
                    return;
                }
            }

            ExecuteScheduledLaunch(schedule, groupID, primaryLaunchable);
        }

        private void AbortSchedule(int groupID, Thing lookTarget, string reason)
        {
            RemoveSchedule(groupID);
            Messages.Message(
                "LaunchScheduler_AutoLaunchAborted".Translate(reason),
                lookTarget != null ? new LookTargets(lookTarget) : LookTargets.Invalid,
                MessageTypeDefOf.RejectInput,
                historical: true);
        }

        private void ExecuteScheduledLaunch(ScheduledLaunch schedule, int groupID, CompLaunchable primaryLaunchable)
        {
            if (schedule.useReturnMarker)
            {
                RegisterInFlightReservation(schedule);
            }
            schedules.Remove(groupID);
            LaunchViewKeeper.LaunchKeepingView(primaryLaunchable, schedule.destinationTile, schedule.arrivalAction);
        }

        private static List<Vector3> CollectLaunchPositions(List<CompTransporter> group)
        {
            List<Vector3> positions = new List<Vector3>(group.Count);
            for (int i = 0; i < group.Count; i++)
            {
                Thing parent = group[i] != null ? group[i].parent : null;
                if (parent != null && parent.Spawned)
                {
                    positions.Add(parent.DrawPos);
                }
            }
            return positions;
        }

        private static void RunKeeper(ScheduledLaunch schedule, int groupID, List<CompTransporter> group, Map map)
        {
            PlannedPawnKeeper.Result r = PlannedPawnKeeper.Process(schedule, groupID, group, map);
            schedule.keeperHold = r == PlannedPawnKeeper.Result.Hold;
        }

        /// <summary>
        /// Takes empty transport pods out of the group (pods only, never shuttles) as long as at least
        /// one pod in the group has cargo. Empty pods remain on their launchers.
        /// </summary>
        private static int DropEmptyPods(List<CompTransporter> group, Map map)
        {
            int withCargo = 0;
            for (int i = 0; i < group.Count; i++)
            {
                CompTransporter t = group[i];
                if (t == null || t.Shuttle != null)
                {
                    return 0;
                }
                if (t.innerContainer != null && t.innerContainer.Count > 0)
                {
                    withCargo++;
                }
            }
            if (withCargo == 0 || withCargo == group.Count)
            {
                return 0;
            }
            int dropped = 0;
            for (int i = 0; i < group.Count; i++)
            {
                if (group[i].innerContainer == null || group[i].innerContainer.Count == 0)
                {
                    group[i].CleanUpLoadingVars(map);
                    dropped++;
                }
            }
            return dropped;
        }

        private static void PlayAutoLaunchEffects(Map map, List<Vector3> launchPositions)
        {
            if (map == null || launchPositions == null || launchPositions.Count == 0)
            {
                return;
            }

            Color autoLaunchTint = new Color(0.35f, 0.88f, 1f, 0.9f);
            for (int i = 0; i < launchPositions.Count; i++)
            {
                Vector3 pos = launchPositions[i];
                if (!pos.InBounds(map))
                {
                    continue;
                }

                if (FleckDefOf.PsycastSkipOuterRingExit != null)
                {
                    FleckCreationData ringData = FleckMaker.GetDataStatic(
                        pos,
                        map,
                        FleckDefOf.PsycastSkipOuterRingExit,
                        1.45f);
                    ringData.instanceColor = autoLaunchTint;
                    map.flecks.CreateFleck(ringData);
                }

                FleckMaker.ThrowLightningGlow(pos, map, 1.65f);
                for (int s = 0; s < 3; s++)
                {
                    Vector3 sparkOffset = new Vector3(Rand.Range(-0.45f, 0.45f), 0f, Rand.Range(-0.45f, 0.45f));
                    FleckMaker.ThrowMicroSparks(pos + sparkOffset, map);
                }
                FleckMaker.ThrowAirPuffUp(pos, map);
            }

            IntVec3 soundCell = launchPositions[0].ToIntVec3();
            if (SoundDefOf.CommsWindow_Open != null && soundCell.InBounds(map))
            {
                SoundDefOf.CommsWindow_Open.PlayOneShot(new TargetInfo(soundCell, map));
            }
        }

        private void CheckTimeoutAndPrompt(
            ScheduledLaunch schedule,
            int groupID,
            List<CompTransporter> group,
            Map map,
            int currentTick)
        {
            if (schedule == null || schedule.timeoutDialogOpen)
            {
                return;
            }
            float timeoutHours = LaunchSchedulerModEntry.Settings != null
                ? LaunchSchedulerModEntry.Settings.timeoutHours
                : 24f;
            if (timeoutHours <= 0.01f)
            {
                return;
            }
            if (schedule.timeoutBaseTick < 0)
            {
                schedule.timeoutBaseTick = schedule.scheduledTick > 0 ? schedule.scheduledTick : currentTick;
            }
            int limitTicks = Mathf.RoundToInt(timeoutHours * GenDate.TicksPerHour);
            if (currentTick - schedule.timeoutBaseTick < limitTicks)
            {
                return;
            }

            schedule.timeoutDialogOpen = true;

            // Use vanilla's "not everything is loaded - launch anyway?" confirmation box.
            Find.WindowStack.Add(new Dialog_MessageBox(
                BuildNotLoadedText(group),
                "Confirm".Translate(),
                delegate
                {
                    schedule.timeoutDialogOpen = false;
                    ForceLaunchPartialGroup(schedule, groupID, map);
                },
                "GoBack".Translate(),
                delegate { WaitAnotherPeriod(schedule); },
                null,
                false,
                null,
                delegate { WaitAnotherPeriod(schedule); }));
        }

        private static void WaitAnotherPeriod(ScheduledLaunch schedule)
        {
            schedule.timeoutDialogOpen = false;
            schedule.timeoutBaseTick = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
        }

        private static string BuildNotLoadedText(List<CompTransporter> group)
        {
            Dictionary<string, int> left = new Dictionary<string, int>();
            List<string> order = new List<string>();
            for (int i = 0; i < group.Count; i++)
            {
                CompTransporter c = group[i];
                if (c == null || c.leftToLoad == null)
                {
                    continue;
                }
                for (int j = 0; j < c.leftToLoad.Count; j++)
                {
                    TransferableOneWay tr = c.leftToLoad[j];
                    if (tr == null || tr.CountToTransfer <= 0 || tr.AnyThing == null)
                    {
                        continue;
                    }
                    Pawn p = tr.AnyThing as Pawn;
                    string label = p != null ? p.LabelShortCap : tr.AnyThing.LabelCapNoCount;
                    int have;
                    if (!left.TryGetValue(label, out have))
                    {
                        order.Add(label);
                    }
                    left[label] = have + tr.CountToTransfer;
                }
            }
            StringBuilder sb = new StringBuilder();
            sb.Append("ConfirmSendNotCompletelyLoadedLaunchable".Translate()).Append(":");
            for (int i = 0; i < order.Count; i++)
            {
                sb.Append("\n  - ").Append(order[i]);
                if (left[order[i]] > 1)
                {
                    sb.Append(" x").Append(left[order[i]]);
                }
            }
            sb.Append("\n\n").Append("ConfirmSendLaunchAnyway".Translate());
            return sb.ToString();
        }

        public void ForceLaunchPartialGroup(ScheduledLaunch schedule, int groupID, Map map)
        {
            if (schedule == null || map == null || !Find.Maps.Contains(map))
            {
                RemoveSchedule(groupID);
                return;
            }

            List<CompTransporter> group = new List<CompTransporter>();
            TransporterUtility.GetTransportersInGroup(groupID, map, group);
            if (group.Count == 0)
            {
                RemoveSchedule(groupID);
                return;
            }

            for (int i = 0; i < group.Count; i++)
            {
                CompTransporter c = group[i];
                if (c != null && c.leftToLoad != null)
                {
                    c.leftToLoad.Clear();
                }
            }
            Lord lord = TransporterUtility.FindLord(groupID, map);
            if (lord != null)
            {
                map.lordManager.RemoveLord(lord);
            }

            DropEmptyPods(group, map);
            group.Clear();
            TransporterUtility.GetTransportersInGroup(groupID, map, group);
            if (group.Count == 0)
            {
                RemoveSchedule(groupID);
                return;
            }

            bool anyCargo = false;
            for (int i = 0; i < group.Count; i++)
            {
                if (group[i] != null && group[i].innerContainer != null && group[i].innerContainer.Count > 0)
                {
                    anyCargo = true;
                    break;
                }
            }
            if (!anyCargo)
            {
                RemoveSchedule(groupID);
                Messages.Message(
                    "LaunchScheduler_TimeoutNothingLoaded".Translate(),
                    new LookTargets(group[0].parent),
                    MessageTypeDefOf.RejectInput,
                    historical: false);
                return;
            }

            PodMassBalancer.BalanceOverweight(group);

            if (schedule.useReturnMarker)
            {
                string markerFail;
                if (!RevalidateReturnMarkerBeforeLaunch(schedule, groupID, group, out markerFail))
                {
                    AbortSchedule(groupID, group[0].parent, markerFail);
                    return;
                }
            }

            CompLaunchable primaryLaunchable = group[0].Launchable;
            string failReason;
            if (!LaunchValidationUtility.ValidateLaunchConditions(
                    primaryLaunchable,
                    group,
                    schedule.destinationTile,
                    schedule.arrivalAction,
                    true,
                    out failReason))
            {
                AbortSchedule(groupID, group[0].parent, failReason);
                return;
            }

            List<Vector3> launchPositions = CollectLaunchPositions(group);
            ExecuteScheduledLaunch(schedule, groupID, primaryLaunchable);
            PlayAutoLaunchEffects(map, launchPositions);
        }
    }
}
