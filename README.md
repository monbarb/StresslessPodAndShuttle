# Stressless Pod and Shuttle

**RimWorld 1.6 / 1.7 (Harmony required / Odyssey supported)**

Adds a dedicated **Auto-launch** workflow, **Return to base** shuttle beacons, **Quick-board** right-click actions, and clean world-space progress overlays to transport pods and Odyssey shuttles—while eliminating world-map switching lag via background layer pre-warming.

---

## Features (English)

- **One-Flow Auto-Launch**: Click **Auto-launch** (or **Auto-launch group**) on transport pods or Odyssey shuttles to select cargo/pawns and immediately choose a destination. Use **Launch as-is** at any time to fire immediately with what is already loaded, or **Cancel auto-launch** to clear only the schedule while keeping cargo and hauling jobs intact.
- **Eliminates World Map Loading Lag**: While you pick cargo and pawns in the loading dialog, dirty world map layers (terrain, roads, rivers, settlements, etc.) are pre-warmed incrementally in the background (1.5 ms/frame budget), eliminating stutter when opening the world map.
- **Return to Base & Shuttle Landing Beacons**:
  - Place 4 **Shuttle landing beacons** (5W power, cyan light) at the corners of a clear area (minimum 5×5 interior) to form a return landing pad. Pads are filled automatically in completion order, and turn red while a returning shuttle has reserved a slot.
  - Supports per-pad **Auto-unload cargo**, configurable **Shuttle Auto-Parking** orientation priorities (Horizontal/Vertical first, East/West/North/South facing), roofed-tile warning highlights, and **Return to base** gizmos on map shuttles, away-map `MapParent`s, and world-map shuttle caravans.
- **Right-Click Quick Boarding**: Select one or more colonists and right-click a pod or shuttle to **Board** or **Board and schedule launch**. Validates mass capacity up front and automatically distributes multi-selected colonists across available pods in the same contiguous launcher lane.
- **Clean In-World Overlays (Configurable & Toggleable)**:
  - **Occupant badge** (top-right): Shows boarded (cyan/yellow) and waiting (gray) silhouettes so you can spot pawns aboard or on their way at a glance.
  - **Progress & countdown gauge** (bottom-right): Unscheduled loaded pods/shuttles show a yellow-to-emerald mass ring. Scheduled transporters show a translucent 10:10 clock with a cyan-to-emerald loading progress ring, then smoothly sweep an emerald-green 1-second radial countdown pie before liftoff with a cyan pulse ring, sparks, and chime.
  - Opacity and individual toggles for occupant icons and progress rings are available in Mod Settings.
- **Fewest Pods, Best-Fuelled Launchers**: Multi-pod loads are packed with First Fit Decreasing (heaviest first) into pods ordered by launcher fuel (most first), keeping a small headroom margin (3%, at least 2 kg) when possible so pawns boarding with extra items do not overload a pod. Pawns are never split, gear and inventory count, and selections that cannot fit pod by pod are refused upfront. Applies to manual loads too, and runs after Bulk Load For Transporters.
- **Empty Pods Stay Behind**: When a scheduled pod group launches, pods that ended up empty are detached from the group and stay on their launchers.
- **Pre-Launch Safety & Overweight Rebalancing**: Validates roof, fuel, range, pilot presence, arrival validity, and shuttle cooldown before liftoff. If a pod is overweight right before liftoff, excess cargo is shifted to sibling pods with spare room; items are never dropped onto the ground automatically—if excess remains, the launch aborts safely with a clear reason.
- **Nothing Left Behind & Pawns Stay Together**: Tracks cargo on the ground, inside storage buildings (including Adaptive Storage / NeatStorage), in haulers' hands, and in boarding/loading pawns' inventories, adopting split/dropped stacks automatically. Planned pawns who step out (e.g. a baby taken out to be fed) are put back on the load list when ready; babies inside scheduled pods do not trigger crying/giggling fits or routine childcare pull-outs (with a malnutrition safety valve); downed pawns/prisoners are kept on the load list and never ejected out of pods.
- **Camera View Controls**: Independent Mod Settings options to keep your current view on auto-launch, on home-base arrival, on away-map arrival (OFF by default), and when launching from an away map (liftoff animation still plays).
- **Loading Timeout**: Single slider in Mod Settings (`6h / 12h / 24h / 48h / Off`, default `24h`). If loading stalls past the limit, vanilla's "not completely loaded—launch anyway?" confirmation appears (`Confirm` = launch as-is, `Go back` = wait another period).
- **Shift-Click Range Multi-Select & Instant Shuttle Disembark**: Hold Shift in the loading dialog to toggle a whole row range at once (ON by default). Optional setting (OFF by default) to disembark all humanlike pawns from a player shuttle together on landing.
- **Note on Auto-Storage Mods (e.g. Autoshelf)**: If items queued for loading are automatically converted/stored into a container (destroying and recreating the `Thing` reference) before haulers pick them up, vanilla `FindThingToHaul` may stop seeing them, triggering the loading timeout dialog—just as with manual launches. Exclude queued items from auto-conversion or adjust the timeout slider if needed.
- **Design Scope (Vanilla Loading Logic)**: Intentionally leaves RimWorld's hauling and pod-loading job logic untouched to maximize mod compatibility.
- **Automated Self-Test Suite**: `Tests/` contains `-quicktest` scenario tests (`Tests/run_lsauto.ps1`, `LSAutoTest.cs`, `LSAttackTest.cs`, `LSViewTest.cs`, `LSDemoTest.cs`).

---

## 機能概要（日本語）

- **積載から目的地指定まで一気通貫**: 輸送ポッド（複数まとめて自動発射）や Odyssey シャトルに追加される **「自動発射を予約」** ギズモから、積み荷・搭乗者の選択直後にそのまま目的地を指定できます。待機中は **「今の状態で発射」** で即座に発射でき、**「自動発射を解除」** で積載作業を保ったまま予約だけを取り消せます。
- **ワールドマップ読み込みのラグを解消**: 積み荷を選んでいる間に、裏側でワールドマップの描画レイヤー（地形・道路・河川・拠点など）を少しずつ事前生成（1フレーム最大 1.5ms）し、目的地選択時のカクつきを抑えます。
- **拠点帰還＆シャトル着陸ビーコン**:
  - 空きエリアの四隅に **シャトル着陸ビーコン**（5W・水色ライト）を4つ設置すると着陸パッド（最小内寸 5×5）として有効化され、完成順に自動利用されます。帰還予約が入るとビーコンが赤く点灯し、屋根のあるマスも選択時に強調表示されます。
  - パッド単位の **「積荷を自動でおろす」**、MOD 設定での **シャトル自動配置の向き優先度**（横置き/縦置き優先・東西南北）、さらにマップ上のシャトル・遠征先マップ（ワールド上）・シャトル帯同キャラバンからの **「拠点に戻る」** ギズモに対応しています。
- **右クリックでクイック搭乗**: コロニストを1人または複数選択してポッド／シャトルを右クリックすると、重量上限を事前チェックした上で **「乗せる」**・**「乗せて発射予約」** が選べます。複数人選択時は同じレーン上の空きポッドへ自動で振り分けます。
- **直感的なワールド内オーバーレイ（不透明度・個別 ON/OFF 対応）**:
  - **搭乗アイコン（右上）**: 搭乗済み（シアン／黄）と乗車待ち（グレー）を人型シルエットで表示します。
  - **進捗・カウントダウンゲージ（右下）**: 未予約でも積載中なら黄色→緑の質量リングを表示。予約中は半透明の10時10分時計＋シアン→緑の積載進捗リングを表示し、完了後は **1秒かけてエメラルドグリーンの円グラフが滑らかに満ち**、光輪エフェクト・火花・効果音とともに自動発射します。
- **ポッドは少なく、燃料の多い発射台から**: 複数ポッドの積み込み時は First Fit Decreasing（重い順）＋燃料の多い発射台優先で自動配分し、収まる場合は各ポッドに余裕（3%、最低 2kg）を残します。人は分割せず装備・持ち物も計上し、どう分けても1台ずつに収まらない選択は開始時に断ります（通常積載や Bulk Load For Transporters 併用時にも動作）。
- **空のポッドは発射台に残す**: 予約発射の完了時に空のままだったポッドはグループから外して発射台に残し、中身のあるポッドだけを発射します。
- **発射前の安全検証と重量再配分**: 屋根・燃料・射程・パイロット搭乗・着弾先の有効性・シャトルのクールダウンを自動検証します。発射直前に重量超過したポッドがある場合、空きのある他ポッドへ余剰荷物を移して調整します（地面への勝手な荷降ろしは行わず、それでも収まらない場合は理由を表示して安全に中止します）。
- **荷物を置いていかない＆人をそろえて発射**: 地面・ストレージ建物内（Adaptive Storage / NeatStorage 等）・運搬役の手の中・搭乗/積載中ポーンの持ち物を追跡し、運搬途中で分割・ドロップされた山も自動で予定に戻します。一時的に外へ出た予定ポーンも準備ができ次第予定へ戻し、予約中ポッド内の赤ちゃんはぐずりや通常授乳による連れ出しを抑止します（栄養失調時の安全弁あり）。倒れたポーンや囚人はポッドから追い出さず、バニラ準拠で運び込みます。
- **画面遷移の個別制御**: 自動発射時・拠点着陸時・遠征先着陸時（初期 OFF）・遠征先からの発進時の視点維持をそれぞれ MOD 設定で切り替えられます（発進アニメーションはそのまま再生されます）。
- **積み込みタイムアウト確認**: MOD 設定の単一スライダー（`6時間 / 12時間 / 24時間 / 48時間 / 出さない`、初期 `24時間`）で設定可能。超過時はバニラの「まだ荷積みされていません…本当に発射しますか？」確認を出し、了承でそのまま発射、戻るで再待機します。
- **Shift＋クリック範囲選択＆シャトル一斉降車**: 積載画面で Shift を押しながらクリックすると範囲内を一括切替できます（初期 ON）。またオプション（初期 OFF）で、プレイヤーシャトル着陸時に人間ポーンを全員まとめて降ろせます。
- **自動収納系 MOD（Autoshelf 等）併用時の注意**: 積み込み待ちアイテムが運搬前に自動変換・収納されると（元の `Thing` が破棄されるため）、バニラ仕様上ポーンが対象を見失いタイムアウト確認が出る場合があります（手動発射と同様）。該当アイテムを自動変換対象外にするかタイムアウト設定を調整してください。
- **設計方針（バニラ積載ロジック準拠）**: 他 MOD との競合を避けるため、運搬・積み込みジョブ自体のロジックには手を加えず、予約発射・複数ポッド協調・荷物配置最適化・帰還支援に徹しています。
- **自動テスト**: `Tests/` に `-quicktest` ベースの自動シナリオテスト群（`Tests/run_lsauto.ps1` 等）を収録しています。
