// Dev-only test for LaunchViewKeeper / LeaveEmptyMapInstantly. Active only when LS_VIEWTEST names a folder.
// C# 5. Runs all cases in one -quicktest session.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LaunchScheduler
{
    [StaticConstructorOnStartup]
    public static class LSViewTest
    {
        static string dir;
        static readonly List<string> lines = new List<string>();
        static readonly List<string> errors = new List<string>();
        static int fails, wait = 300, step;
        static bool finished;
        static System.Reflection.MethodInfo doSingleTick;
        static Map home;

        static LSViewTest()
        {
            dir = Environment.GetEnvironmentVariable("LS_VIEWTEST");
            if (dir.NullOrEmpty() || !Directory.Exists(dir)) return;
            Harmony h = new Harmony("barbedwire.launchscheduler.viewtest");
            Type me = typeof(LSViewTest);
            h.Patch(AccessTools.Method(typeof(Autosaver), "AutosaverTick"), prefix: new HarmonyMethod(me, "Block"));
            h.Patch(AccessTools.Method(typeof(IncidentWorker), "TryExecute"), prefix: new HarmonyMethod(me, "BlockIncident"));
            h.Patch(AccessTools.Method(typeof(Game), "UpdatePlay"), postfix: new HarmonyMethod(me, "Update"));
            h.Patch(AccessTools.Method(typeof(Log), "Error", new[] { typeof(string) }), prefix: new HarmonyMethod(me, "ErrorPrefix"));
            doSingleTick = AccessTools.Method(typeof(TickManager), "DoSingleTick");
            Log.Message("[LSVIEW] armed " + dir);
        }

        public static bool Block() { return false; }
        public static bool BlockIncident(ref bool __result) { __result = false; return false; }
        public static void ErrorPrefix(string text) { if (errors.Count < 200) errors.Add(text); }

        static void Note(string s)
        {
            Log.Message("[LSVIEW] " + s);
            lines.Add(s);
            File.WriteAllLines(Path.Combine(dir, "result.txt"), lines.ToArray());
        }

        static void Check(bool ok, string what)
        {
            if (!ok) fails++;
            Note((ok ? "  OK   " : "  FAIL ") + what);
        }

        static void Shot(string tag) { File.WriteAllText(Path.Combine(dir, "shot_now.txt"), tag); }

        public static void Update()
        {
            if (finished || Current.ProgramState != ProgramState.Playing || Find.CurrentMap == null) return;
            if (wait > 0) { wait--; return; }
            try { Run(); }
            catch (Exception e)
            {
                fails++; Note("FAIL exception at step " + step + ": " + e);
                Finish();
            }
        }

        static void Ticks(int n) { for (int i = 0; i < n; i++) doSingleTick.Invoke(Find.TickManager, null); }

        static bool WorldShown { get { return Find.World.renderer.wantedMode == WorldRenderMode.Planet; } }

        static int Leaving(Map m)
        {
            if (m == null || !Find.Maps.Contains(m)) return 0;
            return m.listerThings.ThingsInGroup(ThingRequestGroup.ActiveTransporter).Count(t => t is FlyShipLeaving);
        }

        // state shown in the log for each case
        static string View()
        {
            Map cm = Find.CurrentMap;
            string name = cm == null ? "なし" : (cm == home ? "基地" : (cm.Parent == null ? "?" : cm.Parent.LabelCap.ToString()) + "(" + cm.uniqueID + ")");
            return "見ているマップ=" + name + " / ワールド表示=" + (WorldShown ? "あり" : "なし");
        }

        static PlanetTile FreeTileNear(PlanetTile from)
        {
            List<PlanetTile> ring = new List<PlanetTile> { from };
            HashSet<PlanetTile> seen = new HashSet<PlanetTile> { from };
            List<PlanetTile> tmp = new List<PlanetTile>();
            for (int r = 0; r < 6; r++)
            {
                List<PlanetTile> next = new List<PlanetTile>();
                foreach (PlanetTile a in ring)
                {
                    Find.WorldGrid.GetTileNeighbors(a, tmp);
                    foreach (PlanetTile b in tmp)
                        if (seen.Add(b)) next.Add(b);
                }
                foreach (PlanetTile b in next)
                    if (!Find.World.Impassable(b) && !Find.WorldObjects.AnyWorldObjectAt(b)) return b;
                ring = next;
            }
            throw new Exception("no free tile near " + from);
        }

        static Map MakeExpedition()
        {
            PlanetTile tile = FreeTileNear(home.Tile);
            WorldObjectDef def = DefDatabase<WorldObjectDef>.GetNamedSilentFail("Camp") ?? WorldObjectDefOf.Ambush;
            MapParent mp = (MapParent)WorldObjectMaker.MakeWorldObject(def);
            mp.Tile = tile;
            mp.SetFaction(Faction.OfPlayer);
            Find.WorldObjects.Add(mp);
            Map m = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(80, 1, 80), def);
            foreach (Pawn p in m.mapPawns.AllPawnsSpawned.ToList())
                if (p.Faction != Faction.OfPlayer) p.Destroy(DestroyMode.Vanish);
            keepers[m] = Colonist(m, m.Center);   // 空のマップはバニラがすぐ閉じるので、番の人を1人置く
            Note("  遠征先マップを作った: " + def.defName + " tile=" + tile + " 拠点か=" + m.IsPlayerHome);
            return m;
        }

        static IntVec3 OpenSpot(Map m, IntVec3 near)
        {
            IntVec3 c;
            if (!CellFinder.TryFindRandomCellNear(near, m, 30, x => x.Standable(m) && !x.Roofed(m) && x.GetEdifice(m) == null
                && GenAdj.OccupiedRect(x, Rot4.North, new IntVec2(3, 3)).ExpandedBy(2).InBounds(m)
                && GenAdj.OccupiedRect(x, Rot4.North, new IntVec2(3, 3)).ExpandedBy(2).Cells.All(q => q.Standable(m) && q.GetEdifice(m) == null && !q.Roofed(m)), out c))
                c = near;
            return c;
        }

        static Pawn Colonist(Map m, IntVec3 at)
        {
            Pawn p = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
            GenSpawn.Spawn(p, at, m);
            return p;
        }

        // one fuelled pod with a launcher, grouped; optional passengers put inside
        static CompTransporter Pod(Map m, IntVec3 at, params Pawn[] riders)
        {
            ThingDef launcherDef = DefDatabase<ThingDef>.GetNamed("PodLauncher");
            ThingDef podDef = DefDatabase<ThingDef>.GetNamed("TransportPod");
            foreach (IntVec3 c in CellRect.CenteredOn(at, 3))
                if (c.InBounds(m)) foreach (Thing t in c.GetThingList(m).ToList()) if (!(t is Pawn) && t.def.destroyable) t.Destroy(DestroyMode.Vanish);
            Thing l = ThingMaker.MakeThing(launcherDef);
            l.SetFaction(Faction.OfPlayer);
            GenSpawn.Spawn(l, at, m, Rot4.North);
            l.TryGetComp<CompRefuelable>().Refuel(150f);
            IntVec3 portCell = FuelingPortUtility.GetFuelingPortCell(l.Position, l.Rotation);
            Thing pod = ThingMaker.MakeThing(podDef);
            pod.SetFaction(Faction.OfPlayer);
            GenSpawn.Spawn(pod, portCell, m, Rot4.North);
            CompTransporter tr = pod.TryGetComp<CompTransporter>();
            tr.groupID = Find.UniqueIDsManager.GetNextTransporterGroupID();
            foreach (Pawn p in riders)
            {
                if (p.Spawned) p.DeSpawn();
                tr.innerContainer.TryAdd(p);
            }
            Steel(m, at);
            return tr;
        }

        static void Steel(Map m, IntVec3 at)
        {
        }

        static void Launch(CompTransporter tr, Map from, bool scheduled)
        {
            PlanetTile dest = FreeTileNear(from.Tile);
            TransportersArrivalAction act = new TransportersArrivalAction_FormCaravan("MessageTransportPodsArrived");
            CompLaunchable l = tr.parent.TryGetComp<CompLaunchable>();
            if (!l.CanLaunch()) Note("  （CanLaunch が false）");
            if (scheduled) LaunchViewKeeper.LaunchKeepingView(l, dest, act);
            else l.TryLaunch(dest, act);
        }

        static void ShowMap(Map m)
        {
            Current.Game.CurrentMap = m;
            CameraJumper.TryHideWorld();
        }

        static Map exp1, exp2, exp3;
        static readonly Dictionary<Map, Pawn> keepers = new Dictionary<Map, Pawn>();
        static Pawn stayer;
        static int errAt;

        static void Run()
        {
            LaunchSchedulerSettings set = LaunchSchedulerModEntry.Settings;
            switch (step)
            {
                case 0:
                    foreach (Window w in Find.WindowStack.Windows.ToList())
                        if (w.GetType().Name == "EditWindow_Log") w.Close(false);
                    home = Find.CurrentMap;
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                    set.keepViewOnAutoLaunch = true;
                    set.skipLeavingAnimationWhenEmpty = true;
                    exp1 = MakeExpedition();
                    exp2 = MakeExpedition();
                    exp3 = MakeExpedition();
                    errAt = errors.Count;
                    break;

                case 1:
                {
                    Check(Find.Maps.Contains(exp1) && Find.Maps.Contains(exp2) && Find.Maps.Contains(exp3), "遠征先マップが3つある");
                    Note("");
                    Note("■ A バニラの動き（比較用）：遠征先を見ている間に、基地のポッドを MOD を通さずに発射");
                    CompTransporter tr = Pod(home, OpenSpot(home, home.Center), Colonist(home, home.Center));
                    ShowMap(exp1);
                    Launch(tr, home, false);
                    Note("  発射後: " + View());
                    Check(Find.CurrentMap == home, "バニラでは基地へ画面が飛ばされる（原因の確認）");
                    Ticks(400);
                    break;
                }

                case 2:
                {
                    Note("");
                    Note("■ B 予約発射：遠征先を見ている間に、基地のポッドが発射");
                    CompTransporter tr = Pod(home, OpenSpot(home, home.Center), Colonist(home, home.Center));
                    ShowMap(exp1);
                    Launch(tr, home, true);
                    Note("  発射後: " + View() + " / 基地で飛び立ち中 " + Leaving(home));
                    Check(Find.CurrentMap == exp1 && !WorldShown, "画面は遠征先のまま");
                    Check(Leaving(home) > 0, "基地からの発射はアニメーションあり（基地はふつうに発射）");
                    Ticks(400);
                    break;
                }

                case 3:
                {
                    Note("");
                    Note("■ C 予約発射：ワールド地図を見ている間に、基地のポッドが発射");
                    CompTransporter tr = Pod(home, OpenSpot(home, home.Center), Colonist(home, home.Center));
                    ShowMap(exp1);
                    CameraJumper.TryShowWorld();
                    Launch(tr, home, true);
                    Note("  発射後: " + View());
                    Check(WorldShown, "ワールド地図のまま");
                    Ticks(400);
                    break;
                }

                case 4:
                {
                    Note("");
                    Note("■ D 手動発射：遠征先に1人残して、もう1人がポッドで発射");
                    stayer = keepers[exp1];
                    CompTransporter tr = Pod(exp1, OpenSpot(exp1, exp1.Center), Colonist(exp1, exp1.Center));
                    ShowMap(exp1);
                    Launch(tr, exp1, false);
                    Note("  発射後: " + View() + " / 飛び立ち中 " + Leaving(exp1));
                    Check(Leaving(exp1) > 0, "人が残るのでアニメーションあり");
                    Check(Find.CurrentMap == exp1 && !WorldShown, "画面は遠征先のまま");
                    Ticks(400);
                    Check(Find.Maps.Contains(exp1), "人が残っているのでマップは閉じない");
                    break;
                }

                case 5:
                {
                    Note("");
                    Note("■ E 手動発射：遠征先の最後の1人がポッドで発射（誰も残らない）");
                    CompTransporter tr = Pod(exp1, OpenSpot(exp1, exp1.Center), stayer);
                    ShowMap(exp1);
                    Launch(tr, exp1, false);
                    TravellingTransporters tt = Find.WorldObjects.TravellingTransporters.FirstOrDefault(x => x.ContainsPawn(stayer));
                    Note("  発射後: " + View() + " / 飛び立ち中 " + Leaving(exp1) + " / 選択中=" + (Find.WorldSelector.SingleSelectedObject == null ? "なし" : Find.WorldSelector.SingleSelectedObject.LabelCap.ToString()));
                    Check(Leaving(exp1) == 0, "アニメーションなしで、すぐに飛び立った");
                    Check(tt != null, "ワールド上を飛んでいるポッドに乗っている");
                    Check(WorldShown, "ワールド地図に切り替わった");
                    Check(tt != null && Find.WorldSelector.IsSelected(tt), "飛んでいるポッドが選ばれている");
                    Ticks(300);
                    Check(!Find.Maps.Contains(exp1), "誰もいない遠征先マップは閉じられた");
                    Note("  そのあと: " + View());
                    break;
                }

                case 6:
                {
                    Note("");
                    Note("■ F 予約発射：基地を見ている間に、誰も残らない遠征先から発射");
                    CompTransporter tr = Pod(exp2, OpenSpot(exp2, exp2.Center), keepers[exp2]);
                    ShowMap(home);
                    Launch(tr, exp2, true);
                    Note("  発射後: " + View() + " / 飛び立ち中 " + Leaving(exp2));
                    Check(Leaving(exp2) == 0, "アニメーションなしで、すぐに飛び立った");
                    Check(Find.CurrentMap == home && !WorldShown, "見ていないので画面は基地のまま");
                    Ticks(300);
                    Check(!Find.Maps.Contains(exp2), "遠征先マップは閉じられた");
                    break;
                }

                case 7:
                {
                    Note("");
                    Note("■ G 設定オフ：2つともオフにして、誰も残らない遠征先から予約発射（基地を見ている）");
                    set.keepViewOnAutoLaunch = false;
                    set.skipLeavingAnimationWhenEmpty = false;
                    CompTransporter tr = Pod(exp3, OpenSpot(exp3, exp3.Center), keepers[exp3]);
                    ShowMap(home);
                    Launch(tr, exp3, true);
                    Note("  発射後: " + View() + " / 飛び立ち中 " + Leaving(exp3));
                    Check(Leaving(exp3) > 0, "オフなのでアニメーションあり（バニラどおり）");
                    Check(Find.CurrentMap == exp3, "オフなので発射元へ画面が移る（バニラどおり）");
                    set.keepViewOnAutoLaunch = true;
                    set.skipLeavingAnimationWhenEmpty = true;
                    Ticks(600);
                    break;
                }

                default:
                {
                    Note("");
                    List<string> err = errors.Skip(errAt).Distinct().ToList();
                    List<string> mine = err.Where(e => e.IndexOf("LaunchScheduler", StringComparison.OrdinalIgnoreCase) >= 0 || e.IndexOf("ransport", StringComparison.OrdinalIgnoreCase) >= 0
                        || e.IndexOf("Skyfaller", StringComparison.OrdinalIgnoreCase) >= 0 || e.IndexOf("FlyShip", StringComparison.OrdinalIgnoreCase) >= 0 || e.IndexOf("map", StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                    foreach (string e in err.Except(mine).Take(3)) Note("    （ほかの MOD のエラー: " + (e.Length > 160 ? e.Substring(0, 160) : e) + "）");
                    Check(mine.Count == 0, "関係するエラーのログが出ていない");
                    foreach (string e in mine.Take(5)) Note("    エラー: " + (e.Length > 400 ? e.Substring(0, 400) : e));
                    Find.WindowStack.Add(new Dialog_ModSettings(LoadedModManager.GetMod<LaunchSchedulerModEntry>()));
                    step = 100; wait = 60;
                    return;
                }
                case 100:
                {
                    Shot("settings");
                    step = 101; wait = 120;
                    return;
                }
                case 101:
                {
                    Finish();
                    return;
                }
            }
            step++;
            wait = 20;
        }

        static void Finish()
        {
            Note("");
            Note(fails == 0 ? "ALL PASS" : ("FAILS=" + fails));
            Shot("end");
            File.WriteAllText(Path.Combine(dir, "done.txt"), "done");
            finished = true;
        }
    }
}
