using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace LaunchScheduler
{
    /// <summary>
    /// Dev-only real-time demo driver for recording smooth MP4 clips of:
    ///   1) Shift-click range multi-select inside Dialog_LoadTransporters
    ///   2) Drop-pod auto-launch (loading water-level gauge -> cyan countdown -> liftoff)
    /// Compiled ONLY into a temporary demo DLL when LS_DEMO_DIR is set.
    /// </summary>
    [StaticConstructorOnStartup]
    public static class LSDemoTest
    {
        private static readonly string DemoDir = Environment.GetEnvironmentVariable("LS_DEMO_DIR");
        private static readonly string DemoMode = Environment.GetEnvironmentVariable("LS_DEMO_MODE"); // "shift", "launch", "pod_board", "shuttle_return", "shuttle_launch"
        private static readonly bool CleanMode = Environment.GetEnvironmentVariable("LS_DEMO_CLEAN") == "1";
        private static bool started;
        private static bool finished;
        private static int step;
        private static float nextStepTime;
        private static CompTransporter demoShuttle;
        private static IntVec3 demoMarkerCell = IntVec3.Invalid;
        private static Map demoCampMap;
        private static int demoGroupID = -1;

        private static Map map;
        private static List<CompTransporter> pods = new List<CompTransporter>();
        private static List<Pawn> workers = new List<Pawn>();
        private static Dialog_LoadTransporters activeDialog;
        private static List<TransferableOneWay> itemTrads = new List<TransferableOneWay>();

        static LSDemoTest()
        {
            if (string.IsNullOrEmpty(DemoDir))
            {
                return;
            }
            var h = new Harmony("barbedwire.launchscheduler.demotest");
            h.Patch(AccessTools.Method(typeof(UIRoot_Play), "UIRootOnGUI"),
                postfix: new HarmonyMethod(typeof(LSDemoTest), "OnGUI_Postfix"));
            if (CleanMode)
            {
                MethodInfo drawOverlay = AccessTools.Method(typeof(PawnUIOverlay), "DrawPawnGUIOverlay");
                if (drawOverlay != null)
                {
                    h.Patch(drawOverlay, prefix: new HarmonyMethod(typeof(LSDemoTest), "SkipPawnOverlay"));
                }
            }
            h.Patch(AccessTools.Method(typeof(Autosaver), "AutosaverTick"), prefix: new HarmonyMethod(typeof(LSDemoTest), "SkipPawnOverlay"));
            h.Patch(AccessTools.Method(typeof(IncidentWorker), "TryExecute"), prefix: new HarmonyMethod(typeof(LSDemoTest), "SkipIncident"));
            Log.Message("[LSDemoTest] Armed. Mode=" + DemoMode + " Clean=" + CleanMode + " Dir=" + DemoDir);
        }

        private static bool SkipPawnOverlay() { return false; }
        private static bool SkipIncident(ref bool __result) { __result = false; return false; }

        private static void WriteMarker(string name, string text = "1")
        {
            try { File.WriteAllText(Path.Combine(DemoDir, name), text); } catch { }
        }

        private static void OnGUI_Postfix()
        {
            if (finished || Find.CurrentMap == null || Current.ProgramState != ProgramState.Playing)
            {
                return;
            }
            float now = Time.realtimeSinceStartup;
            if (!started)
            {
                started = true;
                map = Find.CurrentMap;
                if (!map.IsPlayerHome && Find.AnyPlayerHomeMap != null)
                {
                    map = Find.AnyPlayerHomeMap;
                    Current.Game.CurrentMap = map;
                }
                if (CleanMode && Find.ScreenshotModeHandler != null)
                {
                    Find.ScreenshotModeHandler.Active = true;
                }
                step = 0;
                nextStepTime = now + 1.0f;
                return;
            }
            if (now < nextStepTime)
            {
                return;
            }

            try
            {
                if (DemoMode == "shift")
                {
                    StepShiftDemo(now);
                }
                else if (DemoMode == "pod_board")
                {
                    StepPodBoardDemo(now);
                }
                else if (DemoMode == "shuttle_return")
                {
                    StepShuttleReturnDemo(now);
                }
                else if (DemoMode == "shuttle_launch")
                {
                    StepShuttleLaunchDemo(now);
                }
                else
                {
                    StepLaunchDemo(now);
                }
            }
            catch (Exception ex)
            {
                Log.Error("[LSDemoTest] Error: " + ex);
                WriteMarker("done.txt", "error: " + ex.Message);
                finished = true;
            }
        }

        private static IntVec3 ClearAreaAndSpawnPods(int podCount, int[] fuelAmounts)
        {
            // Pick a clean flat center-ish area away from edge
            IntVec3 center = map.Center;
            for (int z = center.z - 8; z <= center.z + 8; z++)
            {
                for (int x = center.x - 10; x <= center.x + 10; x++)
                {
                    IntVec3 c = new IntVec3(x, 0, z);
                    if (!c.InBounds(map)) continue;
                    var things = c.GetThingList(map).ToList();
                    foreach (var th in things)
                    {
                        if (th is Pawn) continue;
                        if (th.def.destroyable) th.Destroy();
                    }
                    map.terrainGrid.SetTerrain(c, TerrainDefOf.Concrete);
                    map.roofGrid.SetRoof(c, null);
                }
            }

            pods.Clear();
            int startX = center.x - (podCount - 1) * 2;
            for (int i = 0; i < podCount; i++)
            {
                IntVec3 lPos = new IntVec3(startX + i * 3, 0, center.z);
                Thing launcher = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("PodLauncher"));
                launcher.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(launcher, lPos, map, Rot4.North);
                var refuel = launcher.TryGetComp<CompRefuelable>();
                if (refuel != null)
                {
                    int fuel = (fuelAmounts != null && i < fuelAmounts.Length) ? fuelAmounts[i] : 150;
                    refuel.Refuel(fuel);
                }

                IntVec3 pPos = FuelingPortUtility.GetFuelingPortCell(launcher.Position, launcher.Rotation);
                Thing pod = ThingMaker.MakeThing(ThingDefOf.TransportPod);
                pod.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(pod, pPos, map, Rot4.North);
                var ct = pod.TryGetComp<CompTransporter>();
                if (ct != null) pods.Add(ct);
            }

            // Spawn a variety of items near the pods
            ThingDef[] defs = new ThingDef[]
            {
                ThingDefOf.Steel,
                ThingDefOf.WoodLog,
                ThingDefOf.Plasteel,
                ThingDefOf.Gold,
                ThingDefOf.Uranium,
                ThingDefOf.Silver,
                ThingDefOf.ComponentIndustrial,
                ThingDefOf.ComponentSpacer,
                ThingDefOf.MedicineIndustrial,
                ThingDefOf.MealSurvivalPack,
                ThingDefOf.Chemfuel,
                ThingDefOf.Cloth
            };
            int[] counts = new int[] { 40, 40, 20, 30, 20, 100, 10, 5, 10, 15, 30, 40 };

            for (int i = 0; i < defs.Length; i++)
            {
                if (defs[i] == null) continue;
                Thing th = ThingMaker.MakeThing(defs[i]);
                th.stackCount = Mathf.Min(counts[i], defs[i].stackLimit);
                IntVec3 pos = new IntVec3(center.x - 5 + (i % 6) * 2, 0, center.z - 3 - (i / 6) * 2);
                GenSpawn.Spawn(th, pos, map);
            }

            return center;
        }

        private static void StepShiftDemo(float now)
        {
            if (step == 0)
            {
                IntVec3 center = ClearAreaAndSpawnPods(2, new[] { 60, 150 });
                Find.CameraDriver.SetRootPosAndSize(center.ToVector3Shifted(), 11f);
                Find.Selector.ClearSelection();
                foreach (var p in pods) Find.Selector.Select(p.parent, false, false);
                nextStepTime = now + 0.8f;
                step = 1;
            }
            else if (step == 1)
            {
                // Open Dialog_LoadTransporters on Items tab
                activeDialog = new Dialog_LoadTransporters(map, pods);
                Find.WindowStack.Add(activeDialog);

                var tabField = AccessTools.Field(typeof(Dialog_LoadTransporters), "tab");
                if (tabField != null)
                {
                    Type tabType = tabField.FieldType;
                    tabField.SetValue(activeDialog, Enum.Parse(tabType, "Items"));
                }

                // Collect item transferables in display order
                var trField = AccessTools.Field(typeof(Dialog_LoadTransporters), "transferables");
                var all = trField != null ? trField.GetValue(activeDialog) as List<TransferableOneWay> : null;
                itemTrads.Clear();
                if (all != null)
                {
                    foreach (var t in all)
                    {
                        if (t != null && t.HasAnyThing && !(t.AnyThing is Pawn))
                        {
                            itemTrads.Add(t);
                        }
                    }
                }
                // Wait a moment so viewer sees clean Items list before selection
                WriteMarker("record_start.txt", "shift");
                nextStepTime = now + 1.5f;
                step = 2;
            }
            else if (step == 2)
            {
                // Click item #1 (normal click -> anchor)
                if (itemTrads.Count > 0)
                {
                    var t0 = itemTrads[0];
                    t0.AdjustTo(t0.GetMaximumToTransfer());
                    NotifyCountChanged(activeDialog);
                    SetShiftAnchor(t0);
                }
                nextStepTime = now + 1.2f;
                step = 3;
            }
            else if (step == 3)
            {
                // Shift-click item #6 -> selects range 1..6 at once!
                if (itemTrads.Count > 6)
                {
                    ApplyShiftSelectRange(0, 6, true);
                    NotifyCountChanged(activeDialog);
                    Messages.Message("Shift + クリック: まとめて選択 (7種類)", MessageTypeDefOf.NeutralEvent, false);
                }
                nextStepTime = now + 2.0f;
                step = 4;
            }
            else if (step == 4)
            {
                // Shift-click item #10 -> extends selection to 1..10
                if (itemTrads.Count > 10)
                {
                    ApplyShiftSelectRange(6, 10, true);
                    NotifyCountChanged(activeDialog);
                    Messages.Message("Shift + クリック: さらに範囲追加 (11種類)", MessageTypeDefOf.NeutralEvent, false);
                }
                nextStepTime = now + 2.0f;
                step = 5;
            }
            else if (step == 5)
            {
                // Shift-click clear range 6..10
                if (itemTrads.Count > 10)
                {
                    ApplyShiftSelectRange(6, 10, false);
                    NotifyCountChanged(activeDialog);
                    Messages.Message("Shift + クリック: まとめて解除", MessageTypeDefOf.NeutralEvent, false);
                }
                nextStepTime = now + 2.0f;
                step = 6;
            }
            else
            {
                WriteMarker("done.txt", "done");
                finished = true;
            }
        }

        private static void SetShiftAnchor(TransferableOneWay trad)
        {
            var lt = AccessTools.Field(typeof(ShiftMultiSelectPatch), "lastTrad");
            if (lt != null) lt.SetValue(null, trad);
        }

        private static void ApplyShiftSelectRange(int a, int b, bool selectOn)
        {
            int lo = Mathf.Min(a, b);
            int hi = Mathf.Max(a, b);
            for (int i = lo; i <= hi && i < itemTrads.Count; i++)
            {
                var t = itemTrads[i];
                if (t == null) continue;
                t.AdjustTo(selectOn ? t.GetMaximumToTransfer() : 0);
            }
        }

        private static void NotifyCountChanged(Dialog_LoadTransporters d)
        {
            var m = AccessTools.Method(typeof(Dialog_LoadTransporters), "CountToTransferChanged");
            if (m != null && d != null) m.Invoke(d, null);
        }

        private static void StepLaunchDemo(float now)
        {
            if (step == 0)
            {
                // 3 pods with fuel 60, 100, 150 -> optimized packing concentrates into fuel 150 pod!
                IntVec3 center = ClearAreaAndSpawnPods(3, new[] { 60, 100, 150 });
                // Ensure the 3 pods are nicely framed horizontally with their launchers
                Find.CameraDriver.SetRootPosAndSize(new Vector3(center.x, 0f, center.z - 0.5f), 8.0f);

                // Ensure existing colonists are nearby and set to Haul
                workers = map.mapPawns.FreeColonistsSpawned.ToList();
                for (int i = 0; i < workers.Count; i++)
                {
                    var p = workers[i];
                    if (p.workSettings != null)
                    {
                        p.workSettings.SetPriority(WorkTypeDefOf.Hauling, 1);
                    }
                    p.drafter.Drafted = false;
                    IntVec3 wp = new IntVec3(center.x - 3 + i * 3, 0, center.z - 5);
                    if (wp.InBounds(map) && wp.Standable(map))
                    {
                        p.Position = wp;
                        p.pather.StopDead();
                        p.jobs.EndCurrentJob(JobCondition.InterruptForced);
                    }
                }

                // Clear selection and select all 3 pods
                Find.Selector.ClearSelection();
                foreach (var c in pods) Find.Selector.Select(c.parent, false, false);

                WriteMarker("record_start.txt", "launch");
                nextStepTime = now + 1.0f;
                step = 1;
            }
            else if (step == 1)
            {
                // Create a clean scheduled launch using real game flow: pick steel + wood + medicine (fits into best-fuel pod!)
                int groupID = Find.UniqueIDsManager.GetNextTransporterGroupID();
                foreach (var c in pods) c.groupID = groupID;

                var thingsToLoad = map.listerThings.ThingsOfDef(ThingDefOf.Steel)
                    .Concat(map.listerThings.ThingsOfDef(ThingDefOf.WoodLog))
                    .Concat(map.listerThings.ThingsOfDef(ThingDefOf.MedicineIndustrial))
                    .Where(t => t != null && t.Spawned && t.Position.DistanceTo(pods[2].parent.Position) < 12f)
                    .ToList();

                // Assign cargo + 1 pawn (so FormCaravan arrival action is always valid!) to the highest-fuel pod (pods[2], fuel 150)
                CompTransporter targetPod = pods[2];
                if (workers.Count > 0)
                {
                    TransferableOneWay ptr = new TransferableOneWay();
                    ptr.things.Add(workers[0]);
                    ptr.AdjustTo(1);
                    targetPod.AddToTheToLoadList(ptr, 1);
                }
                foreach (var th in thingsToLoad)
                {
                    TransferableOneWay tr = new TransferableOneWay();
                    tr.things.Add(th);
                    int qty = Mathf.Min(th.stackCount, th.def == ThingDefOf.Steel ? 40 : (th.def == ThingDefOf.WoodLog ? 40 : 5));
                    tr.AdjustTo(qty);
                    targetPod.AddToTheToLoadList(tr, qty);
                }

                // Pick a valid adjacent land tile (distance 1-2, guaranteed in pod range!)
                PlanetTile origin = map.Tile;
                PlanetTile dest = PlanetTile.Invalid;
                List<PlanetTile> neighbors = new List<PlanetTile>();
                Find.WorldGrid.GetTileNeighbors(origin, neighbors);
                for (int i = 0; i < neighbors.Count; i++)
                {
                    PlanetTile n = neighbors[i];
                    if (n.Valid && !Find.World.Impassable(n) && Find.WorldObjects.SettlementAt(n) == null)
                    {
                        dest = n;
                        break;
                    }
                }
                if (!dest.Valid && neighbors.Count > 0) dest = neighbors[0];

                if (dest.Valid)
                {
                    var schedule = new ScheduledLaunch
                    {
                        destinationTile = dest,
                        arrivalAction = new TransportersArrivalAction_FormCaravan("MessageTransportPodsArrived"),
                        originTile = map.Tile,
                        destinationLabel = LaunchValidationUtility.BuildDestinationLabel(dest),
                        scheduledTick = Find.TickManager.TicksGame
                    };
                    LaunchScheduleManager.Current.SetSchedule(groupID, schedule);
                }

                // Run at fast speed so loading -> rising water gauge -> countdown -> liftoff completes quickly
                Find.TickManager.CurTimeSpeed = TimeSpeed.Fast;
                Find.Selector.ClearSelection();
                nextStepTime = now + 0.5f;
                step = 2;
            }
            else if (step == 2)
            {
                // Watch until pods[2] starts countdown or launches (or timeout 15s)
                if (!pods[2].parent.Spawned)
                {
                    // Launched! Keep recording 1.5s more for liftoff effect
                    nextStepTime = now + 1.5f;
                    step = 3;
                }
                else
                {
                    var sl = LaunchScheduleManager.Current.GetSchedule(pods[2].groupID);
                    if (sl != null && sl.launchCountdownStartTick >= 0)
                    {
                        // Slow back to normal 1x speed so the 1-second cyan clock gauge looks silky smooth!
                        Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                        nextStepTime = now + 2.8f;
                        step = 3;
                    }
                    else
                    {
                        nextStepTime = now + 0.25f;
                    }
                }
            }
            else
            {
                WriteMarker("done.txt", "done");
                finished = true;
            }
        }

        private static PlanetTile PickNearbyLandTile(PlanetTile origin)
        {
            List<PlanetTile> neighbors = new List<PlanetTile>();
            Find.WorldGrid.GetTileNeighbors(origin, neighbors);
            for (int i = 0; i < neighbors.Count; i++)
            {
                PlanetTile n = neighbors[i];
                if (n.Valid && !Find.World.Impassable(n) && !Find.WorldObjects.AnyWorldObjectAt(n))
                {
                    return n;
                }
            }
            return neighbors.Count > 0 ? neighbors[0] : PlanetTile.Invalid;
        }

        private static void ClearFlatArea(Map targetMap, IntVec3 center, int rx, int rz)
        {
            for (int z = center.z - rz; z <= center.z + rz; z++)
            {
                for (int x = center.x - rx; x <= center.x + rx; x++)
                {
                    IntVec3 c = new IntVec3(x, 0, z);
                    if (!c.InBounds(targetMap)) continue;
                    var things = c.GetThingList(targetMap).ToList();
                    foreach (var th in things)
                    {
                        if (th is Pawn) continue;
                        if (th.def.destroyable) th.Destroy(DestroyMode.Vanish);
                    }
                    targetMap.terrainGrid.SetTerrain(c, TerrainDefOf.Concrete);
                    targetMap.roofGrid.SetRoof(c, null);
                }
            }
        }

        private static Pawn SpawnDemoColonist(Map targetMap, IntVec3 pos)
        {
            PawnGenerationRequest req = new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true, allowDowned: false);
            Pawn p = PawnGenerator.GeneratePawn(req);
            GenSpawn.Spawn(p, pos, targetMap);
            if (p.workSettings != null)
            {
                p.workSettings.SetPriority(WorkTypeDefOf.Hauling, 1);
            }
            return p;
        }

        /// <summary>
        /// シーン1: 複数人（6人）が3台のドロップポッドに分乗し、オーバーレイが出て一斉射出されるデモ。
        /// </summary>
        private static void StepPodBoardDemo(float now)
        {
            if (step == 0)
            {
                // Clean area & spawn 3 fueled drop pods side by side (no clutter items)
                IntVec3 center = map.Center;
                ClearFlatArea(map, center, 10, 8);
                pods.Clear();
                for (int i = 0; i < 3; i++)
                {
                    IntVec3 lPos = new IntVec3(center.x - 4 + i * 4, 0, center.z + 1);
                    Thing launcher = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("PodLauncher"));
                    launcher.SetFaction(Faction.OfPlayer);
                    GenSpawn.Spawn(launcher, lPos, map, Rot4.North);
                    CompRefuelable rf = launcher.TryGetComp<CompRefuelable>();
                    if (rf != null) rf.Refuel(150f);

                    IntVec3 pPos = FuelingPortUtility.GetFuelingPortCell(launcher.Position, launcher.Rotation);
                    Thing pod = ThingMaker.MakeThing(ThingDefOf.TransportPod);
                    pod.SetFaction(Faction.OfPlayer);
                    GenSpawn.Spawn(pod, pPos, map, Rot4.North);
                    CompTransporter ct = pod.TryGetComp<CompTransporter>();
                    if (ct != null) pods.Add(ct);
                }

                // Spawn 6 colonists lined up below the pods
                workers.Clear();
                for (int i = 0; i < 6; i++)
                {
                    IntVec3 wp = new IntVec3(center.x - 5 + i * 2, 0, center.z - 4);
                    workers.Add(SpawnDemoColonist(map, wp));
                }

                Find.CameraDriver.SetRootPosAndSize(new Vector3(center.x, 0f, center.z - 0.5f), 8.2f);
                Find.Selector.ClearSelection();
                if (CleanMode && Find.ScreenshotModeHandler != null) Find.ScreenshotModeHandler.Active = true;
                WriteMarker("record_start.txt", "pod_board");
                nextStepTime = now + 0.8f;
                step = 1;
            }
            else if (step == 1)
            {
                demoGroupID = Find.UniqueIDsManager.GetNextTransporterGroupID();
                foreach (var c in pods) c.groupID = demoGroupID;

                // Distribute 2 colonists per pod (分乗)
                for (int i = 0; i < workers.Count; i++)
                {
                    CompTransporter target = pods[i % pods.Count];
                    TransferableOneWay tr = new TransferableOneWay();
                    tr.things.Add(workers[i]);
                    tr.AdjustTo(1);
                    target.AddToTheToLoadList(tr, 1);
                }

                PlanetTile dest = PickNearbyLandTile(map.Tile);
                if (dest.Valid)
                {
                    LaunchScheduleManager.Current.SetSchedule(demoGroupID, new ScheduledLaunch
                    {
                        destinationTile = dest,
                        arrivalAction = new TransportersArrivalAction_FormCaravan("MessageTransportPodsArrived"),
                        originTile = map.Tile,
                        destinationLabel = LaunchValidationUtility.BuildDestinationLabel(dest),
                        scheduledTick = Find.TickManager.TicksGame
                    });
                }
                Find.TickManager.CurTimeSpeed = TimeSpeed.Fast;
                Find.Selector.ClearSelection();
                nextStepTime = now + 0.25f;
                step = 2;
            }
            else if (step == 2)
            {
                bool anyLaunched = pods.Any(c => c == null || c.parent == null || !c.parent.Spawned);
                if (anyLaunched)
                {
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                    nextStepTime = now + 1.8f;
                    step = 3;
                    return;
                }
                ScheduledLaunch sl = LaunchScheduleManager.Current.GetSchedule(demoGroupID);
                if (sl != null && sl.launchCountdownStartTick >= 0)
                {
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                    nextStepTime = now + 2.8f;
                    step = 3;
                    return;
                }
                nextStepTime = now + 0.2f;
            }
            else
            {
                WriteMarker("done.txt", "done");
                finished = true;
            }
        }

        /// <summary>
        /// シーン2: バニラ旅客シャトルで外出先から予約帰還し、拠点の着陸パッドに自動着陸・一斉下船するデモ。
        /// </summary>
        private static void StepShuttleReturnDemo(float now)
        {
            if (step == 0)
            {
                // Place a landing marker pad cleanly at the home base center
                IntVec3 center = map.Center;
                ClearFlatArea(map, center, 10, 8);
                demoMarkerCell = center;
                ThingDef markerDef = DefDatabase<ThingDef>.GetNamedSilentFail("LaunchScheduler_LandingMarker");
                if (markerDef != null)
                {
                    Thing marker = ThingMaker.MakeThing(markerDef);
                    marker.SetFaction(Faction.OfPlayer);
                    GenSpawn.Spawn(marker, demoMarkerCell, map, Rot4.North);
                }

                // Create nearby expedition camp map with a vanilla PassengerShuttle
                PlanetTile campTile = PickNearbyLandTile(map.Tile);
                WorldObjectDef campDef = DefDatabase<WorldObjectDef>.GetNamedSilentFail("Camp") ?? WorldObjectDefOf.Ambush;
                MapParent mp = (MapParent)WorldObjectMaker.MakeWorldObject(campDef);
                mp.Tile = campTile;
                mp.SetFaction(Faction.OfPlayer);
                Find.WorldObjects.Add(mp);
                demoCampMap = GetOrGenerateMapUtility.GetOrGenerateMap(campTile, new IntVec3(80, 1, 80), campDef);

                IntVec3 cCenter = demoCampMap.Center;
                ClearFlatArea(demoCampMap, cCenter, 8, 8);
                ThingDef shuttleDef = DefDatabase<ThingDef>.GetNamed("PassengerShuttle");
                Thing sh = ThingMaker.MakeThing(shuttleDef);
                sh.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(sh, cCenter, demoCampMap, Rot4.East);
                CompRefuelable rf = sh.TryGetComp<CompRefuelable>();
                if (rf != null) rf.Refuel(rf.Props.fuelCapacity);
                demoShuttle = sh.TryGetComp<CompTransporter>();

                workers.Clear();
                for (int i = 0; i < 3; i++)
                {
                    workers.Add(SpawnDemoColonist(demoCampMap, new IntVec3(cCenter.x - 2 + i * 2, 0, cCenter.z - 3)));
                }

                // Focus camera on home landing pad
                Current.Game.CurrentMap = map;
                Find.CameraDriver.SetRootPosAndSize(demoMarkerCell.ToVector3Shifted(), 8.8f);
                Find.Selector.ClearSelection();
                if (CleanMode && Find.ScreenshotModeHandler != null) Find.ScreenshotModeHandler.Active = true;
                WriteMarker("record_start.txt", "shuttle_return");
                nextStepTime = now + 0.8f;
                step = 1;
            }
            else if (step == 1)
            {
                // Schedule return to home base marker using real ReturnToBaseController
                demoGroupID = Find.UniqueIDsManager.GetNextTransporterGroupID();
                demoShuttle.groupID = demoGroupID;
                for (int i = 0; i < workers.Count; i++)
                {
                    // Place pawns inside so return flight triggers smoothly for the landing-pad demo
                    workers[i].DeSpawn(DestroyMode.Vanish);
                    demoShuttle.innerContainer.TryAdd(workers[i]);
                }
                ReturnToBaseController.ScheduleReturnToBase(new List<CompTransporter> { demoShuttle }, map.Tile);
                Find.TickManager.CurTimeSpeed = TimeSpeed.Fast;
                nextStepTime = now + 0.25f;
                step = 2;
            }
            else if (step == 2)
            {
                // Wait until shuttle launches from camp, then slow to 1x as it descends onto the pad
                if (workers.Any(p => p != null && p.Spawned && p.Map == map))
                {
                    // Landed and unloaded! Hold 2.0s so viewer sees clean unloading onto the pad
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                    nextStepTime = now + 2.0f;
                    step = 3;
                    return;
                }
                // Check if shuttle is currently descending on the home map (Skyfaller)
                if (map.listerThings.AllThings.Any(t => t is Skyfaller && t.Position.InHorDistOf(demoMarkerCell, 12f)))
                {
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                }
                nextStepTime = now + 0.15f;
            }
            else
            {
                WriteMarker("done.txt", "done");
                finished = true;
            }
        }

        /// <summary>
        /// シーン3: バニラ旅客シャトルにすべて積み込み→オーバーレイ→カウントダウン→射出（余計な物・動物・他キャラ完全排除）。
        /// </summary>
        private static void StepShuttleLaunchDemo(float now)
        {
            if (step == 0)
            {
                IntVec3 center = map.Center;
                // Wide clean concrete pad so edges never show dirt, trees, rocks, or forbidden items
                ClearFlatArea(map, center, 16, 12);

                // Move existing colonists/animals far away so no stray pawns or pets photobomb the shot
                List<Pawn> existing = map.mapPawns.AllPawnsSpawned.ToList();
                for (int i = 0; i < existing.Count; i++)
                {
                    Pawn ep = existing[i];
                    if (ep == null || ep.Dead) continue;
                    IntVec3 away = new IntVec3(ep.Position.x < center.x ? 5 : map.Size.x - 6, 0, ep.Position.z < center.z ? 5 : map.Size.z - 6);
                    if (away.InBounds(map))
                    {
                        ep.Position = away;
                        if (ep.pather != null) ep.pather.StopDead();
                        if (ep.jobs != null) ep.jobs.EndCurrentJob(JobCondition.InterruptForced);
                    }
                    if (ep.Faction == Faction.OfPlayer && ep.workSettings != null)
                    {
                        ep.workSettings.SetPriority(WorkTypeDefOf.Hauling, 0);
                    }
                }

                ThingDef shuttleDef = DefDatabase<ThingDef>.GetNamed("PassengerShuttle");
                Thing sh = ThingMaker.MakeThing(shuttleDef);
                sh.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(sh, new IntVec3(center.x, 0, center.z + 1), map, Rot4.East);
                CompRefuelable rf = sh.TryGetComp<CompRefuelable>();
                if (rf != null) rf.Refuel(rf.Props.fuelCapacity);
                demoShuttle = sh.TryGetComp<CompTransporter>();

                // Cleanly place 3 colonists right below the shuttle
                workers.Clear();
                for (int i = 0; i < 3; i++)
                {
                    IntVec3 wp = new IntVec3(center.x - 2 + i * 2, 0, center.z - 3);
                    workers.Add(SpawnDemoColonist(map, wp));
                }

                // Place neat cargo piles right next to the shuttle
                Thing steel = ThingMaker.MakeThing(ThingDefOf.Steel);
                steel.stackCount = 45;
                GenSpawn.Spawn(steel, new IntVec3(center.x - 3, 0, center.z - 1), map);
                Thing meds = ThingMaker.MakeThing(ThingDefOf.MedicineIndustrial);
                meds.stackCount = 10;
                GenSpawn.Spawn(meds, new IntVec3(center.x + 3, 0, center.z - 1), map);
                Thing meals = ThingMaker.MakeThing(ThingDefOf.MealSurvivalPack);
                meals.stackCount = 10;
                GenSpawn.Spawn(meals, new IntVec3(center.x, 0, center.z - 1), map);

                // Tight, clean framing on the shuttle + crew + cargo
                Find.CameraDriver.SetRootPosAndSize(new Vector3(center.x, 0f, center.z - 0.1f), 6.2f);
                Find.Selector.ClearSelection();
                if (CleanMode && Find.ScreenshotModeHandler != null) Find.ScreenshotModeHandler.Active = true;
                WriteMarker("record_start.txt", "shuttle_launch");
                nextStepTime = now + 1.0f;
                step = 1;
            }
            else if (step == 1)
            {
                demoGroupID = Find.UniqueIDsManager.GetNextTransporterGroupID();
                demoShuttle.groupID = demoGroupID;
                for (int i = 0; i < workers.Count; i++)
                {
                    TransferableOneWay tr = new TransferableOneWay();
                    tr.things.Add(workers[i]);
                    tr.AdjustTo(1);
                    demoShuttle.AddToTheToLoadList(tr, 1);
                }
                foreach (Thing th in map.listerThings.ThingsOfDef(ThingDefOf.Steel)
                    .Concat(map.listerThings.ThingsOfDef(ThingDefOf.MedicineIndustrial))
                    .Concat(map.listerThings.ThingsOfDef(ThingDefOf.MealSurvivalPack))
                    .Where(t => t != null && t.Spawned && t.Position.DistanceTo(demoShuttle.parent.Position) < 8f))
                {
                    TransferableOneWay tr = new TransferableOneWay();
                    tr.things.Add(th);
                    tr.AdjustTo(th.stackCount);
                    demoShuttle.AddToTheToLoadList(tr, th.stackCount);
                }
                PlanetTile dest = PickNearbyLandTile(map.Tile);
                if (dest.Valid)
                {
                    LaunchScheduleManager.Current.SetSchedule(demoGroupID, new ScheduledLaunch
                    {
                        destinationTile = dest,
                        arrivalAction = new TransportersArrivalAction_FormCaravan("MessageTransportPodsArrived"),
                        originTile = map.Tile,
                        destinationLabel = LaunchValidationUtility.BuildDestinationLabel(dest),
                        scheduledTick = Find.TickManager.TicksGame
                    });
                }
                Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                Find.Selector.ClearSelection();
                nextStepTime = now + 0.4f;
                step = 2;
            }
            else if (step == 2)
            {
                if (demoShuttle == null || demoShuttle.parent == null || !demoShuttle.parent.Spawned)
                {
                    // Shuttle lifted off! Keep recording 2.2s for ascent/smoke
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                    nextStepTime = now + 2.2f;
                    step = 3;
                    return;
                }
                ScheduledLaunch sl = LaunchScheduleManager.Current.GetSchedule(demoGroupID);
                if (sl != null && sl.launchCountdownStartTick >= 0)
                {
                    // Countdown active: keep smooth 1x speed so the ring animation + liftoff look crisp
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                    nextStepTime = now + 3.5f;
                    step = 3;
                    return;
                }
                nextStepTime = now + 0.2f;
            }
            else
            {
                WriteMarker("done.txt", "done");
                finished = true;
            }
        }
    }
}
