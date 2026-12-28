// Dev-only scenario test for LaunchScheduler. Compiled into a TEST build only. Active only when LS_AUTOTEST names a folder.
// C# 5 (Windows csc). No "=>" members, "$" strings, "?." or "out var".
// Runs several scenarios in one -quicktest session. Ticks the game directly (many ticks per frame).
// Judge: what is inside the pods at the moment of launch, compared with what was planned in the load dialog.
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
    public static class LSAutoTest
    {
        static string dir;
        static readonly List<string> lines = new List<string>();
        static int fails, wait = 300, scenIndex = -1, phase;
        static bool finished;

        // current scenario state
        class Scen
        {
            public string name;
            public int pods;
            public bool expedition;
            public Action<Scen> setup;          // spawn pawns/items, fill planned lists
            public Action<Scen, int> hook;      // interference, called every 60 ticks with ticks since schedule
            public Map map;
            public IntVec3 center;
            public List<CompTransporter> group = new List<CompTransporter>();
            public List<Pawn> pawns = new List<Pawn>();
            public List<Thing> items = new List<Thing>();
            public Dictionary<ThingDef, int> plannedItems = new Dictionary<ThingDef, int>();
            public List<Pawn> plannedPawns = new List<Pawn>();
            public int groupID = -1;
            public int startTick;
            public bool launched;
            public List<Thing> launchedThings;
            public int launchTick;
            public HashSet<Pawn> inPodLast = new HashSet<Pawn>();
            public List<string> events = new List<string>();
            public int errorsAtStart;
            public Pawn baby, mother;
            public Dictionary<string, int> flags = new Dictionary<string, int>();
            public List<string> messages = new List<string>();
            public Action<Scen> judge;          // extra checks
            public int policy = -1;             // downed policy for the schedule
            public string shuttleDef;           // シャトルで試す場面（null = ポッド）
            public bool orbitReturn;            // 軌道上の拠点から「拠点へ戻る」ギズモを実際に押して発射・着陸まで試す
            public bool arrived;                // 軌道からの帰還後、地上の拠点に着陸した
            public bool downedAtLaunch;
            public Dictionary<ThingDef, int> invBefore = new Dictionary<ThingDef, int>();
        }

        static List<Scen> scens = new List<Scen>();
        static Scen cur;
        static readonly List<string> errors = new List<string>();
        static System.Reflection.MethodInfo doSingleTick;
        static Map home;
        static string savePath;          // LS_AUTOTEST_SAVE: セーブのコピーを開いて試す（オートセーブ・手動セーブは止める）
        static bool loadRequested;
        static int entryFrames;
        const int Timeout = 60000; // 1 game day

        static LSAutoTest()
        {
            dir = Environment.GetEnvironmentVariable("LS_AUTOTEST");
            if (dir.NullOrEmpty() || !Directory.Exists(dir)) return;
            Harmony h = new Harmony("barbedwire.launchscheduler.autotest");
            Type me = typeof(LSAutoTest);
            h.Patch(AccessTools.Method(typeof(Autosaver), "AutosaverTick"), prefix: new HarmonyMethod(me, "Block"));
            h.Patch(AccessTools.Method(typeof(GameDataSaveLoader), "SaveGame", new[] { typeof(string) }), prefix: new HarmonyMethod(me, "Block"));
            savePath = Environment.GetEnvironmentVariable("LS_AUTOTEST_SAVE");
            if (!savePath.NullOrEmpty())
            {
                h.Patch(AccessTools.Method(typeof(Root_Entry), "Update"), postfix: new HarmonyMethod(me, "EntryUpdate"));
                // 読み込みはファイル名から Saves フォルダの場所を作るので、コピーの名前のときだけコピーの場所を返す
                h.Patch(AccessTools.Method(typeof(GenFilePaths), "FilePathForSavedGame"), prefix: new HarmonyMethod(me, "SavePathPrefix"));
            }
            h.Patch(AccessTools.Method(typeof(IncidentWorker), "TryExecute"), prefix: new HarmonyMethod(me, "BlockIncident"));
            // 牢屋のない場所に置いたテスト用の囚人が脱走して地図から出ていくと、場面 S が「置いていかれた」になる（MOD は正しく予定から外している）
            h.Patch(AccessTools.Method(typeof(JobGiver_PrisonerEscape), "TryGiveJob"), prefix: new HarmonyMethod(me, "NoEscape"));
            h.Patch(AccessTools.Method(typeof(Game), "UpdatePlay"), postfix: new HarmonyMethod(me, "Update"));
            h.Patch(AccessTools.Method(typeof(CompLaunchable), "TryLaunch"), prefix: new HarmonyMethod(me, "LaunchPrefix"));
            h.Patch(AccessTools.Method(typeof(Log), "Error", new[] { typeof(string) }), prefix: new HarmonyMethod(me, "ErrorPrefix"));
            h.Patch(AccessTools.Method(typeof(Messages), "Message", new[] { typeof(Message), typeof(bool) }), prefix: new HarmonyMethod(me, "MsgPrefix"));
            h.Patch(AccessTools.Method(typeof(LaunchValidationUtility), "SanitizeScheduledLeftToLoad"), prefix: new HarmonyMethod(me, "SanPre"), postfix: new HarmonyMethod(me, "SanPost"));
            h.Patch(AccessTools.Method(typeof(ThingOwner<Thing>), "Remove", new[] { typeof(Thing) }), prefix: new HarmonyMethod(me, "RemovePrefix"));
            h.Patch(AccessTools.Method(typeof(Pawn_CarryTracker), "TryStartCarry", new[] { typeof(Thing), typeof(int), typeof(bool) }), prefix: new HarmonyMethod(me, "SelfCarryPrefix"));
            doSingleTick = AccessTools.Method(typeof(TickManager), "DoSingleTick");
            Log.Message("[LSAUTO] armed " + dir);
        }

        // 誰がポッドから人を取り出したか（呼び出し元の種類ごとに最初の1回だけ全文を書く）
        static readonly Dictionary<string, int> removeCallers = new Dictionary<string, int>();
        static float shotAt, timeoutBefore, holdUntil;
        public static void RemovePrefix(ThingOwner<Thing> __instance, Thing item)
        {
            Pawn p = item as Pawn;
            if (p == null || !(__instance.Owner is CompTransporter) || cur == null || !cur.plannedPawns.Contains(p)) return;
            if (Find.TickManager.TicksGame == cur.launchTick) return;
            string st = new StackTrace(1, false).ToString();
            string[] fr = st.Split('\n').Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
            string key = string.Join(" < ", fr.Take(8).ToArray());
            int n; removeCallers.TryGetValue(key, out n); removeCallers[key] = n + 1;
            if (n == 0) Note("    [取り出し元] " + p.LabelShort + "（食=" + p.needs.food.CurLevelPercentage.ToString("F2") + "）: " + string.Join(" < ", fr.Take(14).ToArray()));
        }

        // 自分自身を抱えようとしたら記録して止める（止めないと GetRootMap が無限ループしてゲームが固まる。2026-12-12）
        public static bool SelfCarryPrefix(Pawn_CarryTracker __instance, Thing item, ref int __result)
        {
            Pawn p = __instance.pawn;
            if (item == null || item != p) return true;
            int n = 0;
            if (cur != null) { cur.flags.TryGetValue("selfcarry", out n); cur.flags["selfcarry"] = n + 1; }
            if (n == 0)
                Note("    ★ 自分自身を抱えようとした: " + p.LabelShort + "（囚人=" + p.IsPrisonerOfColony + " 動物=" + p.IsAnimal + " 入植者=" + p.IsFreeColonist
                    + " 仕事=" + (p.CurJob == null ? "-" : p.CurJob.def.defName) + " lord=" + (p.GetLord() == null ? "-" : p.GetLord().LordJob.GetType().Name) + "）");
            __result = 0;
            return false;
        }

        public static bool Block() { return false; }
        public static bool NoEscape(ref Job __result) { __result = null; return false; }

        public static bool SavePathPrefix(string gameName, ref string __result)
        {
            if (gameName != Path.GetFileNameWithoutExtension(savePath)) return true;
            __result = savePath;
            return false;
        }

        // タイトル画面が出たら、セーブのコピーを読み込む（Saves フォルダの外のファイル）
        public static void EntryUpdate()
        {
            if (loadRequested || Current.ProgramState != ProgramState.Entry) return;
            if (++entryFrames < 120) return;
            loadRequested = true;
            Log.Message("[LSAUTO] loading save copy " + savePath);
            GameDataSaveLoader.LoadGame(new FileInfo(savePath));
        }
        public static bool BlockIncident(ref bool __result) { __result = false; return false; }
        public static void ErrorPrefix(string text) { if (errors.Count < 200) errors.Add(text); }
        public static void MsgPrefix(Message msg)
        {
            if (cur == null || phase != 2 || msg == null || msg.text == null) return;
            cur.messages.Add(msg.text);
            Event(cur, "メッセージ: " + msg.text);
        }

        static Dictionary<string, int> LeftByDef(List<CompTransporter> group)
        {
            Dictionary<string, int> d = new Dictionary<string, int>();
            if (group == null) return d;
            foreach (CompTransporter c in group)
                if (c != null && c.leftToLoad != null)
                    foreach (TransferableOneWay tr in c.leftToLoad)
                    {
                        if (tr == null || tr.CountToTransfer <= 0 || tr.AnyThing == null) continue;
                        string k = tr.AnyThing is Pawn ? ((Pawn)tr.AnyThing).LabelShort : tr.AnyThing.def.label;
                        int n; d.TryGetValue(k, out n); d[k] = n + tr.CountToTransfer;
                    }
            return d;
        }

        static string sanBefore = "";
        public static void SanPre(List<CompTransporter> group, Map map, out Dictionary<string, int> __state)
        {
            __state = cur == null ? null : LeftByDef(group);
            if (cur == null) return;
            // 消される直前の予定の中身（2026-12-12 MOD環境の W の調査）
            List<string> d = new List<string>();
            foreach (CompTransporter c in group)
                if (c.leftToLoad != null)
                    foreach (TransferableOneWay tr in c.leftToLoad)
                    {
                        if (tr == null || tr.AnyThing == null || tr.AnyThing is Pawn) continue;
                        Thing a0 = tr.AnyThing;
                        d.Add(a0.def.label + " 残り" + tr.CountToTransfer + " 物" + tr.things.Count + "個 先頭#" + a0.thingIDNumber + (a0.Destroyed ? "消滅" : a0.Spawned ? "地面" : "中") 
                            + " 数えた=" + LaunchValidationUtility.CountAvailable(a0, map)
                            + " 先頭と同じ種類の地面の山=" + map.listerThings.ThingsOfDef(a0.def).Count(t => t.Spawned && LaunchValidationUtility.SameKind(a0, t)) + "/" + map.listerThings.ThingsOfDef(a0.def).Count(t => t.Spawned));
                    }
            sanBefore = string.Join(" | ", d.ToArray());
        }

        public static void SanPost(List<CompTransporter> group, Map map, Dictionary<string, int> __state)
        {
            if (__state == null || cur == null) return;
            Dictionary<string, int> after = LeftByDef(group);
            foreach (KeyValuePair<string, int> kv in __state)
            {
                int n; after.TryGetValue(kv.Key, out n);
                if (n < kv.Value)
                {
                    int onMap = 0;
                    foreach (Thing t in map.listerThings.AllThings)
                        if (t.Spawned && t.def.label == kv.Key && t.Position.InHorDistOf(cur.center, 16f)) onMap += t.stackCount;
                    Event(cur, "MOD が積み残し予定から消した: " + kv.Key + " " + kv.Value + "→" + n + "（このとき 近くの地面 " + onMap + " / " + Holders(map, kv.Key) + "）");
                    Event(cur, "    直前の予定: " + sanBefore);
                    foreach (Pawn hp in map.mapPawns.AllPawnsSpawned)
                        if (hp.inventory != null && hp.inventory.innerContainer.Any(it => it.def.label == kv.Key) && cur.pawns.Contains(hp))
                            Event(cur, "    持っている人 " + hp.LabelShort + ": 予定の人=" + LaunchScheduleManager.Current.IsPlannedForScheduledLaunch(hp)
                                + " plannedPawns=" + (LaunchScheduleManager.Current.GetSchedule(cur.groupID) == null ? "予約なし" : (LaunchScheduleManager.Current.GetSchedule(cur.groupID).plannedPawns == null ? "null" : LaunchScheduleManager.Current.GetSchedule(cur.groupID).plannedPawns.Count.ToString()))
                                + " 仕事=" + (hp.CurJob == null ? "-" : hp.CurJob.def.defName) + " lord=" + (hp.GetLord() == null ? "-" : hp.GetLord().LordJob.GetType().Name)
                                + " 呼び出し元=" + string.Join(" < ", new StackTrace(2, false).ToString().Split((char)10).Select(z => z.Trim()).Where(z => z.Length > 0).Take(4).ToArray()));
                }
            }
        }

        // where things of this label are held by pawns (hands / inventory)
        static string Holders(Map map, string label)
        {
            int hand = 0, inv = 0;
            List<string> who = new List<string>();
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
            {
                if (p.carryTracker != null && p.carryTracker.CarriedThing != null && p.carryTracker.CarriedThing.def.label == label) { hand += p.carryTracker.CarriedThing.stackCount; who.Add(p.LabelShort + "の手"); }
                if (p.inventory != null)
                    foreach (Thing t in p.inventory.innerContainer)
                        if (t.def.label == label) { inv += t.stackCount; who.Add(p.LabelShort + "の持ち物" + t.stackCount); }
            }
            return "手 " + hand + " / 持ち物 " + inv + (who.Count > 0 ? "（" + string.Join(",", who.Distinct().ToArray()) + "）" : "");
        }

        static string Contents(IEnumerable<Thing> things)
        {
            Dictionary<string, int> d = new Dictionary<string, int>();
            foreach (Thing t in things)
            {
                string k = t is Pawn ? "人" : t.def.label;
                int n; d.TryGetValue(k, out n); d[k] = n + t.stackCount;
            }
            return string.Join(", ", d.Select(kv => kv.Key + "x" + kv.Value).ToArray());
        }

        public static void LaunchPrefix(CompLaunchable __instance)
        {
            if (cur == null || cur.launched) return;
            CompTransporter t = __instance.parent.TryGetComp<CompTransporter>();
            if (t == null || t.groupID != cur.groupID) return;
            cur.launched = true;
            cur.launchTick = Find.TickManager.TicksGame;
            cur.launchedThings = new List<Thing>();
            foreach (Pawn pp in cur.plannedPawns) if (pp.Downed && !pp.DevelopmentalStage.Baby()) cur.downedAtLaunch = true;
            foreach (CompTransporter c in t.TransportersInGroup(t.parent.Map))
            {
                cur.launchedThings.AddRange(c.innerContainer);
                Note("    発射時のポッド: " + Contents(c.innerContainer) + "  (" + c.MassUsage.ToString("F0") + "kg)");
                if (c.MassUsage > c.MassCapacity + 0.01f) cur.flags["overAtLaunch"] = 1;
            }
        }

        static void Note(string s)
        {
            Log.Message("[LSAUTO] " + s);
            lines.Add(s);
            File.WriteAllLines(Path.Combine(dir, "result.txt"), lines.ToArray());
        }

        static void Check(bool ok, string what)
        {
            if (!ok) fails++;
            Note((ok ? "  OK   " : "  FAIL ") + what);
        }

        static void Shot(string tag) { File.WriteAllText(Path.Combine(dir, "shot_now.txt"), tag); }

        // ------------------------------------------------------------------ scenarios

        static void Define()
        {
            Scen s;

            s = new Scen { name = "A 赤ちゃん：乗る前にお腹が空く", pods = 2 };
            s.setup = delegate (Scen x) { Family(x); x.baby.needs.food.CurLevelPercentage = 0.05f; };
            s.hook = delegate (Scen x, int t) { };
            scens.Add(s);

            s = new Scen { name = "B 赤ちゃん：乗った後にお腹が空く（荷物が多く積み込みが長い）", pods = 2 };
            s.setup = delegate (Scen x) { Family(x); Items(x, ThingDefOf.WoodLog, 150); Items(x, ThingDefOf.Steel, 60); };
            s.hook = delegate (Scen x, int t)
            {
                // once the baby is inside a pod, make it hungry (once)
                if (!x.flags.ContainsKey("hungry") && InPod(x, x.baby))
                {
                    x.flags["hungry"] = t;
                    x.baby.needs.food.CurLevelPercentage = 0.0f;
                    Event(x, "赤ちゃんがポッドに乗った後、空腹にした");
                }
            };
            scens.Add(s);

            s = new Scen { name = "C 大人：積み込み中に眠気と空腹", pods = 2 };
            s.setup = delegate (Scen x)
            {
                for (int i = 0; i < 3; i++) x.pawns.Add(Adult(x, i));
                Items(x, ThingDefOf.Steel, 60);
                Items(x, ThingDefOf.WoodLog, 60);
                Food(x, 15);
            };
            s.hook = delegate (Scen x, int t)
            {
                if (t >= 120 && !x.flags.ContainsKey("needs"))
                {
                    x.flags["needs"] = t;
                    x.pawns[0].needs.rest.CurLevel = 0f;
                    x.pawns[1].needs.food.CurLevelPercentage = 0f;
                    Event(x, x.pawns[0].LabelShort + " を眠気0、" + x.pawns[1].LabelShort + " を空腹0にした");
                }
            };
            scens.Add(s);

            s = new Scen { name = "D 大人：乗った後に眠気と空腹", pods = 2 };
            s.setup = delegate (Scen x)
            {
                for (int i = 0; i < 3; i++) x.pawns.Add(Adult(x, i));
                Items(x, ThingDefOf.Steel, 150);
                Food(x, 15);
            };
            s.hook = delegate (Scen x, int t)
            {
                for (int i = 0; i < 2; i++)
                {
                    string k = "n" + i;
                    if (!x.flags.ContainsKey(k) && InPod(x, x.pawns[i]))
                    {
                        x.flags[k] = t;
                        if (i == 0) x.pawns[i].needs.rest.CurLevel = 0f; else x.pawns[i].needs.food.CurLevelPercentage = 0f;
                        Event(x, x.pawns[i].LabelShort + " がポッドに乗った後、" + (i == 0 ? "眠気0" : "空腹0") + "にした");
                    }
                }
            };
            scens.Add(s);

            s = new Scen { name = "E 積み込み中に徴兵して、あとで解除", pods = 2 };
            s.setup = delegate (Scen x)
            {
                for (int i = 0; i < 3; i++) x.pawns.Add(Adult(x, i));
                Items(x, ThingDefOf.Steel, 130);
                Items(x, ThingDefOf.WoodLog, 100);
            };
            s.hook = delegate (Scen x, int t)
            {
                Pawn p = x.pawns[0];
                if (t >= 120 && !x.flags.ContainsKey("draft") && p.Spawned)
                {
                    x.flags["draft"] = t;
                    p.drafter.Drafted = true;
                    Event(x, p.LabelShort + " を徴兵した");
                }
                if (x.flags.ContainsKey("draft") && !x.flags.ContainsKey("undraft") && t >= x.flags["draft"] + 2500)
                {
                    x.flags["undraft"] = t;
                    if (p.drafter != null && p.Spawned) p.drafter.Drafted = false;
                    Event(x, p.LabelShort + " の徴兵を解除した");
                }
            };
            scens.Add(s);

            s = new Scen { name = "F 大量：10人と荷物たくさん、ポッド8台", pods = 8 };
            s.setup = delegate (Scen x)
            {
                for (int i = 0; i < 10; i++) x.pawns.Add(Adult(x, i));
                Items(x, ThingDefOf.Steel, 200);
                Items(x, ThingDefOf.WoodLog, 200);
                Items(x, ThingDefOf.ComponentIndustrial, 20);
                Items(x, ThingDefOf.MedicineIndustrial, 20);
                Items(x, ThingDefOf.MealSimple, 30);
                Items(x, ThingDefOf.Silver, 500);
            };
            s.hook = delegate (Scen x, int t) { };
            scens.Add(s);

            s = new Scen { name = "I 赤ちゃん：拠点で、乗った後に長く待たされる（荷物が多い）", pods = 4 };
            s.setup = delegate (Scen x) { Family(x); Items(x, ThingDefOf.WoodLog, 600); Items(x, ThingDefOf.Steel, 100); };
            s.hook = scens[1].hook;
            scens.Add(s);

            s = new Scen { name = "J 1人で予約、乗る前に意識不明（そのまま運び込んで発射）", pods = 1 };
            s.setup = delegate (Scen x) { x.pawns.Add(Adult(x, 0)); Items(x, ThingDefOf.Steel, 40); };
            s.hook = delegate (Scen x, int t)
            {
                if (!x.flags.ContainsKey("down") && !InPod(x, x.pawns[0]))
                {
                    x.flags["down"] = t;
                    x.pawns[0].health.AddHediff(HediffDefOf.Anesthetic);
                    Event(x, x.pawns[0].LabelShort + " を意識不明にした（麻酔）");
                }
                if (x.flags.ContainsKey("down") && !x.flags.ContainsKey("up") && !x.pawns[0].Downed) { x.flags["up"] = t; Event(x, x.pawns[0].LabelShort + " が目を覚ました"); }
            };
            s.judge = delegate (Scen x)
            {
                Check(x.launched && x.downedAtLaunch, "倒れたまま予定から外さず運び込まれて発射した");
            };
            scens.Add(s);

            s = new Scen { name = "K 乗った後に意識不明（追い出さずに発射）。もう1人が遅れて来る", pods = 2 };
            s.setup = delegate (Scen x) { x.pawns.Add(Adult(x, 0)); x.pawns.Add(Adult(x, 1)); Items(x, ThingDefOf.Steel, 60); };
            s.hook = delegate (Scen x, int t)
            {
                // the second pawn is drafted for a while so the launch waits; meanwhile the first one faints inside
                if (!x.flags.ContainsKey("draft")) { x.flags["draft"] = t; x.pawns[1].drafter.Drafted = true; }
                if (!x.flags.ContainsKey("down") && InPod(x, x.pawns[0]))
                {
                    x.flags["down"] = t;
                    x.pawns[0].health.AddHediff(HediffDefOf.Anesthetic);
                    Event(x, x.pawns[0].LabelShort + " をポッドの中で意識不明にした（麻酔）");
                }
                if (x.flags.ContainsKey("down") && !x.flags.ContainsKey("undraft") && t >= x.flags["down"] + 600) { x.flags["undraft"] = t; x.pawns[1].drafter.Drafted = false; Event(x, x.pawns[1].LabelShort + " の徴兵を解除"); }
            };
            s.judge = delegate (Scen x)
            {
                Check(x.launched && x.downedAtLaunch, "ポッドから追い出さず、もう1人が乗ってから揃って発射した");
            };
            scens.Add(s);

            s = new Scen { name = "L 赤ちゃん：ポッドの外に出される（空腹）→ 世話のあと戻る", pods = 2 };
            s.setup = delegate (Scen x) { Family(x); Items(x, ThingDefOf.WoodLog, 200); };
            s.hook = delegate (Scen x, int t)
            {
                if (!x.flags.ContainsKey("out") && InPod(x, x.baby))
                {
                    x.flags["out"] = t;
                    foreach (CompTransporter c in x.group)
                        if (c.innerContainer.Contains(x.baby)) { Thing d; c.innerContainer.TryDrop(x.baby, c.parent.Position, x.map, ThingPlaceMode.Near, 1, out d); }
                    x.baby.needs.food.CurLevelPercentage = 0.05f;
                    Event(x, "赤ちゃんをポッドの外に出して空腹にした");
                }
            };
            s.judge = delegate (Scen x) { Check(x.flags.ContainsKey("out"), "（赤ちゃんを外に出す操作ができた）"); };
            scens.Add(s);

            s = new Scen { name = "M 重すぎ：乗る人が予定外の荷物を持っている", pods = 2 };
            s.setup = delegate (Scen x) { for (int i = 0; i < 2; i++) x.pawns.Add(Adult(x, i)); Items(x, ThingDefOf.Steel, 140); };
            s.hook = delegate (Scen x, int t)
            {
                // once someone is inside a pod, put 100 steel (50 kg) into their inventory: that pod goes over
                // (before boarding, haulers would just carry the extra steel to another pod)
                if (!x.flags.ContainsKey("inv"))
                {
                    Pawn who = x.pawns.FirstOrDefault(p => InPod(x, p));
                    if (who == null) return;
                    x.flags["inv"] = t;
                    Thing st = ThingMaker.MakeThing(ThingDefOf.Steel); st.stackCount = 100;
                    who.inventory.innerContainer.TryAdd(st);
                    Event(x, who.LabelShort + "（ポッドに乗った後）の持ち物にスチール100（50kg）を入れた");
                }
            };
            s.judge = delegate (Scen x)
            {
                Check(x.launched, "重すぎで中止にならず発射した");
                Check(!x.flags.ContainsKey("overAtLaunch"), "積載量を超えたポッドのまま発射していない");
                int direct = x.launchedThings == null ? 0 : x.launchedThings.Where(th => th.def == ThingDefOf.Steel).Sum(th => th.stackCount);
                Check(direct >= 140, "予定のスチール140個はポッドの中に残っている（降ろすのは乗った人の余分な持ち物から）: ポッドの中 " + direct + " 個");
                Note("    （重さの調整: " + (x.messages.Any(m => m.Contains("重さを調整")) ? "発射前に調整して知らせた" : "運び役が先に別のポッドへ積み直したので不要だった") + "）");
            };
            scens.Add(s);

            s = new Scen { name = "N 1人で予約、乗る前に意識不明（運び込んで発射）", pods = 1, policy = 1 };
            s.setup = delegate (Scen x) { x.pawns.Add(Adult(x, 0)); x.pawns.Add(Adult(x, 1)); x.plannedPawns.Remove(x.pawns[1]); };
            s.hook = delegate (Scen x, int t)
            {
                if (!x.flags.ContainsKey("down") && !InPod(x, x.pawns[0]))
                {
                    x.flags["down"] = t;
                    x.pawns[0].health.AddHediff(HediffDefOf.Anesthetic);
                    Event(x, x.pawns[0].LabelShort + " を意識不明にした（麻酔）。もう1人は予定外の運び役");
                }
            };
            s.judge = delegate (Scen x) { Check(x.launched && x.downedAtLaunch, "倒れたまま運び込まれて発射した"); };
            scens.Add(s);

            s = new Scen { name = "O 荷物を手に持って運んでいる最中に徴兵（途中で手放した山）", pods = 2 };
            s.setup = delegate (Scen x) { for (int i = 0; i < 3; i++) x.pawns.Add(Adult(x, i)); Items(x, ThingDefOf.WoodLog, 150); Items(x, ThingDefOf.Steel, 100); };
            s.hook = delegate (Scen x, int t)
            {
                if (!x.flags.ContainsKey("draft"))
                {
                    foreach (Pawn p in x.pawns)
                        if (p.Spawned && p.carryTracker.CarriedThing != null && x.plannedItems.ContainsKey(p.carryTracker.CarriedThing.def))
                        {
                            x.flags["draft"] = t; x.flags["who"] = x.pawns.IndexOf(p);
                            Event(x, p.LabelShort + " が " + p.carryTracker.CarriedThing.LabelShort + " を運んでいる最中に徴兵");
                            p.drafter.Drafted = true;
                            break;
                        }
                }
                else if (!x.flags.ContainsKey("undraft") && t >= x.flags["draft"] + 1200)
                {
                    x.flags["undraft"] = t;
                    Pawn p = x.pawns[x.flags["who"]];
                    p.drafter.Drafted = false;
                    Event(x, p.LabelShort + " の徴兵を解除");
                }
            };
            s.judge = delegate (Scen x) { Check(x.flags.ContainsKey("draft"), "（運んでいる最中に徴兵できた）"); };
            scens.Add(s);

            s = new Scen { name = "1 ポッド30台に赤ちゃん50人（大量・最少ポッド最適化＋空ポッド残し）", pods = 30 };
            s.setup = delegate (Scen x)
            {
                for (int i = 0; i < 10; i++)
                {
                    Pawn a = Adult(x, i);
                    x.plannedPawns.Remove(a);       // 運び役・世話役（乗らない）
                }
                for (int i = 0; i < 50; i++)
                {
                    PawnGenerationRequest req = new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true,
                        developmentalStages: DevelopmentalStage.Baby, fixedBiologicalAge: 0.5f, fixedChronologicalAge: 0.5f, allowDowned: true);
                    Pawn b = PawnGenerator.GeneratePawn(req);
                    GenSpawn.Spawn(b, Spot(x, -9 + (i % 10) * 2, -4 - (i / 10)), x.map);
                    b.needs.food.CurLevelPercentage = Rand.Range(0.45f, 0.95f);
                    x.pawns.Add(b);
                    x.plannedPawns.Add(b);
                }
                ThingDef bf = DefDatabase<ThingDef>.GetNamedSilentFail("BabyFood");
                if (bf != null)
                {
                    Thing food = ThingMaker.MakeThing(bf);
                    food.stackCount = 75;
                    GenPlace.TryPlaceThing(food, Spot(x, -8, -12), x.map, ThingPlaceMode.Near);
                }
                Food(x, 30);
            };
            s.hook = delegate (Scen x, int t)
            {
                if (t > 0 && t % 2500 == 0)
                {
                    int inPod = x.plannedPawns.Count(p => InPod(x, p));
                    Event(x, "1時間ごと: ポッド内 " + inPod + "/" + x.plannedPawns.Count);
                }
            };
            s.judge = delegate (Scen x)
            {
                int stayed = x.group.Count(c => c != null && c.parent != null && c.parent.Spawned);
                int launchedPods = x.group.Count - stayed;
                Note("  ポッド30台中: 発射=" + launchedPods + "台 / 温存=" + stayed + "台");
                Check(stayed >= 20, "余剰ポッドは発射せず温存された（" + stayed + "/30 台）");
            };
            scens.Add(s);

            // ユーザー報告（2026-12-10）：ポッドの重量いっぱいまで赤ちゃんだけを積んで送ろうとすると、いつまでも積み終わらない
            s = new Scen { name = "P 赤ちゃんだけ大量（60人・ポッド10台）、大人は乗らずに運ぶだけ", pods = 10 };
            s.setup = delegate (Scen x)
            {
                for (int i = 0; i < 6; i++)
                {
                    Pawn a = Adult(x, i);
                    x.plannedPawns.Remove(a);       // 運び役・世話役（乗らない）
                }
                for (int i = 0; i < 60; i++)
                {
                    PawnGenerationRequest req = new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true,
                        developmentalStages: DevelopmentalStage.Baby, fixedBiologicalAge: 0.5f, fixedChronologicalAge: 0.5f, allowDowned: true);
                    Pawn b = PawnGenerator.GeneratePawn(req);
                    GenSpawn.Spawn(b, Spot(x, -9 + (i % 10) * 2, -5 - (i / 10)), x.map);
                    b.needs.food.CurLevelPercentage = Rand.Range(0.35f, 0.9f);
                    x.pawns.Add(b);
                    x.plannedPawns.Add(b);
                }
                ThingDef bf = DefDatabase<ThingDef>.GetNamedSilentFail("BabyFood");
                if (bf != null)
                {
                    Thing food = ThingMaker.MakeThing(bf);
                    food.stackCount = 75;
                    GenPlace.TryPlaceThing(food, Spot(x, -8, -12), x.map, ThingPlaceMode.Near);
                }
                Food(x, 30);
            };
            s.hook = delegate (Scen x, int t)
            {
                // 積み込みの進み具合が時計に出ているか、半分くらい乗ったところで撮る
                int aboard = x.plannedPawns.Count(p => InPod(x, p));
                if (!x.flags.ContainsKey("shot") && aboard >= 30)
                {
                    x.flags["shot"] = t;
                    // ポッドごとに：そのポッドに積む予定の個数のうち入った割合 ／ 何も積まないポッドは時計なし（-1）
                    List<string> per = new List<string>();
                    bool allMatch = true, emptyHidden = true, used = false;
                    for (int i = 0; i < x.group.Count; i++)
                    {
                        CompTransporter c = x.group[i];
                        int inside = c.innerContainer.Sum(th => th is Pawn ? 1 : th.stackCount);
                        int left = c.leftToLoad == null ? 0 : c.leftToLoad.Where(tr => tr.CountToTransfer > 0).Sum(tr => tr.CountToTransfer);
                        float f = AutoLaunchCountdownOverlay.LoadedFractionNow(c);
                        if (inside + left == 0) { if (f >= 0f) emptyHidden = false; per.Add("ポッド" + i + ":時計なし(" + f.ToString("F2") + ")"); continue; }
                        used = true;
                        float want = inside / (float)(inside + left);
                        if (Math.Abs(f - want) > 0.02f) allMatch = false;
                        per.Add("ポッド" + i + ":" + inside + "/" + (inside + left) + "=" + (f * 100f).ToString("F0") + "%");
                    }
                    Event(x, "積み込み途中: " + aboard + "/60 人 ／ " + string.Join(" ", per.ToArray()));
                    Check(used && allMatch, "ポッドごとの水位が、そのポッドに積む予定の個数のうち入った割合と同じ");
                    Check(emptyHidden, "何も積まないポッドには時計を出さない");
                    Find.CameraDriver.SetRootPosAndSize(x.group[4].parent.DrawPos, 8f);   // 積むポッドと積まないポッドの境目
                    Shot("loading_progress");
                    holdUntil = UnityEngine.Time.realtimeSinceStartup + 3f;
                }
                if (t > 0 && t % 2500 == 0)
                {
                    int inPod = x.plannedPawns.Count(p => InPod(x, p));
                    int hungry = x.plannedPawns.Count(p => p.needs.food.CurLevelPercentage < 0.3f);
                    int mal = x.plannedPawns.Count(p => { Hediff h = p.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Malnutrition); return h != null && h.Severity >= 0.4f; });
                    Event(x, "1時間ごと: ポッド内 " + inPod + "/" + x.plannedPawns.Count + "  空腹(<30%) " + hungry + "  栄養失調(≧0.4) " + mal
                        + "  取り出し回数 " + string.Join(" / ", removeCallers.Select(kv => kv.Value + "回:" + kv.Key.Split('<')[0].Trim()).ToArray()));
                }
            };
            scens.Add(s);

            // ユーザー指摘（2026-12-10）：30kg の荷物2つなら1台で足りるのに2台に分けていた。燃料の多い発射台から使う
            s = new Scen { name = "R 30kgの荷物2つ・ポッド2台（燃料 60 と 150）→ 燃料の多い1台にまとめる", pods = 2 };
            s.setup = delegate (Scen x)
            {
                x.pawns.Add(Adult(x, 0));
                x.plannedPawns.Clear();                      // 大人は運ぶだけ（乗らない）
                PawnGenerationRequest req = new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true,
                    developmentalStages: DevelopmentalStage.Baby, fixedBiologicalAge: 0.5f, fixedChronologicalAge: 0.5f, allowDowned: true);
                Pawn b = PawnGenerator.GeneratePawn(req);    // 乗客は赤ちゃん1人（着いたらキャラバンになる人が要る）
                GenSpawn.Spawn(b, Spot(x, 2, -6), x.map);
                x.pawns.Add(b); x.plannedPawns.Add(b);
                Items(x, ThingDefOf.Steel, 60);              // 0.5kg x 60 = 30kg
                Items(x, ThingDefOf.WoodLog, 75);            // 0.4kg x 75 = 30kg
                CompRefuelable fuel0 = FuelingPortUtility.FuelingPortGiverAtFuelingPortCell(x.group[0].parent.Position, x.map).TryGetComp<CompRefuelable>();
                fuel0.ConsumeFuel(90f);                      // ポッド0 の発射台は 60、ポッド1 は 150
            };
            s.hook = delegate (Scen x, int t)
            {
                if (t != 0) return;
                float[] planned = new float[x.group.Count];
                for (int i = 0; i < x.group.Count; i++)
                    if (x.group[i].leftToLoad != null)
                        foreach (TransferableOneWay tr in x.group[i].leftToLoad)
                            planned[i] += tr.CountToTransfer * (tr.AnyThing is Pawn ? MassOf((Pawn)tr.AnyThing) : tr.AnyThing.GetStatValue(StatDefOf.Mass));
                Event(x, "予定の重さ: ポッド0（燃料" + x.group[0].Launchable.FuelLevel.ToString("F0") + "）" + planned[0].ToString("F1") + "kg ／ ポッド1（燃料" + x.group[1].Launchable.FuelLevel.ToString("F0") + "）" + planned[1].ToString("F1") + "kg");
                x.flags["p0"] = UnityEngine.Mathf.RoundToInt(planned[0] * 10f);
                x.flags["p1"] = UnityEngine.Mathf.RoundToInt(planned[1] * 10f);
            };
            s.judge = delegate (Scen x)
            {
                Check(x.flags["p0"] == 0 && x.flags["p1"] >= 600, "荷物60kgと赤ちゃんが全部、燃料の多いポッド1 の予定に入る（ポッド0 は空）");
                Check(x.group[0].parent.Spawned && x.group[0].innerContainer.Count == 0, "空のポッド0 は発射台に残る");
                Check(!x.group[1].parent.Spawned, "ポッド1 だけが発射した");
                Check(!x.messages.Any(m => m.Contains("空のポッド") || m.Contains("empty pod")), "初期設定（確認用メッセージ OFF）では「空のポッドを残しました」を出さない");
            };
            scens.Add(s);

            // 積み込みが時間内に終わらない → バニラの「本当に発射しますか?」が出る（戻る＝もう1回待つ／確認＝今ある分で発射）
            s = new Scen { name = "Q 時間切れ：徴兵したままの人がいて終わらない（上限1時間）", pods = 2 };
            s.setup = delegate (Scen x)
            {
                LaunchSchedulerModEntry.Settings.timeoutHours = 1f;
                for (int i = 0; i < 2; i++) x.pawns.Add(Adult(x, i));
                Items(x, ThingDefOf.Steel, 30);
            };
            s.hook = delegate (Scen x, int t)
            {
                if (t == 0)
                {
                    Pawn d = x.pawns[1];
                    d.drafter.Drafted = true;
                    x.plannedPawns.Remove(d);       // 乗らないまま残る人（判定の対象から外す）
                    Event(x, d.LabelShort + " を徴兵したまま");
                    return;
                }
                Dialog_MessageBox box = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().FirstOrDefault();
                bool custom = Find.WindowStack.Windows.Any(w => w.GetType().Name == "Dialog_LaunchTimeout");
                if (custom) x.flags["custom"] = t;
                if (box == null) return;
                int n; x.flags.TryGetValue("boxes", out n);
                if (n == 0 && !x.flags.ContainsKey("box1"))
                {
                    x.flags["box1"] = t;
                    Event(x, "確認ボックス（1回目）: " + box.text.ToString().Replace("\n", " / ") + " ／ ボタン: " + box.buttonAText + " | " + box.buttonBText);
                    Shot("timeout_box");
                    shotAt = UnityEngine.Time.realtimeSinceStartup;
                    holdUntil = shotAt + 2.6f;   // 撮り終わるまでゲームを進めない（進めると自動の徴兵解除で積み込みが終わり、2回目が出なくなる）
                    return;
                }
                if (n == 0 && UnityEngine.Time.realtimeSinceStartup - shotAt < 2.5f) return;   // 画面に写るまで押さない
                x.flags["boxes"] = n + 1;
                if (n == 0)
                {
                    box.buttonBAction();            // 戻る
                    box.Close(false);
                    x.flags["back"] = t;
                    Event(x, "「" + box.buttonBText + "」を押した");
                }
                else
                {
                    x.flags["box2"] = t;
                    Event(x, "確認ボックス（2回目）: " + box.text.ToString().Replace("\n", " / "));
                    box.buttonAAction();            // 確認
                    box.Close(false);
                    Event(x, "「" + box.buttonAText + "」を押した");
                }
            };
            s.judge = delegate (Scen x)
            {
                LaunchSchedulerModEntry.Settings.timeoutHours = 0f;
                int b1, b2, back;
                Check(!x.flags.ContainsKey("custom"), "独自の警告ウィンドウは出ない");
                Check(x.flags.TryGetValue("box1", out b1) && b1 >= 2500 && b1 < 2700, "上限1時間で「本当に発射しますか?」が出る（" + b1 + " tick）");
                x.flags.TryGetValue("back", out back);
                Check(x.flags.TryGetValue("box2", out b2) && b2 - back >= 2500 && b2 - back < 2700, "「戻る」でもう1時間待ってから、また出る（" + (b2 - back) + " tick 後）");
                Check(x.launched, "「確認」で今積めている分だけ発射する");
            };
            scens.Add(s);

            s = new Scen { name = "S 起きている囚人とペットも一緒に予約（囚人が自分を抱えて固まった件）", pods = 2 };
            s.setup = delegate (Scen x)
            {
                for (int i = 0; i < 2; i++) x.pawns.Add(Adult(x, i));
                Faction enemy = Find.FactionManager.RandomEnemyFaction(false, false, true, TechLevel.Undefined);
                Pawn pr = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Villager, enemy, forceGenerateNewPawn: true,
                    developmentalStages: DevelopmentalStage.Adult, allowDowned: false));
                GenSpawn.Spawn(pr, Spot(x, 2, -3), x.map);
                pr.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
                x.pawns.Add(pr); x.plannedPawns.Add(pr);
                PawnKindDef dogKind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Husky");
                if (dogKind != null)
                {
                    Pawn dog = PawnGenerator.GeneratePawn(new PawnGenerationRequest(dogKind, Faction.OfPlayer));
                    GenSpawn.Spawn(dog, Spot(x, 4, -3), x.map);
                    x.pawns.Add(dog); x.plannedPawns.Add(dog);
                }
                Items(x, ThingDefOf.Steel, 40);
                Note("  囚人: " + pr.LabelShort + "（起きている）" + (dogKind != null ? " / ペット: ハスキー" : ""));
            };
            s.hook = delegate (Scen x, int t) { };
            scens.Add(s);

            s = new Scen { name = "X 大量：捕虜3人＋乗組員8人＋荷物大量（ポッド8台）", pods = 8 };
            s.setup = delegate (Scen x)
            {
                for (int i = 0; i < 8; i++) x.pawns.Add(Adult(x, i));
                Faction enemy = Find.FactionManager.RandomEnemyFaction(false, false, true, TechLevel.Undefined);
                for (int k = 0; k < 3; k++)
                {
                    Pawn pr = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Villager, enemy, forceGenerateNewPawn: true,
                        developmentalStages: DevelopmentalStage.Adult, allowDowned: false));
                    GenSpawn.Spawn(pr, Spot(x, 2 + k, -3), x.map);
                    pr.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
                    x.pawns.Add(pr); x.plannedPawns.Add(pr);
                }
                Items(x, ThingDefOf.Steel, 200);
                Items(x, ThingDefOf.WoodLog, 200);
                Items(x, ThingDefOf.ComponentIndustrial, 20);
                Items(x, ThingDefOf.MedicineIndustrial, 20);
                Items(x, ThingDefOf.MealSimple, 30);
                Items(x, ThingDefOf.Silver, 500);
            };
            s.hook = delegate (Scen x, int t) { };
            scens.Add(s);

            s = new Scen { name = "Y 大量：捕虜2人＋乗組員4人＋荷物（旅客シャトル）", pods = 1, shuttleDef = "PassengerShuttle" };
            s.setup = delegate (Scen x)
            {
                for (int i = 0; i < 4; i++) x.pawns.Add(Adult(x, i));
                Faction enemy = Find.FactionManager.RandomEnemyFaction(false, false, true, TechLevel.Undefined);
                for (int k = 0; k < 2; k++)
                {
                    Pawn pr = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Villager, enemy, forceGenerateNewPawn: true,
                        developmentalStages: DevelopmentalStage.Adult, allowDowned: false));
                    GenSpawn.Spawn(pr, Spot(x, 2 + k, -3), x.map);
                    pr.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
                    x.pawns.Add(pr); x.plannedPawns.Add(pr);
                }
                Items(x, ThingDefOf.Steel, 40);
                Items(x, ThingDefOf.WoodLog, 40);
                Items(x, ThingDefOf.ComponentIndustrial, 10);
                Items(x, ThingDefOf.MedicineIndustrial, 10);
                Items(x, ThingDefOf.Silver, 200);
            };
            s.hook = delegate (Scen x, int t) { };
            scens.Add(s);

            s = new Scen { name = "Z ダウン中捕虜＋乗組員2人＋荷物（旅客シャトル）", pods = 1, shuttleDef = "PassengerShuttle" };
            s.setup = delegate (Scen x)
            {
                for (int i = 0; i < 2; i++) x.pawns.Add(Adult(x, i));
                Faction enemy = Find.FactionManager.RandomEnemyFaction(false, false, true, TechLevel.Undefined);
                Pawn pr = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Villager, enemy, forceGenerateNewPawn: true,
                    developmentalStages: DevelopmentalStage.Adult, allowDowned: false));
                GenSpawn.Spawn(pr, Spot(x, 2, -3), x.map);
                pr.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
                HealthUtility.DamageUntilDowned(pr, false);
                x.pawns.Add(pr); x.plannedPawns.Add(pr);
                Items(x, ThingDefOf.Steel, 40);
                Items(x, ThingDefOf.MedicineIndustrial, 5);
            };
            s.hook = delegate (Scen x, int t) { };
            scens.Add(s);

            s = new Scen { name = "T 旅客シャトル（Odyssey）で予約", pods = 1, shuttleDef = "PassengerShuttle" };
            s.setup = delegate (Scen x) { for (int i = 0; i < 2; i++) x.pawns.Add(Adult(x, i)); Items(x, ThingDefOf.Steel, 60); };
            s.hook = delegate (Scen x, int t) { };
            scens.Add(s);

            s = new Scen { name = "U Ultratec シャトル（MOD）で予約", pods = 1, shuttleDef = "UltratecPassengerShuttle" };
            s.setup = delegate (Scen x) { for (int i = 0; i < 3; i++) x.pawns.Add(Adult(x, i)); Items(x, ThingDefOf.Steel, 150); Items(x, ThingDefOf.WoodLog, 100); };
            s.hook = delegate (Scen x, int t) { };
            scens.Add(s);

            s = new Scen { name = "V 実際の入植者2人とペット", pods = 3 };
            s.setup = delegate (Scen x)
            {
                foreach (Pawn p in x.map.mapPawns.FreeColonistsSpawned
                    .Where(p => !p.Downed && !p.Drafted && !p.InMentalState && p.GetLord() == null && !p.DevelopmentalStage.Baby() && p.IsFreeNonSlaveColonist)
                    .OrderBy(p => p.Position.DistanceToSquared(x.center)).Take(2).ToList())
                { x.pawns.Add(p); x.plannedPawns.Add(p); }
                Pawn pet = x.map.mapPawns.SpawnedColonyAnimals.Where(p => !p.Downed && p.GetLord() == null && !p.InMentalState)
                    .OrderBy(p => p.Position.DistanceToSquared(x.center)).FirstOrDefault();
                if (pet != null) { x.pawns.Add(pet); x.plannedPawns.Add(pet); }
                Items(x, ThingDefOf.Steel, 40);
                Note("  乗る人: " + string.Join(", ", x.plannedPawns.Select(p => p.LabelShort + (p.IsAnimal ? "（ペット）" : "")).ToArray()));
            };
            s.hook = delegate (Scen x, int t) { };
            scens.Add(s);

            s = new Scen { name = "W 予定の荷物を持ち物に入れたまま乗る（Bulk Load で運搬中に中断された状態）", pods = 2 };
            s.setup = delegate (Scen x) { for (int i = 0; i < 2; i++) x.pawns.Add(Adult(x, i)); Items(x, ThingDefOf.Steel, 120); };
            s.hook = delegate (Scen x, int t)
            {
                if (t != 0) return;
                Pawn who = x.pawns[0];
                Thing src = x.items.FirstOrDefault(it => it.Spawned && it.stackCount >= 40);
                if (src == null) return;
                Thing part = src.SplitOff(40);
                who.inventory.innerContainer.TryAdd(part);
                x.invBefore.Clear();   // この40個は予定の荷物（持ち物に元からあった物ではない）
                Event(x, who.LabelShort + " の持ち物に予定のスチール40個を入れた");
            };
            s.judge = delegate (Scen x)
            {
                int direct = x.launchedThings == null ? 0 : x.launchedThings.Where(th => th.def == ThingDefOf.Steel).Sum(th => th.stackCount);
                Check(direct >= 120, "予定のスチール120個がポッドの中に入って発射した（ポッドの中 " + direct + " 個）");
                Check(!x.messages.Any(m => m.Contains("降ろし")), "ポッドの横に降ろしていない");
            };
            scens.Add(s);

            s = new Scen { name = "G 遠征先の地図から発射", pods = 2, expedition = true };
            s.setup = delegate (Scen x)
            {
                for (int i = 0; i < 3; i++) x.pawns.Add(Adult(x, i));
                Items(x, ThingDefOf.Steel, 100);
                Items(x, ThingDefOf.MealSimple, 10);
            };
            s.hook = delegate (Scen x, int t) { };
            scens.Add(s);

            s = new Scen { name = "3 軌道上の拠点から「拠点へ戻る」ボタンを押して発射・地上へ着陸", pods = 1, shuttleDef = "PassengerShuttle", orbitReturn = true };
            s.setup = delegate (Scen x)
            {
                x.pawns.Add(Adult(x, 0));
            };
            s.hook = delegate (Scen x, int t) { };
            scens.Add(s);

            s = new Scen { name = "H 遠征先：赤ちゃん連れ、乗った後にお腹が空く", pods = 2, expedition = true };
            s.setup = delegate (Scen x) { Family(x); };
            s.hook = scens[1].hook;
            scens.Add(s);
        }

        // ------------------------------------------------------------------ helpers

        static void Event(Scen x, string s)
        {
            string line = "    [" + (Find.TickManager.TicksGame - x.startTick) + "] " + s;
            x.events.Add(line);
            Note(line);
        }

        static IntVec3 Spot(Scen x, int dx, int dz)
        {
            return new IntVec3(x.center.x + dx, 0, x.center.z + dz);
        }

        static Pawn Adult(Scen x, int i)
        {
            PawnGenerationRequest req = new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true,
                developmentalStages: DevelopmentalStage.Adult, allowDowned: false, mustBeCapableOfViolence: false);
            Pawn p = PawnGenerator.GeneratePawn(req);
            // keep them able to haul and to walk
            GenSpawn.Spawn(p, Spot(x, -6 + (i % 6) * 2, -3 - (i / 6) * 2), x.map);
            x.plannedPawns.Add(p);
            return p;
        }

        static void Family(Scen x)
        {
            Pawn m = Adult(x, 0);
            Pawn f = Adult(x, 1);
            x.pawns.Add(m); x.pawns.Add(f);
            PawnGenerationRequest req = new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true,
                developmentalStages: DevelopmentalStage.Baby, fixedBiologicalAge: 0.3f, fixedChronologicalAge: 0.3f, allowDowned: true);
            Pawn b = PawnGenerator.GeneratePawn(req);
            GenSpawn.Spawn(b, Spot(x, 2, -6), x.map);
            b.relations.AddDirectRelation(PawnRelationDefOf.Parent, m);
            b.relations.AddDirectRelation(PawnRelationDefOf.Parent, f);
            x.baby = b; x.mother = m;
            x.pawns.Add(b);
            x.plannedPawns.Add(b);
            // baby food lying around (not planned)
            ThingDef bf = DefDatabase<ThingDef>.GetNamedSilentFail("BabyFood");
            if (bf != null)
            {
                Thing food = ThingMaker.MakeThing(bf);
                food.stackCount = 20;
                GenPlace.TryPlaceThing(food, Spot(x, -8, -9), x.map, ThingPlaceMode.Near);
            }
            Items(x, ThingDefOf.Steel, 40);
        }

        static void Items(Scen x, ThingDef def, int count)
        {
            int left = count;
            int k = x.items.Count;
            while (left > 0)
            {
                Thing t = ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
                t.stackCount = Math.Min(left, def.stackLimit);
                left -= t.stackCount;
                GenPlace.TryPlaceThing(t, Spot(x, -8 + (k % 8) * 2, -8 - (k / 8)), x.map, ThingPlaceMode.Near);
                x.items.Add(t);
                k++;
            }
            int have;
            x.plannedItems.TryGetValue(def, out have);
            x.plannedItems[def] = have + count;
        }

        // food that is NOT planned: so hungry pawns have something to eat
        static void Food(Scen x, int count)
        {
            Thing t = ThingMaker.MakeThing(ThingDefOf.MealSimple);
            t.stackCount = count;
            GenPlace.TryPlaceThing(t, Spot(x, 9, -9), x.map, ThingPlaceMode.Near);
            t.SetForbidden(false, false);
        }

        static bool InPod(Scen x, Thing t)
        {
            for (int i = 0; i < x.group.Count; i++)
                if (x.group[i].innerContainer.Contains(t)) return true;
            return false;
        }

        static void PrepareArea(Scen x)
        {
            CellRect rect = CellRect.CenteredOn(x.center, 13).ClipInsideMap(x.map);
            foreach (IntVec3 c in rect)
            {
                foreach (Thing t in c.GetThingList(x.map).ToList())
                    if (!(t is Pawn) && t.def.destroyable) t.Destroy(DestroyMode.Vanish);
                x.map.roofGrid.SetRoof(c, null);
                x.map.terrainGrid.SetTerrain(c, TerrainDefOf.Concrete);
                x.map.fogGrid.Unfog(c);
                x.map.areaManager.Home[c] = true;
            }
            if (x.shuttleDef != null)
            {
                Thing sh = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(x.shuttleDef));
                sh.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(sh, Spot(x, -4, 5), x.map, Rot4.North, WipeMode.Vanish);
                CompRefuelable fuel = sh.TryGetComp<CompRefuelable>();
                if (fuel != null) fuel.Refuel(fuel.Props.fuelCapacity);
                x.group.Add(sh.TryGetComp<CompTransporter>());
                return;
            }
            ThingDef launcherDef = DefDatabase<ThingDef>.GetNamed("PodLauncher");
            ThingDef podDef = DefDatabase<ThingDef>.GetNamed("TransportPod");
            int perRow = x.pods > 14 ? 10 : 7;
            int stepX = x.pods > 14 ? 2 : 3;
            int startZ = x.pods > 14 ? 2 : 4;
            for (int i = 0; i < x.pods; i++)
            {
                IntVec3 at = Spot(x, -10 + (i % perRow) * stepX, startZ + (i / perRow) * 4);
                Thing l = ThingMaker.MakeThing(launcherDef);
                l.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(l, at, x.map, Rot4.North);
                l.TryGetComp<CompRefuelable>().Refuel(150f);
                IntVec3 portCell = FuelingPortUtility.GetFuelingPortCell(l.Position, l.Rotation);
                Thing pod = ThingMaker.MakeThing(podDef);
                pod.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(pod, portCell, x.map, Rot4.North);
                x.group.Add(pod.TryGetComp<CompTransporter>());
            }
        }

        static readonly List<IntVec3> usedCenters = new List<IntVec3>();

        // a 31x31 area with no buildings, no roof, no water/impassable terrain, far from earlier test areas
        static IntVec3 FindOpenArea(Map map)
        {
            IntVec3 best = map.Center; int bestScore = int.MaxValue;
            for (int x = 20; x < map.Size.x - 20; x += 6)
                for (int z = 20; z < map.Size.z - 20; z += 6)
                {
                    IntVec3 c = new IntVec3(x, 0, z);
                    bool near = false;
                    foreach (IntVec3 u in usedCenters) if (u.InHorDistOf(c, 30f)) { near = true; break; }
                    if (near) continue;
                    int score = 0;
                    foreach (IntVec3 q in CellRect.CenteredOn(c, 15))
                    {
                        if (!q.InBounds(map)) { score += 50; continue; }
                        if (q.GetEdifice(map) != null) score += 10;
                        if (q.Roofed(map)) score += 10;
                        if (!q.Walkable(map) || q.GetTerrain(map).IsWater) score += 3;
                    }
                    score += (int)(c.DistanceTo(map.Center) / 10f);
                    if (score < bestScore) { bestScore = score; best = c; }
                }
            usedCenters.Add(best);
            Note("  テスト場所 " + best + "（邪魔な物の点数 " + bestScore + "）");
            return best;
        }

        // hostile or wild pawns would attack the test pawns: remove them
        static void Pacify(Map map)
        {
            int n = 0;
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned.ToList())
                if (p.Faction != Faction.OfPlayer && !p.IsPrisonerOfColony) { p.Destroy(DestroyMode.Vanish); n++; }
            if (n > 0) Note("  地図から敵・野生の生き物を取り除いた: " + n);
        }

        // a free tile within a few rings (arrived test caravans occupy the nearest tiles)
        static PlanetTile FreeTileNear(PlanetTile from)
        {
            List<PlanetTile> ring = new List<PlanetTile> { from };
            HashSet<PlanetTile> seen = new HashSet<PlanetTile> { from };
            List<PlanetTile> tmp = new List<PlanetTile>();
            for (int r = 0; r < 4; r++)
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

        // 2 軌道上の拠点から「拠点へ戻る」：燃料が足りているのに「燃料または射程が足りず」と出た不具合（2026-12-27）。
        // 軌道（Orbit 層）と地上の拠点は層が違うため、canTraverseLayers なしの距離は int.MaxValue になり、全拠点が射程外扱いだった。
        static void OrbitReturnRangeCheck()
        {
            Note("");
            Note("■ 2 軌道上の拠点から地上の拠点へ戻る（射程判定）");
            PlanetLayer orbit = Find.WorldGrid.Orbit;
            ThingDef shuttleDef = DefDatabase<ThingDef>.GetNamedSilentFail("PassengerShuttle");
            if (!ModsConfig.OdysseyActive || orbit == null || shuttleDef == null)
            {
                Note("  Odyssey の軌道層／旅客シャトルが無い環境なので対象外");
                return;
            }
            PlanetTile orbitTile = orbit.GetClosestTile_NewTemp(home.Tile);
            Thing sh = ThingMaker.MakeThing(shuttleDef);
            sh.SetFaction(Faction.OfPlayer);
            CompRefuelable fuel = sh.TryGetComp<CompRefuelable>();
            CompLaunchable launchable = sh.TryGetComp<CompLaunchable>();
            if (fuel == null || launchable == null) { Check(false, "旅客シャトルに燃料／発射の部品がある"); return; }

            List<LaunchScheduleManager.ReturnBaseEntry> bases = ReturnToBaseController.FindAllPlayerBases(null);
            Check(bases.Any(b => b.tile == home.Tile), "候補に地上の拠点が入っている（拠点 " + bases.Count + " 件）");

            int oldDist = Find.WorldGrid.TraversalDistanceBetween(orbitTile, home.Tile, passImpassable: true);
            int dist = Find.WorldGrid.TraversalDistanceBetween(orbitTile, home.Tile, passImpassable: true, maxDist: int.MaxValue, canTraverseLayers: true);
            Note("  軌道タイル=" + orbitTile + " 拠点タイル=" + home.Tile + " 層をまたぐ距離=" + dist + "（層をまたがない旧計算=" + oldDist + "）");
            Check(oldDist == int.MaxValue, "旧計算（canTraverseLayers なし）は層違いで int.MaxValue になる＝不具合の原因を再現");

            // 満タン：バニラの判定（CompLaunchable.ChoseWorldTarget と同じ式）で届くなら、候補に残ること
            fuel.Refuel(fuel.Props.fuelCapacity);
            int maxFull = launchable.MaxLaunchDistanceAtFuelLevel(launchable.FuelLevel, home.Tile.Layer);
            bool vanillaOk = maxFull < 0 || dist <= maxFull;
            List<LaunchScheduleManager.ReturnBaseEntry> inFull = ReturnToBaseController.FilterBasesInRange(bases, orbitTile, launchable);
            Note("  満タン: 燃料=" + launchable.FuelLevel.ToString("F0") + " 最大距離=" + maxFull + " バニラ判定=" + (vanillaOk ? "届く" : "届かない"));
            Check(vanillaOk, "満タンの旅客シャトルは軌道から拠点へ届く（バニラ判定）");
            Check(inFull.Any(b => b.tile == home.Tile) == vanillaOk, "満タン: MOD の射程判定がバニラと一致（拠点が候補に残る）");

            // 燃料ゼロ：届かないので候補から外れること（判定が常に通るようになっていないか）
            fuel.ConsumeFuel(fuel.Fuel);
            int maxEmpty = launchable.MaxLaunchDistanceAtFuelLevel(launchable.FuelLevel, home.Tile.Layer);
            bool vanillaEmpty = maxEmpty < 0 || dist <= maxEmpty;
            List<LaunchScheduleManager.ReturnBaseEntry> inEmpty = ReturnToBaseController.FilterBasesInRange(bases, orbitTile, launchable);
            Note("  燃料ゼロ: 最大距離=" + maxEmpty + " バニラ判定=" + (vanillaEmpty ? "届く" : "届かない"));
            Check(inEmpty.Any(b => b.tile == home.Tile) == vanillaEmpty, "燃料ゼロ: MOD の射程判定がバニラと一致");

            // 同じ層（地上→地上）も今まで通り：拠点のすぐ隣のタイルから
            fuel.Refuel(fuel.Props.fuelCapacity);
            PlanetTile near = FreeTileNear(home.Tile);
            List<LaunchScheduleManager.ReturnBaseEntry> inNear = ReturnToBaseController.FilterBasesInRange(bases, near, launchable);
            Check(inNear.Any(b => b.tile == home.Tile), "地上の隣のタイルからも従来どおり拠点が候補に残る");
            sh.Destroy(DestroyMode.Vanish);
        }

        static Map MakeOrbitMap()
        {
            PlanetLayer orbit = Find.WorldGrid.Orbit;
            if (!ModsConfig.OdysseyActive || orbit == null)
            {
                throw new Exception("Odyssey orbit layer not available");
            }
            PlanetTile tile = orbit.GetClosestTile_NewTemp(home.Tile);
            if (Find.WorldObjects.AnyWorldObjectAt(tile))
            {
                tile = FreeTileNear(tile);
            }
            WorldObjectDef def = DefDatabase<WorldObjectDef>.GetNamedSilentFail("SpaceSettlement")
                ?? DefDatabase<WorldObjectDef>.GetNamedSilentFail("SpaceSite")
                ?? DefDatabase<WorldObjectDef>.GetNamedSilentFail("Camp");
            MapParent mp = (MapParent)WorldObjectMaker.MakeWorldObject(def);
            mp.Tile = tile;
            mp.SetFaction(Faction.OfPlayer);
            Settlement st = mp as Settlement;
            if (st != null) st.Name = "OrbitTest";
            Find.WorldObjects.Add(mp);
            Map m = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(120, 1, 120), def);
            Note("  軌道上の拠点マップを作った: " + def.defName + " tile=" + tile + " layer=" + tile.Layer.Def.defName + " 拠点か=" + m.IsPlayerHome);
            return m;
        }

        static Map MakeExpeditionMap()
        {
            List<PlanetTile> nb = new List<PlanetTile>();
            PlanetTile tile = FreeTileNear(home.Tile);
            WorldObjectDef def = DefDatabase<WorldObjectDef>.GetNamedSilentFail("Camp") ?? WorldObjectDefOf.Ambush;
            MapParent mp = (MapParent)WorldObjectMaker.MakeWorldObject(def);
            mp.Tile = tile;
            mp.SetFaction(Faction.OfPlayer);
            Find.WorldObjects.Add(mp);
            Map m = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(120, 1, 120), def);
            Note("  遠征先の地図を作った: " + def.defName + " tile=" + tile + " 拠点か=" + m.IsPlayerHome);
            return m;
        }

        // ------------------------------------------------------------------ driver

        // LS_AUTOTEST_PROFILE=1: 場面は流さず、拠点を等速・2倍速・3倍速で20秒ずつ普通に動かして重さを測る
        static readonly bool profile = Environment.GetEnvironmentVariable("LS_AUTOTEST_PROFILE") == "1";
        static int profPhase = -1, profFrames, profTick0;
        static float profMaxDt;
        static Stopwatch profSw;
        static readonly TimeSpeed[] profSpeeds = { TimeSpeed.Normal, TimeSpeed.Fast, TimeSpeed.Superfast, TimeSpeed.Normal, TimeSpeed.Superfast };
        static readonly bool[] profWorld = { false, false, false, true, false };    // 4番目はワールド地図を開いたまま
        static readonly int[] profSec = { 20, 20, 60, 20, 30 };
        static string PhaseName(int i) { return profSpeeds[i] + (profWorld[i] ? "_World" : "") + (i == 4 ? "_Timed" : ""); }

        // 最後の段階だけ、主な処理の時間を実際に計る（スタックの採取は呼び出しの境目に偏るため）
        static Harmony timingHarmony;
        static readonly Dictionary<string, long> timed = new Dictionary<string, long>();
        static int thingDepth;
        static long totalTickTicks;
        static void AddT(string key, long t) { long v; timed.TryGetValue(key, out v); timed[key] = v + t; }
        static string ModOf(Type t) { return t.Assembly.GetName().Name; }

        public static void ThingPre(out long __state) { __state = thingDepth++ == 0 ? Stopwatch.GetTimestamp() : 0; }
        public static void ThingPost(Thing __instance, long __state)
        {
            thingDepth--;
            if (__state == 0) return;
            long t = Stopwatch.GetTimestamp() - __state;
            AddT("物 " + __instance.def.defName + "（" + ModOf(__instance.GetType()) + "）", t);
            AddT("MOD別の物 " + (__instance.def.modContentPack == null ? "?" : __instance.def.modContentPack.Name), t);
        }
        public static void WoPre(out long __state) { __state = Stopwatch.GetTimestamp(); }
        public static void WoPost(WorldObject __instance, long __state) { AddT("ワールド " + __instance.GetType().Name + "（" + ModOf(__instance.GetType()) + "）", Stopwatch.GetTimestamp() - __state); }
        public static void TotalPre(out long __state) { __state = Stopwatch.GetTimestamp(); }
        public static void TickPost(long __state) { totalTickTicks += Stopwatch.GetTimestamp() - __state; }
        public static void MapPrePost(long __state) { AddT("地図 MapPreTick", Stopwatch.GetTimestamp() - __state); }
        public static void MapPostPost(long __state) { AddT("地図 MapPostTick", Stopwatch.GetTimestamp() - __state); }
        public static void WorldTickPost(long __state) { AddT("ワールド全体 WorldTick", Stopwatch.GetTimestamp() - __state); }
        // 名前で指定した処理の「中で使った時間」（入れ子の内側も含む）
        static readonly string[][] timedMethods = {
            new[] { "Verse.Pawn", "Tick" }, new[] { "Verse.Pawn", "TickInterval" },
            new[] { "Verse.AI.Pawn_JobTracker", "JobTrackerTick" }, new[] { "Verse.AI.Pawn_JobTracker", "JobTrackerTickInterval" },
            new[] { "Verse.AI.Pawn_JobTracker", "TryFindAndStartJob" }, new[] { "Verse.AI.Pawn_JobTracker", "DetermineNextJob" },
            new[] { "Verse.AI.JobDriver", "DriverTick" }, new[] { "Verse.AI.JobDriver", "DriverTickInterval" },
            new[] { "Verse.AI.Pawn_PathFollower", "PatherTick" }, new[] { "Verse.AI.PathFinder", "FindPathNow" },
            new[] { "RimWorld.Pawn_NeedsTracker", "NeedsTrackerTickInterval" }, new[] { "RimWorld.Need_Mood", "NeedInterval" },
            new[] { "RimWorld.SituationalThoughtHandler", "UpdateAllMoodThoughts" }, new[] { "RimWorld.SituationalThoughtHandler", "CheckRecalculateSocialThoughts" },
            new[] { "RimWorld.ThoughtWorker_Incestuous", "CurrentSocialStateInternal" }, new[] { "RimWorld.Pawn_RelationsTracker", "OpinionOf" },
            new[] { "RimWorld.ThoughtHandler", "TotalMoodOffset" },
            new[] { "Verse.Pawn_HealthTracker", "HealthTick" }, new[] { "Verse.Pawn_HealthTracker", "HealthTickInterval" },
            new[] { "RimWorld.Pawn_MindState", "MindStateTick" }, new[] { "RimWorld.Pawn_MindState", "MindStateTickInterval" },
            new[] { "RimWorld.Pawn_InteractionsTracker", "InteractionsTrackerTick" }, new[] { "RimWorld.Pawn_InteractionsTracker", "InteractionsTrackerTickInterval" },
            new[] { "Verse.Pawn_StanceTracker", "StanceTrackerTick" }, new[] { "RimWorld.Pawn_SkillTracker", "SkillsTick" },
            new[] { "RimWorld.Pawn_RecordsTracker", "RecordsTickInterval" }, new[] { "RimWorld.Pawn_GeneTracker", "GeneTrackerTick" },
            new[] { "Verse.Pawn_DrawTracker", "DrawTrackerTick" }, new[] { "RimWorld.Pawn_ApparelTracker", "ApparelTrackerTick" },
            new[] { "Verse.Pawn_EquipmentTracker", "EquipmentTrackerTick" }, new[] { "RimWorld.Pawn_RoyaltyTracker", "RoyaltyTrackerTick" },
            new[] { "RimWorld.Pawn_PsychicEntropyTracker", "PsychicEntropyTrackerTick" },
            new[] { "RimWorld.Planet.WorldPawns", "WorldPawnsTick" }, new[] { "RimWorld.FactionManager", "FactionManagerTick" },
            new[] { "RimWorld.Planet.WorldObjectsHolder", "WorldObjectsHolderTick" },
            new[] { "Verse.AI.Group.LordManager", "LordManagerTick" }, new[] { "RimWorld.Storyteller", "StorytellerTick" },
            new[] { "RimWorld.QuestManager", "QuestManagerTick" }, new[] { "RimWorld.PowerNetManager", "PowerNetsTick" },
            new[] { "Verse.GameConditionManager", "GameConditionManagerTick" }, new[] { "RimWorld.WeatherManager", "WeatherManagerTick" },
            new[] { "Verse.TickList", "Tick" },
        };
        public static void MPre(out long __state) { __state = Stopwatch.GetTimestamp(); }
        public static void MPost(System.Reflection.MethodBase __originalMethod, long __state) { AddT("処理 " + __originalMethod.DeclaringType.Name + "." + __originalMethod.Name, Stopwatch.GetTimestamp() - __state); }
        public static void WcPost(WorldComponent __instance, long __state) { AddT("ワールド部品 " + __instance.GetType().Name + "（" + ModOf(__instance.GetType()) + "）", Stopwatch.GetTimestamp() - __state); }
        public static void MapCompPost(MapComponent __instance, long __state) { AddT("地図部品 " + __instance.GetType().Name + "（" + ModOf(__instance.GetType()) + "）", Stopwatch.GetTimestamp() - __state); }

        // 仕事探しの内訳: 仕事を出す担当（JobGiver）ごと、作業の種類（WorkGiver）ごと
        public static void JgPost(ThinkNode_JobGiver __instance, long __state) { AddT("担当 " + __instance.GetType().Name + "（" + ModOf(__instance.GetType()) + "）", Stopwatch.GetTimestamp() - __state); }
        public static void WgPost(WorkGiver __instance, System.Reflection.MethodBase __originalMethod, long __state)
        {
            long t = Stopwatch.GetTimestamp() - __state;
            string mod = __instance.def.modContentPack == null ? "?" : __instance.def.modContentPack.Name;
            AddT("作業 " + __instance.def.defName + "（" + mod + "）", t);
            AddT("作業の処理別 " + __originalMethod.Name, t);
        }
        static readonly string[] wgMethods = { "PotentialWorkThingsGlobal", "HasJobOnThing", "JobOnThing", "ShouldSkip", "PotentialWorkCellsGlobal", "HasJobOnCell", "JobOnCell", "NonScanJob" };

        static void PatchJobSearch(Type me)
        {
            int nj = 0, nw = 0;
            HashSet<System.Reflection.MethodInfo> done = new HashSet<System.Reflection.MethodInfo>();
            System.Reflection.BindingFlags bf = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
            foreach (Type t in GenTypes.AllTypes)
            {
                if (t.IsGenericTypeDefinition) continue;
                if (typeof(ThinkNode_JobGiver).IsAssignableFrom(t))
                {
                    System.Reflection.MethodInfo m = t.GetMethod("TryGiveJob", bf, null, new[] { typeof(Pawn) }, null);
                    if (m != null && !m.IsAbstract && done.Add(m)) { timingHarmony.Patch(m, prefix: new HarmonyMethod(me, "TotalPre"), postfix: new HarmonyMethod(me, "JgPost")); nj++; }
                }
                if (typeof(WorkGiver).IsAssignableFrom(t))
                    foreach (string name in wgMethods)
                        foreach (System.Reflection.MethodInfo m in t.GetMethods(bf))
                            if (m.Name == name && !m.IsAbstract && !m.ContainsGenericParameters && done.Add(m)) { timingHarmony.Patch(m, prefix: new HarmonyMethod(me, "TotalPre"), postfix: new HarmonyMethod(me, "WgPost")); nw++; }
            }
            Note("    仕事探しを計る仕掛け: 担当 " + nj + " 種類 / 作業の処理 " + nw + " 個");
        }

        public static void GcPost(GameComponent __instance, long __state) { AddT("ゲーム部品 " + __instance.GetType().Name + "（" + ModOf(__instance.GetType()) + "）", Stopwatch.GetTimestamp() - __state); }

        static Pawn ageProbe; static long ageProbeStart; static int ageProbeTick;
        static Pawn SchoolPawn()
        {
            Type tOut = AccessTools.TypeByName("Outposts.Outpost");
            foreach (WorldObject wo in Find.WorldObjects.AllWorldObjects)
                if (wo.GetType().Name == "Outpost_Educational_Center")
                    foreach (Pawn op in (List<Pawn>)AccessTools.Field(tOut, "occupants").GetValue(wo))
                        if (op != null && !op.Dead && op.ageTracker != null && op.ageTracker.AgeBiologicalYearsFloat >= 3f && op.ageTracker.AgeBiologicalYearsFloat <= 11f) return op;
            return null;
        }

        static void StartTiming()
        {
            ageProbe = SchoolPawn();
            if (ageProbe != null) { ageProbeStart = ageProbe.ageTracker.AgeBiologicalTicks; ageProbeTick = Find.TickManager.TicksGame; }
            timingHarmony = new Harmony("barbedwire.launchscheduler.autotest.timing");
            Type me = typeof(LSAutoTest);
            timingHarmony.Patch(AccessTools.Method(typeof(Thing), "DoTick"), prefix: new HarmonyMethod(me, "ThingPre"), postfix: new HarmonyMethod(me, "ThingPost"));
            timingHarmony.Patch(AccessTools.Method(typeof(WorldObject), "DoTick"), prefix: new HarmonyMethod(me, "WoPre"), postfix: new HarmonyMethod(me, "WoPost"));
            timingHarmony.Patch(AccessTools.Method(typeof(TickManager), "DoSingleTick"), prefix: new HarmonyMethod(me, "TotalPre"), postfix: new HarmonyMethod(me, "TickPost"));
            timingHarmony.Patch(AccessTools.Method(typeof(Map), "MapPreTick"), prefix: new HarmonyMethod(me, "TotalPre"), postfix: new HarmonyMethod(me, "MapPrePost"));
            timingHarmony.Patch(AccessTools.Method(typeof(Map), "MapPostTick"), prefix: new HarmonyMethod(me, "TotalPre"), postfix: new HarmonyMethod(me, "MapPostPost"));
            timingHarmony.Patch(AccessTools.Method(typeof(World), "WorldTick"), prefix: new HarmonyMethod(me, "TotalPre"), postfix: new HarmonyMethod(me, "WorldTickPost"));
            PatchJobSearch(me);
            foreach (string[] tm in timedMethods)
            {
                Type tt = AccessTools.TypeByName(tm[0]);
                System.Reflection.MethodInfo mm = tt == null ? null : AccessTools.DeclaredMethod(tt, tm[1]);
                if (mm == null || mm.IsAbstract) { Note("    （計れない: " + tm[0] + "." + tm[1] + "）"); continue; }
                timingHarmony.Patch(mm, prefix: new HarmonyMethod(me, "MPre"), postfix: new HarmonyMethod(me, "MPost"));
            }
            HashSet<System.Reflection.MethodInfo> donePatch = new HashSet<System.Reflection.MethodInfo>();
            foreach (WorldComponent wc in Find.World.components)
            {
                System.Reflection.MethodInfo m = wc.GetType().GetMethod("WorldComponentTick", Type.EmptyTypes);
                if (m != null && m.DeclaringType != typeof(WorldComponent) && donePatch.Add(m))
                    timingHarmony.Patch(m, prefix: new HarmonyMethod(me, "TotalPre"), postfix: new HarmonyMethod(me, "WcPost"));
            }
            foreach (MapComponent mc in Find.CurrentMap.components)
            {
                System.Reflection.MethodInfo m = mc.GetType().GetMethod("MapComponentTick", Type.EmptyTypes);
                if (m != null && m.DeclaringType != typeof(MapComponent) && donePatch.Add(m))
                    timingHarmony.Patch(m, prefix: new HarmonyMethod(me, "TotalPre"), postfix: new HarmonyMethod(me, "MapCompPost"));
            }
            // 人数の目安
            int alive = Find.WorldPawns.AllPawnsAlive.Count(), dead = Find.WorldPawns.AllPawnsDead.Count();
            List<Pawn> cols = Find.CurrentMap.mapPawns.FreeColonistsSpawned.ToList();
            int maxFam = 0; string famWho = "";
            foreach (Pawn cp in cols) { int fc = cp.relations == null ? 0 : cp.relations.FamilyByBlood.Count(); if (fc > maxFam) { maxFam = fc; famWho = cp.LabelShort; } }
            Note("    ワールドにいる人: 生きている " + alive + " / 死んでいる " + dead + "、入植者の血縁の家族が一番多い人: " + famWho + " " + maxFam + " 人");
            foreach (GameComponent gc in Current.Game.components)
            {
                System.Reflection.MethodInfo m = gc.GetType().GetMethod("GameComponentTick", Type.EmptyTypes);
                if (m != null && m.DeclaringType != typeof(GameComponent))
                    timingHarmony.Patch(m, prefix: new HarmonyMethod(me, "TotalPre"), postfix: new HarmonyMethod(me, "GcPost"));
            }
        }

        static void ReportTiming(int ticks)
        {
            timingHarmony.UnpatchAll("barbedwire.launchscheduler.autotest.timing");
            double perTick = 1000.0 / Stopwatch.Frequency / Math.Max(1, ticks);
            if (ageProbe != null)
                Note("    学校の生徒 " + ageProbe.LabelShort + "（" + ageProbe.ageTracker.AgeBiologicalYearsFloat.ToString("F2") + "歳）の年齢の進み: " + (ageProbe.ageTracker.AgeBiologicalTicks - ageProbeStart) + " tick / 年のとり方の倍率から計算した値 " + (ageProbe.ageTracker.BiologicalTicksPerTick * (Find.TickManager.TicksGame - ageProbeTick)).ToString("F0") + " tick（ゲームは " + (Find.TickManager.TicksGame - ageProbeTick) + " tick 進んだ）");
            Note("    1 tick の合計: " + (totalTickTicks * perTick).ToString("F2") + " ms（計測の仕掛けの分も含む）");
            // PersonalTweaks の前哨基地の軽量化が入っていれば、毎tickの処理が必要と判定された人数を出す
            Type lt = AccessTools.TypeByName("PersonalTweaks.Features.OutpostTickLighten");
            if (lt != null)
            {
                System.Collections.IDictionary cache = AccessTools.Field(lt, "cache").GetValue(null) as System.Collections.IDictionary;
                int need = 0, all = 0;
                foreach (object v in cache.Values) { all++; if ((bool)AccessTools.Field(v.GetType(), "needs").GetValue(v)) need++; }
                Note("    前哨基地の中の人 " + all + " 人のうち、毎tickの処理が必要と判定された人 " + need + " 人");
                // どの状態異常（とその部品）が毎tickの処理を書き足しているか
                Dictionary<string, int> who = new Dictionary<string, int>();
                Type tOut = AccessTools.TypeByName("Outposts.Outpost");
                foreach (WorldObject wo in Find.WorldObjects.AllWorldObjects)
                {
                    if (tOut == null || !tOut.IsInstanceOfType(wo)) continue;
                    foreach (Pawn op in (List<Pawn>)AccessTools.Field(tOut, "occupants").GetValue(wo))
                    {
                        if (op == null || op.health == null) continue;
                        HashSet<string> seen = new HashSet<string>();
                        foreach (Hediff h in op.health.hediffSet.hediffs)
                        {
                            Type ht = h.GetType();
                            System.Reflection.MethodInfo mt = ht.GetMethod("Tick", Type.EmptyTypes), mp = ht.GetMethod("PostTick", Type.EmptyTypes);
                            if (mt != null && mt.DeclaringType != typeof(Hediff) && mt.DeclaringType != typeof(HediffWithComps)) seen.Add("Tick: " + mt.DeclaringType.FullName + "（" + ModOf(mt.DeclaringType) + "） def=" + h.def.defName);
                            if (mp != null && mp.DeclaringType != typeof(Hediff) && mp.DeclaringType != typeof(HediffWithComps)) seen.Add("PostTick: " + mp.DeclaringType.FullName + "（" + ModOf(mp.DeclaringType) + "） def=" + h.def.defName);
                            HediffWithComps hc = h as HediffWithComps;
                            if (hc != null && hc.comps != null)
                                foreach (HediffComp c in hc.comps)
                                {
                                    System.Reflection.MethodInfo mc = c.GetType().GetMethod("CompPostTick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                    if (mc != null && mc.DeclaringType != typeof(HediffComp)) seen.Add("CompPostTick: " + mc.DeclaringType.FullName + "（" + ModOf(mc.DeclaringType) + "） def=" + h.def.defName);
                                }
                        }
                        foreach (string k in seen) { int c0; who.TryGetValue(k, out c0); who[k] = c0 + 1; }
                    }
                }
                foreach (KeyValuePair<string, int> kv in who.OrderByDescending(k => k.Value).Take(25)) Note("      " + kv.Value + " 人: " + kv.Key);
            }
            Type mh = AccessTools.TypeByName("PersonalTweaks.Features.MergeHaulNoRepeat");
            if (mh != null)
            {
                int sk = (int)AccessTools.Field(mh, "skipped").GetValue(null), cf = (int)AccessTools.Field(mh, "checkedFully").GetValue(null);
                int wj = (int)AccessTools.Field(mh, "wholeJobSkipped").GetValue(null);
                Note("    山をまとめる運搬（読み込みからの合計）: 作業ごと飛ばした " + wj + " 回 / 全件確認 " + cf + " 回 / 確認を飛ばした " + sk + " 回、満杯でない山 " + Find.CurrentMap.listerMergeables.ThingsPotentiallyNeedingMerging().Count + " 個");
            }
            foreach (string head in new[] { "担当 ", "作業 ", "作業の処理別 " })
                foreach (KeyValuePair<string, long> kv in timed.Where(k => k.Key.StartsWith(head)).OrderByDescending(k => k.Value).Take(20))
                    Note("    [仕事探し] " + (kv.Value * perTick).ToString("F3") + " ms  " + kv.Key);
            foreach (KeyValuePair<string, long> kv in timed.OrderByDescending(k => k.Value).Take(70))
                Note("    " + (kv.Value * perTick).ToString("F3") + " ms  " + kv.Key);
        }

        static void Profile()
        {
            if (profPhase < 0)
            {
                foreach (Window w in Find.WindowStack.Windows.ToList())
                    if (w.GetType().Name == "EditWindow_Log") w.Close(false);
                if (Find.AnyPlayerHomeMap != null) Current.Game.CurrentMap = Find.AnyPlayerHomeMap;
                if (WorldRendererUtility.WorldRendered) CameraJumper.TryHideWorld();
                Note("測定: 拠点 " + Find.CurrentMap.Parent.LabelCap + " / 入植者 " + Find.CurrentMap.mapPawns.FreeColonistsSpawnedCount + " / 地図上の人や動物 " + Find.CurrentMap.mapPawns.AllPawnsSpawnedCount + " / 物 " + Find.CurrentMap.listerThings.AllThings.Count);
                profPhase = 0; StartPhase(); return;
            }
            profFrames++;
            if (UnityEngine.Time.unscaledDeltaTime > profMaxDt) profMaxDt = UnityEngine.Time.unscaledDeltaTime;
            if (profSw.Elapsed.TotalSeconds < profSec[profPhase]) return;
            double sec = profSw.Elapsed.TotalSeconds;
            int ticks = Find.TickManager.TicksGame - profTick0;
            if (timingHarmony != null) { ReportTiming(ticks); timingHarmony = null; }
            Note("  " + PhaseName(profPhase) + ": " + (profFrames / sec).ToString("F1") + " フレーム/秒, " + (ticks / sec).ToString("F0") + " tick/秒（目標 " + (60 * Find.TickManager.TickRateMultiplier).ToString("F0") + "）, 一番長いフレーム " + (profMaxDt * 1000).ToString("F0") + " ms, ERROR " + errors.Count);
            profPhase++;
            if (profPhase >= profSpeeds.Length) { Find.TickManager.CurTimeSpeed = TimeSpeed.Paused; Finish(); return; }
            StartPhase();
        }

        static void StartPhase()
        {
            Find.TickManager.CurTimeSpeed = profSpeeds[profPhase];
            if (profWorld[profPhase]) CameraJumper.TryShowWorld(); else if (WorldRendererUtility.WorldRendered) CameraJumper.TryHideWorld();
            File.WriteAllText(Path.Combine(dir, "phase.txt"), PhaseName(profPhase));
            if (profPhase == 4) StartTiming();
            profFrames = 0; profMaxDt = 0; profTick0 = Find.TickManager.TicksGame; profSw = Stopwatch.StartNew();
        }

        public static void Update()
        {
            if (finished || Current.ProgramState != ProgramState.Playing || Find.CurrentMap == null) return;
            if (wait > 0) { wait--; return; }
            if (profile) { Profile(); return; }
            try { Run(); }
            catch (Exception e)
            {
                fails++; Note("FAIL exception (scenario " + scenIndex + " phase " + phase + "): " + e);
                try { if (cur != null && cur.map != null) Cleanup(cur); } catch (Exception) { }
                NextScenario();
            }
        }

        static void Run()
        {
            if (scenIndex < 0)
            {
                foreach (Window w in Find.WindowStack.Windows.ToList())
                    if (w.GetType().Name == "EditWindow_Log") w.Close(false);
                home = Find.CurrentMap;
                if (!home.IsPlayerHome && Find.AnyPlayerHomeMap != null) { home = Find.AnyPlayerHomeMap; Current.Game.CurrentMap = home; }
                if (!savePath.NullOrEmpty()) Note("セーブのコピーで実行: " + savePath + " / 拠点 " + home.Parent.LabelCap + " / 入植者 " + home.mapPawns.FreeColonistsSpawnedCount + " 人");
                Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                timeoutBefore = LaunchSchedulerModEntry.Settings.timeoutHours;
                LaunchSchedulerModEntry.Settings.timeoutHours = 0f;   // 時間切れは場面 Q だけで確かめる（長い場面で確認ボックスが出て止まらないように）
                Define();
                string only = Environment.GetEnvironmentVariable("LS_AUTOTEST_ONLY");
                if (only.NullOrEmpty() || only.Contains("2")) OrbitReturnRangeCheck();
                if (!only.NullOrEmpty()) scens = scens.Where(z => only.Contains(z.name.Substring(0, 1))).ToList();
                foreach (Scen z in scens.Where(z => z.shuttleDef != null && DefDatabase<ThingDef>.GetNamedSilentFail(z.shuttleDef) == null).ToList())
                {
                    Note(z.name + ": " + z.shuttleDef + " が無い環境なので対象外");
                    scens.Remove(z);
                }
                Note("有効なDLC: " + string.Join(", ", ModLister.AllExpansions.Where(e => e.Status == ExpansionStatus.Active && !e.isCore).Select(e => e.label).ToArray()));
                if (!ModsConfig.BiotechActive)
                {
                    int before = scens.Count;
                    scens = scens.Where(z => !z.name.Contains("赤ちゃん")).ToList();
                    Note("Biotech なし: 赤ちゃんの場面 " + (before - scens.Count) + " 個は対象外");
                }
                Note("場面 " + scens.Count + " 個 / MOD の数 " + LoadedModManager.RunningModsListForReading.Count);
                scenIndex = 0; phase = 0;
                return;
            }
            if (scenIndex >= scens.Count) { Finish(); return; }
            cur = scens[scenIndex];
            if (phase == 0) { Setup(cur); phase = 1; wait = 20; return; }
            if (phase == 1) { Accept(cur); return; }
            if (phase == 2) { Tick(cur); return; }
            if (phase == 3) { Judge(cur); NextScenario(); return; }
        }

        static void NextScenario()
        {
            foreach (Window w in Find.WindowStack.Windows.ToList())
                if (w is Dialog_LoadTransporters || w is Dialog_NodeTree) w.Close(false);
            if (cur != null && cur.map != null && cur.map != home && Find.Maps.Contains(cur.map))
            {
                Current.Game.CurrentMap = home;
            }
            scenIndex++; phase = 0; wait = 30;
        }

        static void Setup(Scen x)
        {
            Note("");
            Note("■ " + x.name);
            x.errorsAtStart = errors.Count;
            if (x.orbitReturn)
            {
                x.map = MakeOrbitMap();
                Current.Game.CurrentMap = x.map;
            }
            else if (x.expedition)
            {
                x.map = MakeExpeditionMap();
                Current.Game.CurrentMap = x.map;
            }
            else x.map = home;
            Pacify(x.map);
            if (x.expedition || x.orbitReturn) usedCenters.Clear();
            x.center = FindOpenArea(x.map);
            PrepareArea(x);
            x.setup(x);
            Find.CameraDriver.JumpToCurrentMapLoc(x.center);
            if (x.orbitReturn)
            {
                // 実際にシャトルの「拠点へ戻る」ギズモボタンを押す
                string wantLabel = "LaunchScheduler_ReturnToBase".Translate().ToString();
                Command_Action returnGizmo = x.group[0].parent.GetGizmos()
                    .OfType<Command_Action>()
                    .FirstOrDefault(g => g.defaultLabel == wantLabel);
                Check(returnGizmo != null, "軌道上のシャトルに「拠点へ戻る」ギズモがある");
                if (returnGizmo == null) { phase = 3; wait = 5; return; }
                int msgCountBefore = x.messages.Count;
                returnGizmo.action();
                bool opened = Find.WindowStack.Windows.OfType<Dialog_LoadTransporters>().Any();
                string newMsgs = string.Join(" | ", x.messages.Skip(msgCountBefore).ToArray());
                Check(!newMsgs.Contains("LaunchScheduler_ReturnOutOfRange".Translate().ToString()), "「燃料または射程が足りず」エラーが出ていない（メッセージ: " + (newMsgs.NullOrEmpty() ? "なし" : newMsgs) + "）");
                Check(opened, "帰還ボタンを押して積み込み画面（Dialog_LoadTransporters）が開いた");
                if (!opened) { phase = 3; wait = 5; return; }
                return;
            }
            ScheduleDialogContext.NextDialogIsScheduled = false;
            Find.WindowStack.Add(new Dialog_LoadTransporters(x.map, x.group));
        }

        static void Accept(Scen x)
        {
            Dialog_LoadTransporters dlg = Find.WindowStack.Windows.OfType<Dialog_LoadTransporters>().FirstOrDefault();
            List<TransferableOneWay> trs = (List<TransferableOneWay>)AccessTools.Field(typeof(Dialog_LoadTransporters), "transferables").GetValue(dlg);
            int pawnsSet = 0;
            Dictionary<ThingDef, int> want = new Dictionary<ThingDef, int>(x.plannedItems);
            foreach (TransferableOneWay tr in trs)
            {
                Pawn p = tr.AnyThing as Pawn;
                if (p != null) { if (x.plannedPawns.Contains(p)) { tr.AdjustTo(1); pawnsSet++; } else tr.AdjustTo(0); continue; }
                int w;
                if (tr.ThingDef != null && want.TryGetValue(tr.ThingDef, out w) && w > 0 && tr.things.Any(t => x.items.Contains(t)))
                {
                    int n = Math.Min(w, tr.GetMaximumToTransfer());
                    tr.AdjustTo(n);
                    want[tr.ThingDef] = w - n;
                }
                else tr.AdjustTo(0);
            }
            foreach (KeyValuePair<ThingDef, int> kv in want)
                if (kv.Value > 0) { Note("  （画面で選べなかった: " + kv.Key.defName + " x" + kv.Value + "）"); x.plannedItems[kv.Key] -= kv.Value; }
            if (pawnsSet != x.plannedPawns.Count) Note("  （画面で選べた人: " + pawnsSet + "/" + x.plannedPawns.Count + "）");
            bool ok = (bool)AccessTools.Method(typeof(Dialog_LoadTransporters), "TryAccept").Invoke(dlg, null);
            dlg.Close(false);
            float total = x.plannedPawns.Sum(p => MassOf(p)) + x.plannedItems.Sum(kv => kv.Key.GetStatValueAbstract(StatDefOf.Mass) * kv.Value);
            Note("  予定: 人 " + x.plannedPawns.Count + " / 荷物 " + string.Join(", ", x.plannedItems.Select(kv => kv.Key.label + "x" + kv.Value).ToArray())
                + " / 約 " + total.ToString("F0") + "kg（ポッド " + x.pods + " 台 = " + (x.pods * x.group[0].MassCapacity).ToString("F0") + "kg）");
            if (!ok)
            {
                Check(false, "積み込みの画面で決定できなかった: " + LiveMessages());
                phase = 3; wait = 5; return;
            }
            x.groupID = x.group[0].groupID;
            if (x.orbitReturn)
            {
                // 帰還ボタン経由の場合、TryAccept だけで MOD 側が自動で帰還スケジュールを登録しているはず
                ScheduledLaunch autoSched = LaunchScheduleManager.Current.GetSchedule(x.groupID);
                Check(autoSched != null, "積み込み決定後、帰還スケジュールが自動登録された");
                if (autoSched != null)
                {
                    Note("    自動登録された帰還先: tile=" + autoSched.destinationTile + "（拠点 home=" + home.Tile + "） / label=" + autoSched.destinationLabel);
                    Check(autoSched.destinationTile == home.Tile, "帰還先が地上の拠点タイルと一致している");
                    Check(autoSched.useReturnMarker, "帰還マーカー／安全着陸モードになっている");
                }
                else
                {
                    phase = 3; wait = 5; return;
                }
                x.startTick = Find.TickManager.TicksGame;
                Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                phase = 2;
                return;
            }
            for (int i = 0; i < x.group.Count; i++)
            {
                List<string> plan = new List<string>();
                if (x.group[i].leftToLoad != null)
                    foreach (TransferableOneWay tr in x.group[i].leftToLoad)
                        if (tr.CountToTransfer > 0) plan.Add((tr.AnyThing is Pawn ? ((Pawn)tr.AnyThing).LabelShort : tr.AnyThing.def.label) + "x" + tr.CountToTransfer
                            + (tr.AnyThing is Pawn ? "" : "[" + string.Join(",", tr.things.Select(t => (x.items.Contains(t) ? "自分" : "他") + t.stackCount + (t.Spawned ? "" : "?")).ToArray()) + "]"));
                Note("    ポッド" + i + " の予定: " + string.Join(", ", plan.ToArray()));
            }
            PlanetTile dest = FreeTileNear(x.map.Tile);
            ScheduledLaunch s = new ScheduledLaunch();
            s.destinationTile = dest;
            s.arrivalAction = new TransportersArrivalAction_FormCaravan("MessageTransportPodsArrived");
            s.originTile = x.map.Tile;
            s.destinationLabel = "test";
            s.scheduledTick = Find.TickManager.TicksGame;
            if (x.policy >= 0) s.downedPolicy = x.policy;
            LaunchScheduleManager.Current.SetSchedule(x.groupID, s);
            x.startTick = Find.TickManager.TicksGame;
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            foreach (Pawn pp in x.plannedPawns)
                if (pp.inventory != null)
                    foreach (Thing it in pp.inventory.innerContainer) { int m; x.invBefore.TryGetValue(it.def, out m); x.invBefore[it.def] = m + it.stackCount; }
            x.hook(x, 0);
            phase = 2;
        }

        static float MassOf(Pawn p)
        {
            return CollectionsMassCalculator.MassUsage(new List<Thing> { p }, IgnorePawnsInventoryMode.IgnoreIfAssignedToUnload, true);
        }

        static void Tick(Scen x)
        {
            if (UnityEngine.Time.realtimeSinceStartup < holdUntil) return;   // 画面を撮る間は進めない
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 40)
            {
                doSingleTick.Invoke(Find.TickManager, null);
                int t = Find.TickManager.TicksGame - x.startTick;
                if (x.orbitReturn)
                {
                    if (x.launched)
                    {
                        if (!x.flags.ContainsKey("orbit_launched"))
                        {
                            x.flags["orbit_launched"] = t;
                            Event(x, "軌道から発射した（地上拠点へ向けて飛行中）");
                        }
                        if (x.plannedPawns.Count > 0 && x.plannedPawns[0].Map == home)
                        {
                            x.arrived = true;
                            Event(x, "地上の拠点に着陸した");
                            phase = 3; wait = 5; return;
                        }
                        if (t - x.flags["orbit_launched"] > 20000)
                        {
                            Event(x, "発射後 20000 tick たっても地上拠点に着陸しない");
                            phase = 3; wait = 5; return;
                        }
                    }
                    else if (t % 60 == 0 && !LaunchScheduleManager.Current.HasSchedule(x.groupID))
                    {
                        Event(x, "発射せずに予約が消えた（中止）: " + LiveMessages());
                        phase = 3; wait = 5; return;
                    }
                    if (t >= Timeout)
                    {
                        Event(x, "1日たっても発射・着陸しない（時間切れ）");
                        phase = 3; wait = 5; return;
                    }
                    continue;
                }
                if (x.launched) { Event(x, "発射した"); phase = 3; wait = 5; return; }
                // 場面 R：発射前のカウントダウンの途中を撮る（溜まったグレーの上に青の回転が重なるか）
                if (x.name.StartsWith("R") && !x.flags.ContainsKey("cdshot"))
                {
                    ScheduledLaunch sl = LaunchScheduleManager.Current.GetSchedule(x.groupID);
                    if (sl != null && sl.launchCountdownStartTick >= 0 && Find.TickManager.TicksGame - sl.launchCountdownStartTick >= 30)
                    {
                        x.flags["cdshot"] = t;
                        Event(x, "カウントダウン途中を撮影（積み込み " + (AutoLaunchCountdownOverlay.LoadedFraction(x.group[1]) * 100f).ToString("F0") + "%）");
                        Find.CameraDriver.SetRootPosAndSize(x.group[1].parent.DrawPos, 4f);
                        Shot("countdown");
                        holdUntil = UnityEngine.Time.realtimeSinceStartup + 3f;
                        return;
                    }
                }
                if (t % 60 == 0)
                {
                    x.hook(x, t);
                    if (UnityEngine.Time.realtimeSinceStartup < holdUntil) return;
                    Watch(x, t);
                    if (!LaunchScheduleManager.Current.HasSchedule(x.groupID))
                    {
                        Event(x, "発射せずに予約が消えた（中止）: " + LiveMessages());
                        phase = 3; wait = 5; return;
                    }
                }
                if (t >= Timeout)
                {
                    Event(x, "1日たっても発射しない（時間切れ）");
                    phase = 3; wait = 5; return;
                }
            }
        }

        // cheap: every 60 ticks, who went in / came out of the pods
        static void Watch(Scen x, int t)
        {
            HashSet<Pawn> now = new HashSet<Pawn>();
            for (int i = 0; i < x.plannedPawns.Count; i++)
                if (InPod(x, x.plannedPawns[i])) now.Add(x.plannedPawns[i]);
            foreach (Pawn p in now) if (!x.inPodLast.Contains(p)) Event(x, p.LabelShort + " がポッドに入った");
            foreach (Pawn p in x.inPodLast)
                if (!now.Contains(p))
                    Event(x, p.LabelShort + " がポッドから出た → " + Where(p));
            x.inPodLast = now;
            if (t % 7500 == 0 && t > 0) Event(x, "途中経過: " + State(x));
        }

        static string Where(Pawn p)
        {
            if (p.Dead) return "死亡";
            string s = p.Spawned ? ("地図の上 " + p.Position) : ("持たれている/中: " + (p.ParentHolder == null ? "?" : p.ParentHolder.GetType().Name));
            Pawn carrier = p.ParentHolder is Pawn_CarryTracker ? ((Pawn_CarryTracker)p.ParentHolder).pawn : null;
            if (carrier != null) s += "（" + carrier.LabelShort + " が運んでいる: " + (carrier.CurJob == null ? "-" : carrier.CurJob.def.defName) + "）";
            if (p.Spawned) s += " 仕事=" + (p.CurJob == null ? "-" : p.CurJob.def.defName) + (p.Downed ? " 倒れている" : "") + (p.Drafted ? " 徴兵中" : "");
            if (p.needs != null && p.needs.food != null) s += " 食=" + p.needs.food.CurLevelPercentage.ToString("F2");
            if (p.needs != null && p.needs.rest != null) s += " 眠=" + p.needs.rest.CurLevelPercentage.ToString("F2");
            Lord l = p.GetLord();
            s += " 隊=" + (l == null ? "なし" : l.LordJob.GetType().Name);
            return s;
        }

        static string State(Scen x)
        {
            List<string> parts = new List<string>();
            int leftEntries = 0, leftCount = 0;
            foreach (CompTransporter c in x.group)
                if (c.leftToLoad != null)
                    foreach (TransferableOneWay tr in c.leftToLoad)
                        if (tr.CountToTransfer > 0) { leftEntries++; leftCount += tr.CountToTransfer; }
            parts.Add("積み残し予定 " + leftEntries + "件/" + leftCount + "個");
            foreach (CompTransporter c in x.group)
                if (c.leftToLoad != null)
                    foreach (TransferableOneWay tr in c.leftToLoad)
                        if (tr.CountToTransfer > 0 && !(tr.AnyThing is Pawn))
                        {
                            List<string> where = new List<string>();
                            foreach (Thing t in x.map.listerThings.ThingsOfDef(tr.ThingDef))
                                if (t.Spawned && t.Position.InHorDistOf(x.center, 20f))
                                    where.Add(t.stackCount + "@" + t.Position + (t.IsForbidden(Faction.OfPlayer) ? "禁止" : "") + (x.map.reservationManager.IsReservedByAnyoneOf(t, Faction.OfPlayer) ? "予約済" : "") + (x.items.Contains(t) ? "自分" : ""));
                            foreach (Pawn pw in x.map.mapPawns.AllPawnsSpawned)
                                if (pw.carryTracker != null && pw.carryTracker.CarriedThing != null && pw.carryTracker.CarriedThing.def == tr.ThingDef) where.Add(pw.LabelShort + "の手" + pw.carryTracker.CarriedThing.stackCount);
                            parts.Add(tr.ThingDef.label + "x" + tr.CountToTransfer + " → 近くにある: " + (where.Count == 0 ? "なし" : string.Join(" ", where.ToArray())));
                        }
            parts.Add("中身 " + string.Join(",", x.group.Select(c => c.innerContainer.Count.ToString()).ToArray()));
            parts.Add("予約 " + (LaunchScheduleManager.Current.HasSchedule(x.groupID) ? "あり" : "なし"));
            List<string> outside = new List<string>();
            foreach (Pawn p in x.plannedPawns) if (!InPod(x, p)) outside.Add(p.LabelShort + "[" + Where(p) + "]");
            if (outside.Count > 0) parts.Add("外にいる人: " + string.Join(" / ", outside.ToArray()));
            return string.Join(" | ", parts.ToArray());
        }

        static string LiveMessages()
        {
            try
            {
                return string.Join(" | ", ((List<Message>)AccessTools.Field(typeof(Messages), "liveMessages").GetValue(null)).Select(m => m.text).ToArray());
            }
            catch (Exception e) { return "(read failed " + e.GetType().Name + ")"; }
        }

        static void Judge(Scen x)
        {
            int took = (x.launched ? x.launchTick : Find.TickManager.TicksGame) - x.startTick;
            Note("  かかった時間: " + took + " tick（ゲーム内 " + (took / 2500f).ToString("F1") + " 時間）");
            int sc;
            if (x.flags.TryGetValue("selfcarry", out sc)) Check(false, "誰かが自分自身を抱えようとした（本番ならゲームが固まる）: " + sc + " 回");
            if (!x.launched)
            {
                Check(false, "発射しなかった");
                Note("  そのときの状態: " + State(x));
                // 積み残し予定が指している物と、近くの地面にある同じ種類の物（2026-12-12 E/O の調査）
                foreach (CompTransporter c in x.group)
                    if (c.leftToLoad != null)
                        foreach (TransferableOneWay tr in c.leftToLoad)
                        {
                            if (tr.CountToTransfer <= 0 || tr.AnyThing == null) continue;
                            Note("    予定 " + tr.ThingDef.label + "x" + tr.CountToTransfer + " が指す物: " + string.Join(" / ", tr.things.Select(t => "#" + t.thingIDNumber + " x" + t.stackCount
                                + (t.Destroyed ? " 消滅" : t.Spawned ? " 地面" + t.Position + (t.IsForbidden(Faction.OfPlayer) ? " 禁止" : "") + (x.pawns[0].Map == x.map && !x.pawns[0].Spawned ? "" : "") + " 届く=" + x.map.reachability.CanReach(x.group[0].parent.Position, t, PathEndMode.ClosestTouch, TraverseParms.For(TraverseMode.PassDoors)) : " 中:" + (t.ParentHolder == null ? "?" : t.ParentHolder.GetType().Name))).ToArray()));
                            foreach (Thing g in x.map.listerThings.ThingsOfDef(tr.ThingDef))
                                if (g.Spawned && g.Position.InHorDistOf(x.center, 16f))
                                    Note("      地面の " + g.def.label + " #" + g.thingIDNumber + " x" + g.stackCount + " " + g.Position + (tr.things.Contains(g) ? "（予定に入っている）" : "（予定に入っていない）")
                                        + (g.IsForbidden(Faction.OfPlayer) ? " 禁止" : "") + " 予約者=" + (x.map.reservationManager.FirstRespectedReserver(g, x.pawns[0]) == null ? "-" : x.map.reservationManager.FirstRespectedReserver(g, x.pawns[0]).LabelShort));
                        }
                Shot(scenIndex + "_stuck");
            }
            else
            {
                List<string> missingPawns = new List<string>();
                foreach (Pawn p in x.plannedPawns)
                    if (!x.launchedThings.Contains(p)) missingPawns.Add(p.LabelShort + "[" + Where(p) + "]");
                Check(missingPawns.Count == 0, "予定した人が全員乗って発射" + (missingPawns.Count == 0 ? "" : " ／ 置いていかれた: " + string.Join(" / ", missingPawns.ToArray())));

                Dictionary<ThingDef, int> got = new Dictionary<ThingDef, int>();
                int inInv = 0;
                foreach (Thing t in x.launchedThings)
                {
                    Pawn lp = t as Pawn;
                    if (lp != null)
                    {
                        // cargo can also travel in a passenger's inventory (the base game drops what a pawn carries into it)
                        if (lp.inventory != null)
                            foreach (Thing it in lp.inventory.innerContainer)
                                if (x.plannedItems.ContainsKey(it.def)) { int m; got.TryGetValue(it.def, out m); got[it.def] = m + it.stackCount; inInv += it.stackCount; }
                        continue;
                    }
                    int n; got.TryGetValue(t.def, out n); got[t.def] = n + t.stackCount;
                }
                foreach (KeyValuePair<ThingDef, int> kv in x.invBefore)
                    if (got.ContainsKey(kv.Key)) { got[kv.Key] -= kv.Value; inInv -= kv.Value; }
                if (inInv > 0) Note("    （乗った人の持ち物の中に予定の荷物 " + inInv + " 個）");
                List<string> short_ = new List<string>();
                foreach (KeyValuePair<ThingDef, int> kv in x.plannedItems)
                {
                    int n; got.TryGetValue(kv.Key, out n);
                    if (n < kv.Value)
                    {
                        // still lying on the map? then it was left behind (not consumed)
                        int onMap = x.items.Where(t => t.def == kv.Key && !t.Destroyed && t.Spawned && t.Map == x.map).Sum(t => t.stackCount);
                        short_.Add(kv.Key.label + " " + n + "/" + kv.Value + "（自分の山で地面に残っている " + onMap + " / " + Holders(x.map, kv.Key.label) + "）");
                    }
                }
                Check(short_.Count == 0, "予定した荷物が全部乗って発射" + (short_.Count == 0 ? "" : " ／ 足りない: " + string.Join(", ", short_.ToArray())));
                if (x.orbitReturn)
                {
                    Check(x.arrived, "地上の拠点（home）に着陸した");
                }
            }
            if (x.judge != null) x.judge(x);
            List<string> allErr = errors.Skip(x.errorsAtStart).Distinct().ToList();
            List<string> newErr = allErr.Where(e => e.IndexOf("LaunchScheduler", StringComparison.OrdinalIgnoreCase) >= 0 || e.IndexOf("ransport", StringComparison.OrdinalIgnoreCase) >= 0 || e.IndexOf("BulkLoad", StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            foreach (string e in allErr.Except(newErr).Take(3)) Note("    （ほかの MOD のエラー、判定に入れない: " + (e.Length > 160 ? e.Substring(0, 160) : e) + "）");
            Check(newErr.Count == 0, "エラーのログが出ていない" + (newErr.Count == 0 ? "" : "（" + newErr.Count + " 種類）"));
            foreach (string e in newErr.Take(5)) Note("    エラー: " + (e.Length > 400 ? e.Substring(0, 400) : e));
            Cleanup(x);
        }

        static void Cleanup(Scen x)
        {
            // clean up remaining planned pawns so they do not disturb the next scenario
            if (LaunchScheduleManager.Current.HasSchedule(x.groupID)) LaunchScheduleManager.Current.RemoveSchedule(x.groupID);
            foreach (CompTransporter c in x.group)
                if (c.parent.Spawned && c.LoadingInProgressOrReadyToLaunch) { try { c.CancelLoad(x.map); } catch (Exception) { } }
            foreach (Pawn p in x.plannedPawns)
                if (p.Spawned) p.DeSpawn();
        }

        static void Finish()
        {
            LaunchSchedulerModEntry.Settings.timeoutHours = timeoutBefore;
            Note("");
            Note(fails == 0 ? "ALL PASS" : ("FAILS=" + fails));
            Shot("end");
            File.WriteAllText(Path.Combine(dir, "done.txt"), "done");
            finished = true;
        }
    }
}
