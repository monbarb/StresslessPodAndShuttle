using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace LaunchScheduler
{
    public enum MultiSelectKey
    {
        Shift = 0,
        Ctrl = 1,
        Alt = 2
    }

    public class LaunchSchedulerSettings : ModSettings
    {
        private const float DefaultTimeoutHours = 24f;
        private const float DefaultOverlayOpacity = 1f;
        private const bool DefaultShowOccupantBadge = true;
        private const bool DefaultShowRoundBar = true;
        private const bool DefaultKeepViewOnAutoLaunch = true;
        private const bool DefaultKeepViewOnHomeArrival = true;
        private const bool DefaultKeepViewOnAwayArrival = false;
        private const bool DefaultSkipLeavingAnimationWhenEmpty = true;
        private const bool DefaultEnableShiftMultiSelect = true;
        private const MultiSelectKey DefaultMultiSelectKey = MultiSelectKey.Shift;
        private const bool DefaultShuttleInstantUnloadAll = true;
        private const bool DefaultDebugMessages = false;
        private const bool DefaultPreferHorizontalShuttle = true;
        private const bool DefaultHorizontalShuttleEast = true;
        private const bool DefaultVerticalShuttleNorth = true;

        public float timeoutHours = DefaultTimeoutHours; // 0 = Off (do not prompt)
        public float overlayOpacity = DefaultOverlayOpacity;
        public bool showOccupantBadgeOverlay = DefaultShowOccupantBadge;
        public bool showRoundBarOverlay = DefaultShowRoundBar;
        public bool keepViewOnAutoLaunch = DefaultKeepViewOnAutoLaunch;
        public bool keepViewOnHomeArrival = DefaultKeepViewOnHomeArrival;
        public bool keepViewOnAwayArrival = DefaultKeepViewOnAwayArrival;
        public bool skipLeavingAnimationWhenEmpty = DefaultSkipLeavingAnimationWhenEmpty;
        public bool enableShiftMultiSelect = DefaultEnableShiftMultiSelect;
        public MultiSelectKey multiSelectKey = DefaultMultiSelectKey;
        public bool shuttleInstantUnloadAll = DefaultShuttleInstantUnloadAll;

        public string MultiSelectKeyLabel
        {
            get
            {
                switch (multiSelectKey)
                {
                    case MultiSelectKey.Ctrl: return "Ctrl";
                    case MultiSelectKey.Alt: return "Alt";
                    default: return "Shift";
                }
            }
        }
        public bool debugMessages = DefaultDebugMessages;

        // Shuttle auto-parking orientation priority settings
        public bool preferHorizontalShuttle = DefaultPreferHorizontalShuttle;
        public bool horizontalShuttleEast = DefaultHorizontalShuttleEast;
        public bool verticalShuttleNorth = DefaultVerticalShuttleNorth;

        public static int ShuttleParkingSettingsVersion;

        public Rot4 PreferredHorizontalRot
        {
            get { return horizontalShuttleEast ? Rot4.East : Rot4.West; }
        }

        public Rot4 PreferredVerticalRot
        {
            get { return verticalShuttleNorth ? Rot4.North : Rot4.South; }
        }

        public Rot4 PrimaryShuttleRot
        {
            get { return preferHorizontalShuttle ? PreferredHorizontalRot : PreferredVerticalRot; }
        }

        public void ResetToDefaults()
        {
            timeoutHours = DefaultTimeoutHours;
            overlayOpacity = DefaultOverlayOpacity;
            showOccupantBadgeOverlay = DefaultShowOccupantBadge;
            showRoundBarOverlay = DefaultShowRoundBar;
            keepViewOnAutoLaunch = DefaultKeepViewOnAutoLaunch;
            keepViewOnHomeArrival = DefaultKeepViewOnHomeArrival;
            keepViewOnAwayArrival = DefaultKeepViewOnAwayArrival;
            skipLeavingAnimationWhenEmpty = DefaultSkipLeavingAnimationWhenEmpty;
            enableShiftMultiSelect = DefaultEnableShiftMultiSelect;
            multiSelectKey = DefaultMultiSelectKey;
            shuttleInstantUnloadAll = DefaultShuttleInstantUnloadAll;
            debugMessages = DefaultDebugMessages;
            preferHorizontalShuttle = DefaultPreferHorizontalShuttle;
            horizontalShuttleEast = DefaultHorizontalShuttleEast;
            verticalShuttleNorth = DefaultVerticalShuttleNorth;
            ShuttleParkingSettingsVersion++;
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref timeoutHours, "timeoutHours", DefaultTimeoutHours);
            Scribe_Values.Look(ref overlayOpacity, "overlayOpacity", DefaultOverlayOpacity);
            Scribe_Values.Look(ref showOccupantBadgeOverlay, "showOccupantBadgeOverlay", DefaultShowOccupantBadge);
            Scribe_Values.Look(ref showRoundBarOverlay, "showRoundBarOverlay", DefaultShowRoundBar);
            Scribe_Values.Look(ref keepViewOnAutoLaunch, "keepViewOnAutoLaunch", DefaultKeepViewOnAutoLaunch);
            Scribe_Values.Look(ref keepViewOnHomeArrival, "keepViewOnHomeArrival", DefaultKeepViewOnHomeArrival);
            Scribe_Values.Look(ref keepViewOnAwayArrival, "keepViewOnAwayArrival", DefaultKeepViewOnAwayArrival);
            Scribe_Values.Look(ref skipLeavingAnimationWhenEmpty, "skipLeavingAnimationWhenEmpty", DefaultSkipLeavingAnimationWhenEmpty);
            Scribe_Values.Look(ref enableShiftMultiSelect, "enableShiftMultiSelect", DefaultEnableShiftMultiSelect);
            Scribe_Values.Look(ref multiSelectKey, "multiSelectKey", DefaultMultiSelectKey);
            Scribe_Values.Look(ref shuttleInstantUnloadAll, "shuttleInstantUnloadAll", DefaultShuttleInstantUnloadAll);
            Scribe_Values.Look(ref debugMessages, "debugMessages", DefaultDebugMessages);
            Scribe_Values.Look(ref preferHorizontalShuttle, "preferHorizontalShuttle", DefaultPreferHorizontalShuttle);
            Scribe_Values.Look(ref horizontalShuttleEast, "horizontalShuttleEast", DefaultHorizontalShuttleEast);
            Scribe_Values.Look(ref verticalShuttleNorth, "verticalShuttleNorth", DefaultVerticalShuttleNorth);
        }
    }

    public class LaunchSchedulerModEntry : Mod
    {
        public static LaunchSchedulerSettings Settings;

        // Single slider: 6h / 12h / 24h / 48h / Off (0f = do not prompt)
        private static readonly float[] TimeoutSteps = { 6f, 12f, 24f, 48f, 0f };

        private readonly SettingsWidgets ui = new SettingsWidgets();
        private float lastRepaintTime = -1f;
        private Vector2 scrollPos;
        private float cachedContentHeight = 820f;

        public LaunchSchedulerModEntry(ModContentPack content) : base(content)
        {
            Settings = GetSettings<LaunchSchedulerSettings>();
        }

        public override string SettingsCategory()
        {
            return (Content != null && !Content.Name.NullOrEmpty()) ? Content.Name : "Stressless Pod and Shuttle";
        }

        private static int NearestTimeoutStepIndex(float hours)
        {
            if (hours <= 0.01f)
            {
                return TimeoutSteps.Length - 1;
            }
            int bestIdx = 2; // 24h default
            float bestDist = float.MaxValue;
            float logH = Mathf.Log(Mathf.Max(1f, hours), 2f);
            for (int i = 0; i < TimeoutSteps.Length - 1; i++)
            {
                float d = Mathf.Abs(Mathf.Log(TimeoutSteps[i], 2f) - logH);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestIdx = i;
                }
            }
            return bestIdx;
        }

        public override void DoSettingsWindowContents(Rect inRect)
        {
            if (Settings == null)
            {
                return;
            }
            SettingsWidgets.EnsureTextures();

            // Advance toggle animations only on Repaint so mouse/layout events do not stutter or speed up dt.
            float dt = 0f;
            if (Event.current != null && Event.current.type == EventType.Repaint)
            {
                float now = Time.realtimeSinceStartup;
                dt = lastRepaintTime < 0f ? 0.016f : Mathf.Clamp(now - lastRepaintTime, 0f, 0.1f);
                lastRepaintTime = now;
            }

            float contentWidth = Mathf.Min(inRect.width - 20f, 680f);
            float viewHeight = Mathf.Max(inRect.height, cachedContentHeight);
            Rect viewRect = new Rect(0f, 0f, contentWidth, viewHeight);

            Widgets.BeginScrollView(inRect, ref scrollPos, viewRect);

            float curY = 4f;
            DrawHeaderBanner(ref curY, contentWidth);

            ui.DrawSectionCard(ref curY, contentWidth, "display", "LaunchScheduler_CatDisplay".Translate(), 234f,
                delegate(ref float y, float innerX, float innerW)
                {
                    ui.DrawToggleSetting(
                        ref y, innerX, innerW, dt,
                        "showOccupantBadgeOverlay",
                        "LaunchScheduler_SettingsShowOccupantBadge".Translate(),
                        "LaunchScheduler_SettingsShowOccupantBadgeDesc".Translate(),
                        ref Settings.showOccupantBadgeOverlay);
                    ui.DrawDivider(ref y, innerX, innerW);

                    ui.DrawToggleSetting(
                        ref y, innerX, innerW, dt,
                        "showRoundBarOverlay",
                        "LaunchScheduler_SettingsShowRoundBar".Translate(),
                        "LaunchScheduler_SettingsShowRoundBarDesc".Translate(),
                        ref Settings.showRoundBarOverlay);
                    ui.DrawDivider(ref y, innerX, innerW);

                    DrawOpacitySection(ref y, innerX, innerW);
                });

            ui.DrawSectionCard(ref curY, contentWidth, "camera", "LaunchScheduler_CatCamera".Translate(), 252f,
                delegate(ref float y, float innerX, float innerW)
                {
                    ui.DrawToggleSetting(
                        ref y, innerX, innerW, dt,
                        "keepViewOnAutoLaunch",
                        "LaunchScheduler_SettingsKeepView".Translate(),
                        "LaunchScheduler_SettingsKeepViewDesc".Translate(),
                        ref Settings.keepViewOnAutoLaunch);
                    ui.DrawDivider(ref y, innerX, innerW);

                    ui.DrawToggleSetting(
                        ref y, innerX, innerW, dt,
                        "keepViewOnHomeArrival",
                        "LaunchScheduler_SettingsKeepHomeArrival".Translate(),
                        "LaunchScheduler_SettingsKeepHomeArrivalDesc".Translate(),
                        ref Settings.keepViewOnHomeArrival);
                    ui.DrawDivider(ref y, innerX, innerW);

                    ui.DrawToggleSetting(
                        ref y, innerX, innerW, dt,
                        "keepViewOnAwayArrival",
                        "LaunchScheduler_SettingsSkipAwayJump".Translate(),
                        "LaunchScheduler_SettingsSkipAwayJumpDesc".Translate(),
                        ref Settings.keepViewOnAwayArrival);
                    ui.DrawDivider(ref y, innerX, innerW);

                    ui.DrawToggleSetting(
                        ref y, innerX, innerW, dt,
                        "skipLeavingAnimationWhenEmpty",
                        "LaunchScheduler_SettingsSkipLeaving".Translate(),
                        "LaunchScheduler_SettingsSkipLeavingDesc".Translate(),
                        ref Settings.skipLeavingAnimationWhenEmpty);
                });

            ui.DrawSectionCard(ref curY, contentWidth, "loading", "LaunchScheduler_CatLoading".Translate(), 248f,
                delegate(ref float y, float innerX, float innerW)
                {
                    DrawTimeoutSliderSection(ref y, innerX, innerW);
                    ui.DrawDivider(ref y, innerX, innerW);

                    string keyLabel = Settings.MultiSelectKeyLabel;
                    ui.DrawToggleSetting(
                        ref y, innerX, innerW, dt,
                        "enableShiftMultiSelect",
                        "LaunchScheduler_SettingsShiftMultiSelect".Translate(keyLabel),
                        "LaunchScheduler_SettingsShiftMultiSelectDesc".Translate(keyLabel),
                        ref Settings.enableShiftMultiSelect);

                    DrawMultiSelectKeySection(ref y, innerX, innerW);
                });

            ui.DrawSectionCard(ref curY, contentWidth, "shuttle", "LaunchScheduler_CatShuttle".Translate(), 220f,
                delegate(ref float y, float innerX, float innerW)
                {
                    ui.DrawToggleSetting(
                        ref y, innerX, innerW, dt,
                        "shuttleInstantUnloadAll",
                        "LaunchScheduler_SettingsShuttleInstantUnload".Translate(),
                        "LaunchScheduler_SettingsShuttleInstantUnloadDesc".Translate(),
                        ref Settings.shuttleInstantUnloadAll);
                    ui.DrawDivider(ref y, innerX, innerW);

                    DrawShuttleParkingSection(ref y, innerX, innerW);
                });

            ui.DrawSectionCard(ref curY, contentWidth, "other", "LaunchScheduler_CatOther".Translate(), 66f,
                delegate(ref float y, float innerX, float innerW)
                {
                    ui.DrawToggleSetting(
                        ref y, innerX, innerW, dt,
                        "debugMessages",
                        "LaunchScheduler_SettingsDebugMessages".Translate(),
                        "LaunchScheduler_SettingsDebugMessagesDesc".Translate(),
                        ref Settings.debugMessages);
                });

            curY += 6f;
            const float resetW = 160f;
            const float resetH = 30f;
            Rect resetRect = new Rect(contentWidth - resetW - 2f, curY, resetW, resetH);
            if (Widgets.ButtonText(resetRect, "LaunchScheduler_SettingsResetDefault".Translate()))
            {
                Settings.ResetToDefaults();
                SoundDefOf.Tick_Low.PlayOneShotOnCamera();
            }
            curY += resetH + 10f;

            cachedContentHeight = curY + 8f;
            Widgets.EndScrollView();

            ui.HandleGlobalMouseUp();
        }

        private static void DrawHeaderBanner(ref float curY, float contentWidth)
        {
            Texture2D bannerTex = SettingsWidgets.SettingsBannerTex;
            if (bannerTex == null)
            {
                return;
            }
            float aspect = bannerTex.height > 0
                ? (float)bannerTex.width / bannerTex.height
                : (16f / 9f);
            float bannerH = Mathf.Min(170f, contentWidth / aspect);
            float bannerW = bannerH * aspect;
            float bannerX = (contentWidth - bannerW) * 0.5f;
            Rect bannerRect = new Rect(bannerX, curY, bannerW, bannerH);

            GUI.DrawTexture(bannerRect, bannerTex, ScaleMode.ScaleToFit);

            Color prevBorder = GUI.color;
            GUI.color = SettingsWidgets.CardBorderColor;
            Widgets.DrawBox(bannerRect, 1);
            GUI.color = prevBorder;

            curY += bannerH + 14f;
        }

        private static void DrawMultiSelectKeySection(ref float curY, float x, float width)
        {
            const float rowH = 26f;
            float labelW = Mathf.Min(210f, width * 0.42f);
            Rect labelRect = new Rect(x + 6f, curY, labelW, rowH);
            Color prevColor = GUI.color;
            GUI.color = Settings.enableShiftMultiSelect ? Color.white : new Color(0.60f, 0.66f, 0.72f, 1f);
            TextAnchor prevAnchor = Text.Anchor;
            Text.Anchor = TextAnchor.MiddleLeft;
            GameFont prevFont = Text.Font;
            Text.Font = GameFont.Small;
            Widgets.Label(labelRect, "LaunchScheduler_SettingsMultiSelectKey".Translate());
            Text.Font = prevFont;
            Text.Anchor = prevAnchor;
            GUI.color = prevColor;

            float btnAreaX = x + labelW + 10f;
            float btnW = 72f;
            float gap = 6f;
            MultiSelectKey[] options = { MultiSelectKey.Shift, MultiSelectKey.Ctrl, MultiSelectKey.Alt };
            string[] labels = { "Shift", "Ctrl", "Alt" };
            for (int i = 0; i < options.Length; i++)
            {
                Rect br = new Rect(btnAreaX + i * (btnW + gap), curY, btnW, rowH);
                bool active = Settings.multiSelectKey == options[i];
                Color oldBg = GUI.backgroundColor;
                if (active)
                {
                    GUI.backgroundColor = new Color(0.32f, 0.70f, 0.90f, 1f);
                }
                if (Widgets.ButtonText(br, labels[i]))
                {
                    Settings.multiSelectKey = options[i];
                    SoundDefOf.Tick_High.PlayOneShotOnCamera();
                }
                GUI.backgroundColor = oldBg;
            }
            curY += rowH + 6f;
        }

        private void DrawTimeoutSliderSection(ref float curY, float x, float width)
        {
            int curIdx = NearestTimeoutStepIndex(Settings.timeoutHours);
            bool isOff = TimeoutSteps[curIdx] <= 0.01f;

            string valueText = isOff
                ? "LaunchScheduler_SettingsTimeoutOff".Translate().ToString()
                : "LaunchScheduler_SettingsTimeoutHours".Translate(Mathf.RoundToInt(TimeoutSteps[curIdx])).ToString();

            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(new Rect(x + 2f, curY, width - 4f, 26f), "LaunchScheduler_SettingsTimeoutLabel".Translate(valueText));
            Text.Anchor = TextAnchor.UpperLeft;
            curY += 30f;

            string[] tickLabels = new string[TimeoutSteps.Length];
            for (int i = 0; i < TimeoutSteps.Length; i++)
            {
                tickLabels[i] = TimeoutSteps[i] <= 0.01f
                    ? "LaunchScheduler_SettingsTimeoutOff".Translate().ToString()
                    : "LaunchScheduler_SettingsTimeoutHours".Translate(Mathf.RoundToInt(TimeoutSteps[i])).ToString();
            }

            Rect sliderArea = new Rect(x + 2f, curY, width - 4f, 50f);
            int newIdx = ui.DrawStepSlider(sliderArea, "timeout", curIdx, tickLabels, isOff);
            if (newIdx != curIdx)
            {
                Settings.timeoutHours = TimeoutSteps[newIdx];
            }
            curY += 54f;

            ui.DrawDescription(ref curY, x + 2f, width - 4f, "LaunchScheduler_SettingsTimeoutDesc".Translate());
        }

        private void DrawOpacitySection(ref float curY, float x, float width)
        {
            const float minOpacity = 0.2f;
            const float maxOpacity = 1.0f;
            float clamped = Mathf.Clamp(Settings.overlayOpacity, minOpacity, maxOpacity);
            int pct = Mathf.RoundToInt(clamped * 100f);

            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(new Rect(x + 2f, curY, width - 4f, 26f), "LaunchScheduler_SettingsOverlayOpacity".Translate(pct));
            Text.Anchor = TextAnchor.UpperLeft;
            curY += 28f;

            Rect area = new Rect(x + 2f, curY, width - 4f, 32f);
            Settings.overlayOpacity = ui.DrawContinuousSlider(area, "opacity", clamped, minOpacity, maxOpacity, 0.05f);
            curY += 34f;

            ui.DrawDescription(ref curY, x + 2f, width - 4f, "LaunchScheduler_SettingsOverlayOpacityDesc".Translate());
        }

        private void DrawShuttleParkingSection(ref float curY, float x, float width)
        {
            const float rowH = 30f;
            const float rowGap = 6f;

            if (ui.DrawTwoChoiceRow(
                new Rect(x, curY, width, rowH),
                "LaunchScheduler_SettingsParkingPriority".Translate(),
                "LaunchScheduler_SettingsParkingHorizontal".Translate(),
                "LaunchScheduler_SettingsParkingVertical".Translate(),
                ref Settings.preferHorizontalShuttle))
            {
                LaunchSchedulerSettings.ShuttleParkingSettingsVersion++;
            }
            curY += rowH + rowGap;

            if (ui.DrawTwoChoiceRow(
                new Rect(x, curY, width, rowH),
                "LaunchScheduler_SettingsHorizDir".Translate(),
                "LaunchScheduler_SettingsRotEast".Translate(),
                "LaunchScheduler_SettingsRotWest".Translate(),
                ref Settings.horizontalShuttleEast))
            {
                LaunchSchedulerSettings.ShuttleParkingSettingsVersion++;
            }
            curY += rowH + rowGap;

            if (ui.DrawTwoChoiceRow(
                new Rect(x, curY, width, rowH),
                "LaunchScheduler_SettingsVertDir".Translate(),
                "LaunchScheduler_SettingsRotNorth".Translate(),
                "LaunchScheduler_SettingsRotSouth".Translate(),
                ref Settings.verticalShuttleNorth))
            {
                LaunchSchedulerSettings.ShuttleParkingSettingsVersion++;
            }
            curY += rowH + rowGap + 2f;

            string horizDesc = Settings.horizontalShuttleEast
                ? "LaunchScheduler_SettingsRotEast".Translate().ToString()
                : "LaunchScheduler_SettingsRotWest".Translate().ToString();
            string vertDesc = Settings.verticalShuttleNorth
                ? "LaunchScheduler_SettingsRotNorth".Translate().ToString()
                : "LaunchScheduler_SettingsRotSouth".Translate().ToString();
            string primaryLabel = Settings.preferHorizontalShuttle ? horizDesc : vertDesc;
            string fallbackLabel = Settings.preferHorizontalShuttle ? vertDesc : horizDesc;
            string preview = "LaunchScheduler_SettingsParkingPreview".Translate(primaryLabel, fallbackLabel).ToString();

            ui.DrawDescription(ref curY, x + 2f, width - 4f, preview);
        }
    }
}
