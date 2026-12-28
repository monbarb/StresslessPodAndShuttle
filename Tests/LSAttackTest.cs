// Dev-only test: シャトルで予約発射 → 敵の集落を攻撃して着陸 → 集落を壊さずにそこからまた予約、を再現する。
// 2026-12-12 この手順でゲームが固まった（入植者が自分自身を抱え上げ、GetRootMap が無限ループ）。
// TEST build only (build_lsatk.sh)。LS_AUTOTEST がフォルダを指すときだけ動く。C# 5。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace LaunchScheduler
{
    [StaticConstructorOnStartup]
    public static class LSAttackTest
    {
        static string dir;
        static readonly List<string> lines = new List<string>();
        static int wait = 300, step, stepTick, fails, selfCarry;
        static bool finished;
        static Map home, enemyMap;
        static CompTransporter shuttle;
        static List<Pawn> crew = new List<Pawn>();
        static Settlement target;
        static System.Reflection.MethodInfo doSingleTick;
        static readonly List<string> errors = new List<string>();

        static LSAttackTest()
        {
            dir = Environment.GetEnvironmentVariable("LS_AUTOTEST");
            if (dir.NullOrEmpty() || !Directory.Exists(dir)) return;
            Harmony h = new Harmony("barbedwire.launchscheduler.attacktest");
            Type me = typeof(LSAttackTest);
            h.Patch(AccessTools.Method(typeof(Autosaver), "AutosaverTick"), prefix: new HarmonyMethod(me, "Block"));
            h.Patch(AccessTools.Method(typeof(IncidentWorker), "TryExecute"), prefix: new HarmonyMethod(me, "BlockIncident"));
            h.Patch(AccessTools.Method(typeof(Game), "UpdatePlay"), postfix: new HarmonyMethod(me, "Update"));
            h.Patch(AccessTools.Method(typeof(Log), "Error", new[] { typeof(string) }), prefix: new HarmonyMethod(me, "ErrorPrefix"));
            h.Patch(AccessTools.Method(typeof(Pawn_CarryTracker), "TryStartCarry", new[] { typeof(Thing), typeof(int), typeof(bool) }), prefix: new HarmonyMethod(me, "CarryPrefix"));
            doSingleTick = AccessTools.Method(typeof(TickManager), "DoSingleTick");
            Log.Message("[LSATK] armed " + dir);
        }

        public static bool Block() { return false; }
        public static bool BlockIncident(ref bool __result) { __result = false; return false; }
        public static void ErrorPrefix(string text) { if (errors.Count < 200) errors.Add(text); }

        // 自分自身を抱えようとしたら、そのときの様子を全部書いて止める（止めないとゲームが固まる）
        public static bool CarryPrefix(Pawn_CarryTracker __instance, Thing item, ref int __result)
        {
            Pawn p = __instance.pawn;
            if (item == null || item != p) return true;
            selfCarry++;
            if (selfCarry <= 3)
            {
                Job j = p.CurJob;
                Note("  ★ 自分自身を抱えようとした: " + p.LabelShort
                    + " / 仕事=" + (j == null ? "-" : j.def.defName)
                    + " targetA=" + (j == null ? "-" : j.targetA.ToString()) + " targetB=" + (j == null ? "-" : j.targetB.ToString())
                    + " playerForced=" + (j != null && j.playerForced)
                    + " jobGiver=" + (j == null || j.jobGiver == null ? "-" : j.jobGiver.GetType().Name)
                    + " / 徴兵=" + p.Drafted + " 倒れ=" + p.Downed + " IsFreeColonist=" + p.IsFreeColonist + " IsColonist=" + p.IsColonist
                    + " HostFaction=" + (p.HostFaction == null ? "-" : p.HostFaction.Name) + " 奴隷=" + p.IsSlave
                    + " / duty=" + (p.mindState == null || p.mindState.duty == null ? "-" : p.mindState.duty.def.defName)
                    + " lord=" + (p.GetLord() == null ? "-" : p.GetLord().LordJob.GetType().Name));
                Note("    呼び出し元: " + string.Join(" < ", new StackTrace(1, false).ToString().Split('\n').Select(s => s.Trim()).Where(s => s.Length > 0).Take(16).ToArray()));
            }
            __result = 0;
            return false;
        }

        static void Note(string s)
        {
            Log.Message("[LSATK] " + s);
            lines.Add(s);
            File.WriteAllLines(Path.Combine(dir, "result.txt"), lines.ToArray());
        }

        static void Check(bool ok, string what)
        {
            if (!ok) fails++;
            Note((ok ? "  OK   " : "  FAIL ") + what);
        }

        static void Finish()
        {
            finished = true;
            Note("");
            Note("エラー（Log.Error）: " + errors.Count);
            foreach (string e in errors.Take(10)) Note("  " + (e.Length > 300 ? e.Substring(0, 300) : e));
            Note(fails == 0 ? "ALL OK" : ("FAILS: " + fails));
            File.WriteAllText(Path.Combine(dir, "done.txt"), "done");
        }

        public static void Update()
        {
            if (finished || Current.ProgramState != ProgramState.Playing || Find.CurrentMap == null) return;
            if (wait > 0) { wait--; return; }
            try { Run(); }
            catch (Exception e)
            {
                fails++; Note("FAIL exception (step " + step + "): " + e);
                Finish();
            }
        }

        static void Tick(int n)
        {
            for (int i = 0; i < n && !finished; i++) doSingleTick.Invoke(Find.TickManager, null);
        }

        static int Now { get { return Find.TickManager.TicksGame; } }

        static void Run()
        {
            switch (step)
            {
                case 0: SetupHome(); break;
                case 1: Accept(home, new TransportersArrivalAction_TransportShip(target, shuttle.Shuttle.shipParent), target.Tile, "拠点→敵の集落（シャトルで攻撃）"); break;
                case 2: WaitLaunch(); break;
                case 3: WaitArrival(); break;
                case 4: SetupSecond(); break;
                case 41: SecondAccept(); break;
                case 5: WatchSecond(); break;
            }
        }

        static void SetupHome()
        {
            foreach (Window w in Find.WindowStack.Windows.ToList())
                if (w.GetType().Name == "EditWindow_Log") w.Close(false);
            home = Find.CurrentMap;
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            LaunchSchedulerModEntry.Settings.timeoutHours = 0f;
            Note("■ シャトルで敵の集落を攻撃 → 壊さずにそこから再予約");
            Note("  MOD の数 " + LoadedModManager.RunningModsListForReading.Count);
            // 敵や野生の生き物を取り除く（MOD の敵対生物に運び役が殺されると、テストが別の理由で止まる）
            int removed = 0;
            foreach (Pawn wp in home.mapPawns.AllPawnsSpawned.ToList())
                if (wp.Faction != Faction.OfPlayer && !wp.IsPrisonerOfColony) { wp.Destroy(DestroyMode.Vanish); removed++; }
            Note("  拠点から敵・野生の生き物を取り除いた: " + removed);
            crew = home.mapPawns.FreeColonistsSpawned.Where(p => !p.Downed).Take(3).ToList();
            PawnKindDef dogKind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Husky");
            if (dogKind != null)
            {
                Pawn dog = PawnGenerator.GeneratePawn(new PawnGenerationRequest(dogKind, Faction.OfPlayer));
                GenSpawn.Spawn(dog, crew[0].Position, home);
                crew.Add(dog);   // ペットも一緒に（2026-12-12 固まったときはペットが自分を抱えた）
            }
            Note("  乗る人: " + string.Join(", ", crew.Select(p => p.LabelShort).ToArray()));

            target = Find.WorldObjects.Settlements
                .Where(s => s.Faction != null && s.Faction.HostileTo(Faction.OfPlayer) && s.Attackable && !s.HasMap)
                .OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(s.Tile, home.Tile)).FirstOrDefault();
            if (target == null) { Check(false, "敵の集落が見つからない"); Finish(); return; }
            Note("  攻撃先: " + target.Label + "（" + target.Faction.Name + "）距離 " + Find.WorldGrid.ApproxDistanceInTiles(target.Tile, home.Tile).ToString("F1"));

            ThingDef def = DefDatabase<ThingDef>.GetNamed("PassengerShuttle");
            IntVec3 at = FindSpot(home, crew[0].Position, def.size);
            Thing s1 = ThingMaker.MakeThing(def);
            s1.SetFaction(Faction.OfPlayer);
            GenSpawn.Spawn(s1, at, home, Rot4.North, WipeMode.Vanish);
            CompRefuelable fuel = s1.TryGetComp<CompRefuelable>();
            if (fuel != null) fuel.Refuel(fuel.Props.fuelCapacity);
            shuttle = s1.TryGetComp<CompTransporter>();
            Note("  シャトルを置いた: " + at + " shipParent=" + (shuttle.Shuttle.shipParent != null));
            for (int i = 0; i < 2; i++)
            {
                Thing st = ThingMaker.MakeThing(ThingDefOf.Steel);
                st.stackCount = 50;
                GenPlace.TryPlaceThing(st, crew[0].Position, home, ThingPlaceMode.Near);
            }
            ScheduleDialogContext.NextDialogIsScheduled = false;
            Find.WindowStack.Add(new Dialog_LoadTransporters(home, new List<CompTransporter> { shuttle }));
            step = 1; wait = 20;
        }

        static IntVec3 FindSpot(Map map, IntVec3 near, IntVec2 size)
        {
            foreach (IntVec3 c in GenRadial.RadialCellsAround(near, 40f, true))
            {
                if (!c.InBounds(map)) continue;
                CellRect r = GenAdj.OccupiedRect(c, Rot4.North, size).ExpandedBy(1);
                bool ok = true;
                foreach (IntVec3 q in r)
                    if (!q.InBounds(map) || !q.Standable(map) || q.Roofed(map) || q.GetEdifice(map) != null || q.GetFirstPawn(map) != null) { ok = false; break; }
                if (ok) return c;
            }
            throw new Exception("no spot for shuttle");
        }

        // 積み込み画面：乗る人全員と、近くの鋼鉄を最大まで選んで決定し、予約する
        static void Accept(Map map, TransportersArrivalAction action, PlanetTile dest, string label)
        {
            Dialog_LoadTransporters dlg = Find.WindowStack.Windows.OfType<Dialog_LoadTransporters>().FirstOrDefault();
            if (dlg == null) { Check(false, "積み込み画面が開いていない"); Finish(); return; }
            List<TransferableOneWay> trs = (List<TransferableOneWay>)AccessTools.Field(typeof(Dialog_LoadTransporters), "transferables").GetValue(dlg);
            List<string> chosen = new List<string>();
            foreach (TransferableOneWay tr in trs)
            {
                Pawn p = tr.AnyThing as Pawn;
                if (p != null) { if (crew.Contains(p)) { tr.AdjustTo(1); chosen.Add(p.LabelShort); } else tr.AdjustTo(0); continue; }
                if (tr.ThingDef == ThingDefOf.Steel) { tr.AdjustTo(Math.Min(100, tr.GetMaximumToTransfer())); chosen.Add("鋼鉄x" + tr.CountToTransfer); }
                else tr.AdjustTo(0);
            }
            bool ok = (bool)AccessTools.Method(typeof(Dialog_LoadTransporters), "TryAccept").Invoke(dlg, null);
            dlg.Close(false);
            Check(ok, label + "：積み込み画面で決定できた（" + string.Join(", ", chosen.ToArray()) + "）");
            if (!ok) { Finish(); return; }
            ScheduledLaunch s = new ScheduledLaunch();
            s.destinationTile = dest;
            s.arrivalAction = action;
            s.originTile = map.Tile;
            s.destinationLabel = "test";
            s.scheduledTick = Now;
            LaunchScheduleManager.Current.SetSchedule(shuttle.groupID, s);
            Note("  予約した groupID=" + shuttle.groupID);
            stepTick = Now;
            step++;
        }

        static void WaitLaunch()
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 40 && !finished)
            {
                Tick(1);
                if (!shuttle.parent.Spawned) { Note("  [" + (Now - stepTick) + "] 拠点から発射した"); step = 3; stepTick = Now; return; }
                if (Now - stepTick > 30000) { Check(false, "拠点から半日たっても発射しない: " + Status()); Finish(); return; }
            }
        }

        static void WaitArrival()
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 40 && !finished)
            {
                Tick(1);
                if (target.HasMap)
                {
                    enemyMap = target.Map;
                    Note("  [" + (Now - stepTick) + "] 敵の集落に着いた（地図ができた）");
                    step = 4; stepTick = Now; wait = 10;
                    return;
                }
                if (Now - stepTick > 60000) { Check(false, "1日たっても着かない"); Finish(); return; }
            }
        }

        static void SetupSecond()
        {
            // シャトルが着陸して荷降ろしが終わるまで進める
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 40)
            {
                Tick(1);
                CompTransporter s = FindShuttle(enemyMap);
                if (s != null && !s.innerContainer.Any(x => x is Pawn) && crew.All(p => p.Dead || p.Spawned))
                {
                    shuttle = s;
                    Current.Game.CurrentMap = enemyMap;
                    Note("  シャトルの中に残った物: " + string.Join(", ", s.innerContainer.Select(x => x.LabelShort).ToArray()));
                    Note("  [" + (Now - stepTick) + "] 着陸・人が降りた。乗っていた人: " + string.Join(", ", crew.Select(p => p.LabelShort + (p.Dead ? "(死亡)" : "") + (p.Drafted ? "(徴兵中)" : "") + (p.Downed ? "(倒れ)" : "")).ToArray()));
                    Note("  敵の数: " + enemyMap.mapPawns.AllPawnsSpawned.Count(p => p.HostileTo(Faction.OfPlayer) && !p.Downed));
                    ScheduleDialogContext.NextDialogIsScheduled = false;
                    Find.WindowStack.Add(new Dialog_LoadTransporters(enemyMap, new List<CompTransporter> { shuttle }));
                    crew = crew.Where(p => !p.Dead).ToList();
                    step = 41;
                    wait = 20;
                    return;
                }
                if (Now - stepTick > 20000) { Check(false, "着陸・荷降ろしが終わらない: shuttle=" + (s != null) + " " + (s == null ? "" : s.innerContainer.Count.ToString() + " faction=" + s.parent.Faction)); Note("  " + Status()); foreach (Thing th in enemyMap.listerThings.AllThings) if (th.def.defName.Contains("Shuttle") || th is Skyfaller) Note("    地図の物: " + th.def.defName + " " + th.Position + " faction=" + th.Faction); Finish(); return; }
            }
        }

        static CompTransporter FindShuttle(Map map)
        {
            foreach (Thing t in map.listerThings.AllThings)
            {
                CompShuttle cs = t.TryGetComp<CompShuttle>();
                if (cs != null && t.Spawned) return t.TryGetComp<CompTransporter>();
            }
            return null;
        }

        static string Status()
        {
            List<string> s = new List<string>();
            foreach (Pawn p in crew)
            {
                string w = p.Dead ? "死亡" : p.Spawned ? ("地図 " + p.Position + " 仕事=" + (p.CurJob == null ? "-" : p.CurJob.def.defName)) : ("中: " + (p.ParentHolder == null ? "?" : p.ParentHolder.GetType().Name));
                s.Add(p.LabelShort + "[" + w + (p.Drafted ? " 徴兵" : "") + (p.Downed ? " 倒れ" : "") + "]");
            }
            int left = 0;
            if (shuttle != null && shuttle.leftToLoad != null) foreach (TransferableOneWay tr in shuttle.leftToLoad) left += tr.CountToTransfer;
            return string.Join(" ", s.ToArray()) + " / 積み残し " + left;
        }

        static void WatchSecond()
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 40 && !finished)
            {
                Tick(1);
                int t = Now - stepTick;
                if (selfCarry > 0) { Check(false, "入植者が自分自身を抱えようとした（このままだとゲームが固まる）: " + selfCarry + " 回"); Finish(); return; }
                if (shuttle.parent == null || !shuttle.parent.Spawned) { Note("  [" + t + "] 敵の集落から発射した"); Check(true, "固まらずに発射した"); Finish(); return; }
                if (t % 2500 == 0) Note("  [" + t + "] " + Status());
                if (t > 30000) { Check(false, "半日たっても発射しない: " + Status()); Finish(); return; }
            }
        }

        // 2回目の積み込み画面で決定して、拠点へ戻る予約をする
        static void SecondAccept()
        {
            Accept(enemyMap, new TransportersArrivalAction_LandInSpecificCell(home.Parent, home.Center, Rot4.North, true), home.Tile, "敵の集落→拠点");
            foreach (Pawn p in crew) if (p.drafter != null) p.drafter.Drafted = false;
            Note("  徴兵を解除した");
            step = 5;
        }
    }
}
