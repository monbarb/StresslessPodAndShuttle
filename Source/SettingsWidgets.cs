using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace LaunchScheduler
{
    /// <summary>
    /// Reusable IMGUI widget toolkit for the mod settings window: dynamically-sized section cards,
    /// animated draggable pill toggles, continuous/discrete sliders, and two-choice segmented rows.
    /// </summary>
    internal sealed class SettingsWidgets
    {
        public delegate void SectionBodyDelegate(ref float curY, float innerX, float innerW);

        private static readonly Color TrackOffColor = new Color(0.22f, 0.25f, 0.30f, 1f);
        private static readonly Color TrackOnColor = new Color(0.20f, 0.72f, 0.94f, 1f);
        private static readonly Color BorderOffColor = new Color(0.42f, 0.48f, 0.56f, 0.85f);
        private static readonly Color BorderOnColor = new Color(0.48f, 0.86f, 1.00f, 0.95f);
        private static readonly Color AccentCyan = new Color(0.32f, 0.80f, 0.98f, 1f);
        private static readonly Color DescColor = new Color(0.72f, 0.77f, 0.84f, 1f);
        private static readonly Color DividerColor = new Color(1f, 1f, 1f, 0.08f);
        private static readonly Color CardBgColor = new Color(0.11f, 0.14f, 0.18f, 0.72f);
        public static readonly Color CardBorderColor = new Color(0.38f, 0.66f, 0.86f, 0.28f);
        private static readonly Color RowHoverColor = new Color(1f, 1f, 1f, 0.045f);
        private static readonly Color SliderBgColor = new Color(0.24f, 0.28f, 0.34f, 1f);
        private static readonly Color SliderDotInactiveColor = new Color(0.45f, 0.50f, 0.58f, 0.9f);
        private static readonly Color SliderLabelInactiveColor = new Color(0.76f, 0.80f, 0.86f, 0.9f);
        private static readonly Color KnobOffColor = new Color(0.76f, 0.80f, 0.85f, 1f);
        private static readonly Color KnobHoverColor = new Color(0.92f, 0.98f, 1f, 1f);
        private static readonly Color ChoiceActiveBg = new Color(0.18f, 0.58f, 0.78f, 0.92f);
        private static readonly Color ChoiceInactiveBg = new Color(0.18f, 0.21f, 0.26f, 0.85f);
        private static readonly Color ChoiceHoverBg = new Color(0.24f, 0.29f, 0.36f, 0.95f);
        private static readonly Color ChoiceInactiveText = new Color(0.78f, 0.84f, 0.90f, 0.95f);

        private static Texture2D toggleTrackTex;
        private static Texture2D toggleBorderTex;
        private static Texture2D toggleKnobTex;
        private static Texture2D sliderTrackTex;
        private static Texture2D sliderDotTex;
        private static Texture2D settingsBannerTex;
        private static bool texturesLoaded;

        private readonly Dictionary<string, float> toggleAnims = new Dictionary<string, float>();
        private readonly Dictionary<string, float> sectionHeights = new Dictionary<string, float>();

        private string draggingToggleId;
        private float toggleDragStartX;
        private bool toggleDragMoved;
        private float toggleDragT;
        private bool pendingToggleCommitOutside;
        private string draggingSliderId;

        public static Texture2D SettingsBannerTex
        {
            get
            {
                EnsureTextures();
                return settingsBannerTex;
            }
        }

        public static void EnsureTextures()
        {
            if (texturesLoaded)
            {
                return;
            }
            texturesLoaded = true;
            toggleTrackTex = ContentFinder<Texture2D>.Get("UI/Settings/ToggleTrack", false) ?? BaseContent.WhiteTex;
            toggleBorderTex = ContentFinder<Texture2D>.Get("UI/Settings/ToggleBorder", false) ?? BaseContent.WhiteTex;
            toggleKnobTex = ContentFinder<Texture2D>.Get("UI/Settings/ToggleKnob", false) ?? BaseContent.WhiteTex;
            sliderTrackTex = ContentFinder<Texture2D>.Get("UI/Settings/SliderTrack", false) ?? BaseContent.WhiteTex;
            sliderDotTex = ContentFinder<Texture2D>.Get("UI/Settings/SliderDot", false) ?? BaseContent.WhiteTex;
            settingsBannerTex = ContentFinder<Texture2D>.Get("UI/Settings/SettingsBanner", false);
        }

        public void HandleGlobalMouseUp()
        {
            if (Event.current != null && Event.current.rawType == EventType.MouseUp)
            {
                draggingSliderId = null;
                if (draggingToggleId != null)
                {
                    // Commit any toggle drag that was released outside the scroll view on the next draw pass.
                    pendingToggleCommitOutside = true;
                }
            }
        }

        public void DrawSectionCard(
            ref float curY,
            float width,
            string sectionId,
            string title,
            float fallbackHeight,
            SectionBodyDelegate drawBody)
        {
            const float padX = 12f;
            const float headerH = 26f;
            float startY = curY;

            Rect titleRect = new Rect(padX + 4f, startY, width - padX * 2f, headerH);
            Color prev = GUI.color;
            GUI.color = AccentCyan;
            GUI.DrawTexture(new Rect(4f, startY + 6f, 3f, 14f), BaseContent.WhiteTex);
            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(titleRect, title);
            Text.Anchor = TextAnchor.UpperLeft;
            GUI.color = prev;

            float cardTop = startY + headerH + 2f;
            float measuredH;
            if (!sectionHeights.TryGetValue(sectionId, out measuredH))
            {
                measuredH = fallbackHeight;
            }

            Rect cardRect = new Rect(0f, cardTop, width, measuredH);
            Widgets.DrawBoxSolid(cardRect, CardBgColor);
            prev = GUI.color;
            GUI.color = CardBorderColor;
            Widgets.DrawBox(cardRect, 1);
            GUI.color = prev;

            float innerY = cardTop + 8f;
            drawBody(ref innerY, padX, width - padX * 2f);
            float actualH = Mathf.Max(40f, innerY + 6f - cardTop);
            sectionHeights[sectionId] = actualH;

            curY = cardTop + actualH + 14f;
        }

        public void DrawDivider(ref float curY, float x, float width)
        {
            curY += 4f;
            Color prev = GUI.color;
            GUI.color = DividerColor;
            GUI.DrawTexture(new Rect(x, curY, width, 1f), BaseContent.WhiteTex);
            GUI.color = prev;
            curY += 6f;
        }

        public void DrawDescription(ref float curY, float x, float width, string desc)
        {
            if (desc.NullOrEmpty())
            {
                return;
            }
            Text.Font = GameFont.Tiny;
            float descH = Text.CalcHeight(desc, width);
            Color prev = GUI.color;
            GUI.color = DescColor;
            Widgets.Label(new Rect(x, curY, width, descH + 2f), desc);
            GUI.color = prev;
            Text.Font = GameFont.Small;
            curY += descH + 2f;
        }

        public void DrawToggleSetting(
            ref float curY,
            float x,
            float width,
            float dt,
            string id,
            string label,
            string desc,
            ref bool value)
        {
            Text.Font = GameFont.Small;
            float labelHeight = Mathf.Max(26f, Text.CalcHeight(label, width - 64f));
            Rect headerRect = new Rect(x, curY, width, labelHeight);

            if (Mouse.IsOver(headerRect))
            {
                Widgets.DrawBoxSolid(headerRect, RowHoverColor);
            }

            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(new Rect(x + 2f, curY, width - 60f, labelHeight), label);
            Text.Anchor = TextAnchor.UpperLeft;

            Rect switchRect = new Rect(x + width - 50f, curY + (labelHeight - 24f) * 0.5f, 48f, 24f);
            DrawPillToggle(switchRect, headerRect, id, ref value, dt);
            curY += labelHeight + 1f;

            DrawDescription(ref curY, x + 2f, width - 60f, desc);
        }

        private void DrawPillToggle(Rect switchRect, Rect clickRowRect, string id, ref bool value, float dt)
        {
            float target = value ? 1f : 0f;
            float anim;
            if (!toggleAnims.TryGetValue(id, out anim))
            {
                anim = target;
            }

            Event ev = Event.current;
            bool isDraggingThis = draggingToggleId == id;

            // Finalize a toggle drag that was released outside the scroll view.
            if (isDraggingThis && pendingToggleCommitOutside)
            {
                bool nextVal = toggleDragMoved ? (toggleDragT >= 0.5f) : !value;
                if (nextVal != value)
                {
                    value = nextVal;
                    PlayToggleSound(value);
                }
                draggingToggleId = null;
                pendingToggleCommitOutside = false;
                isDraggingThis = false;
            }

            float travelLeft = switchRect.x + 12f;
            float travelRight = switchRect.xMax - 12f;
            float travelSpan = Mathf.Max(1f, travelRight - travelLeft);

            if (ev.type == EventType.MouseDown && ev.button == 0)
            {
                if (switchRect.Contains(ev.mousePosition))
                {
                    draggingToggleId = id;
                    pendingToggleCommitOutside = false;
                    toggleDragStartX = ev.mousePosition.x;
                    toggleDragMoved = false;
                    toggleDragT = anim;
                    isDraggingThis = true;
                    ev.Use();
                }
                else if (clickRowRect.Contains(ev.mousePosition))
                {
                    value = !value;
                    PlayToggleSound(value);
                    ev.Use();
                }
            }
            else if (isDraggingThis && ev.type == EventType.MouseDrag && ev.button == 0)
            {
                if (Mathf.Abs(ev.mousePosition.x - toggleDragStartX) > 3f)
                {
                    toggleDragMoved = true;
                }
                if (toggleDragMoved)
                {
                    toggleDragT = Mathf.Clamp01((ev.mousePosition.x - travelLeft) / travelSpan);
                }
                ev.Use();
            }
            else if (isDraggingThis && ev.type == EventType.MouseUp && ev.button == 0)
            {
                bool nextVal = toggleDragMoved ? (toggleDragT >= 0.5f) : !value;
                if (nextVal != value)
                {
                    value = nextVal;
                    PlayToggleSound(value);
                }
                draggingToggleId = null;
                pendingToggleCommitOutside = false;
                isDraggingThis = false;
                ev.Use();
            }

            if (isDraggingThis && toggleDragMoved)
            {
                anim = toggleDragT;
            }
            else if (dt > 0f)
            {
                float goal = value ? 1f : 0f;
                anim = Mathf.MoveTowards(anim, goal, dt * 10f);
            }
            toggleAnims[id] = anim;

            float t = anim * anim * (3f - 2f * anim);
            Color prev = GUI.color;

            GUI.color = Color.Lerp(TrackOffColor, TrackOnColor, t);
            GUI.DrawTexture(switchRect, toggleTrackTex);

            GUI.color = Color.Lerp(BorderOffColor, BorderOnColor, t);
            GUI.DrawTexture(switchRect, toggleBorderTex);

            float knobCenterX = Mathf.Lerp(travelLeft, travelRight, t);
            float knobCenterY = switchRect.y + switchRect.height * 0.5f;
            const float knobDrawSize = 23f;
            GUI.color = Color.Lerp(KnobOffColor, Color.white, t);
            GUI.DrawTexture(
                new Rect(knobCenterX - knobDrawSize * 0.5f, knobCenterY - knobDrawSize * 0.5f, knobDrawSize, knobDrawSize),
                toggleKnobTex);

            GUI.color = prev;
        }

        public float DrawContinuousSlider(Rect area, string sliderId, float value, float min, float max, float snapStep)
        {
            const float padX = 22f;
            float trackLeft = area.x + padX;
            float trackRight = area.xMax - padX;
            float trackWidth = Mathf.Max(40f, trackRight - trackLeft);
            float trackCenterY = area.y + 15f;
            Rect hitRect = new Rect(area.x, area.y, area.width, 30f);

            float result = Mathf.Clamp(value, min, max);
            float dragFrac;
            if (HandleSliderInput(sliderId, hitRect, trackLeft, trackWidth, out dragFrac))
            {
                float raw = Mathf.Lerp(min, max, dragFrac);
                float snapped = snapStep > 0f ? Mathf.Round(raw / snapStep) * snapStep : raw;
                snapped = Mathf.Clamp(snapped, min, max);
                if (Mathf.Abs(snapped - result) > 0.001f)
                {
                    result = snapped;
                    SoundDefOf.DragSlider.PlayOneShotOnCamera();
                }
            }

            float selectedFrac = Mathf.Clamp01((result - min) / Mathf.Max(0.0001f, max - min));
            DrawSliderTrackAndKnob(hitRect, trackLeft, trackRight, trackWidth, trackCenterY, selectedFrac, false, draggingSliderId == sliderId);
            return result;
        }

        public int DrawStepSlider(Rect area, string sliderId, int selectedIdx, string[] tickLabels, bool isOffSelected)
        {
            const float padX = 28f;
            float trackLeft = area.x + padX;
            float trackRight = area.xMax - padX;
            float trackWidth = Mathf.Max(40f, trackRight - trackLeft);
            float trackCenterY = area.y + 15f;
            Rect hitRect = new Rect(area.x, area.y, area.width, 32f);

            int maxIdx = tickLabels.Length - 1;
            int resultIdx = Mathf.Clamp(selectedIdx, 0, maxIdx);
            float dragFrac;
            if (HandleSliderInput(sliderId, hitRect, trackLeft, trackWidth, out dragFrac))
            {
                int idx = Mathf.Clamp(Mathf.RoundToInt(dragFrac * maxIdx), 0, maxIdx);
                if (idx != resultIdx)
                {
                    resultIdx = idx;
                    SoundDefOf.DragSlider.PlayOneShotOnCamera();
                }
            }

            float selectedFrac = maxIdx > 0 ? resultIdx / (float)maxIdx : 0f;
            Color prev = GUI.color;

            DrawSliderTrack(trackLeft, trackWidth, trackCenterY, selectedFrac, isOffSelected);

            // Step ticks & labels
            Text.Font = GameFont.Tiny;
            Text.Anchor = TextAnchor.UpperCenter;
            for (int i = 0; i < tickLabels.Length; i++)
            {
                float f = maxIdx > 0 ? i / (float)maxIdx : 0f;
                float x = Mathf.Lerp(trackLeft, trackRight, f);
                bool passed = !isOffSelected && i <= resultIdx;
                bool isCurrent = i == resultIdx;

                float dotSize = isCurrent ? 10f : 8f;
                GUI.color = passed ? AccentCyan : SliderDotInactiveColor;
                GUI.DrawTexture(new Rect(x - dotSize * 0.5f, trackCenterY - dotSize * 0.5f, dotSize, dotSize), sliderDotTex);

                GUI.color = (isCurrent && !isOffSelected) ? AccentCyan : SliderLabelInactiveColor;
                Widgets.Label(new Rect(x - 32f, trackCenterY + 11f, 64f, 20f), tickLabels[i]);
            }
            Text.Anchor = TextAnchor.UpperLeft;
            Text.Font = GameFont.Small;

            DrawSliderKnob(hitRect, Mathf.Lerp(trackLeft, trackRight, selectedFrac), trackCenterY, isOffSelected, draggingSliderId == sliderId);
            GUI.color = prev;
            return resultIdx;
        }

        private bool HandleSliderInput(string sliderId, Rect hitRect, float trackLeft, float trackWidth, out float frac)
        {
            frac = 0f;
            Event ev = Event.current;
            if (ev == null)
            {
                return false;
            }
            bool isDragging = draggingSliderId == sliderId;
            if ((ev.type == EventType.MouseDown && ev.button == 0 && hitRect.Contains(ev.mousePosition))
                || (isDragging && ev.type == EventType.MouseDrag && ev.button == 0))
            {
                draggingSliderId = sliderId;
                frac = Mathf.Clamp01((ev.mousePosition.x - trackLeft) / trackWidth);
                ev.Use();
                return true;
            }
            if (isDragging && ev.type == EventType.MouseUp && ev.button == 0)
            {
                draggingSliderId = null;
                ev.Use();
            }
            return false;
        }

        private static void DrawSliderTrackAndKnob(
            Rect hitRect,
            float trackLeft,
            float trackRight,
            float trackWidth,
            float trackCenterY,
            float selectedFrac,
            bool muted,
            bool isDragging)
        {
            Color prev = GUI.color;
            DrawSliderTrack(trackLeft, trackWidth, trackCenterY, selectedFrac, muted);
            DrawSliderKnob(hitRect, Mathf.Lerp(trackLeft, trackRight, selectedFrac), trackCenterY, muted, isDragging);
            GUI.color = prev;
        }

        private static void DrawSliderTrack(float trackLeft, float trackWidth, float trackCenterY, float selectedFrac, bool muted)
        {
            const float trackHeight = 6f;
            GUI.color = SliderBgColor;
            GUI.DrawTexture(new Rect(trackLeft, trackCenterY - trackHeight * 0.5f, trackWidth, trackHeight), sliderTrackTex);

            if (selectedFrac > 0.001f && !muted)
            {
                GUI.color = new Color(AccentCyan.r, AccentCyan.g, AccentCyan.b, 0.92f);
                GUI.DrawTexture(
                    new Rect(trackLeft, trackCenterY - trackHeight * 0.5f, Mathf.Max(trackHeight, trackWidth * selectedFrac), trackHeight),
                    sliderTrackTex);
            }
        }

        private static void DrawSliderKnob(Rect hitRect, float knobCenterX, float trackCenterY, bool muted, bool isDragging)
        {
            Event ev = Event.current;
            bool hovered = (ev != null && hitRect.Contains(ev.mousePosition)) || isDragging;
            float knobSize = hovered ? 25f : 23f;
            GUI.color = muted ? KnobOffColor : (hovered ? KnobHoverColor : Color.white);
            GUI.DrawTexture(new Rect(knobCenterX - knobSize * 0.5f, trackCenterY - knobSize * 0.5f, knobSize, knobSize), toggleKnobTex);
        }

        public bool DrawTwoChoiceRow(Rect rowRect, string label, string leftOption, string rightOption, ref bool isLeftSelected)
        {
            float labelW = Mathf.Min(185f, rowRect.width * 0.34f);
            Rect labelRect = new Rect(rowRect.x + 2f, rowRect.y, labelW, rowRect.height);
            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(labelRect, label);
            Text.Anchor = TextAnchor.UpperLeft;

            float buttonsX = labelRect.xMax + 8f;
            float buttonsW = rowRect.xMax - buttonsX - 2f;
            const float gap = 8f;
            float btnW = (buttonsW - gap) * 0.5f;
            Rect leftRect = new Rect(buttonsX, rowRect.y + 1f, btnW, rowRect.height - 2f);
            Rect rightRect = new Rect(leftRect.xMax + gap, rowRect.y + 1f, btnW, rowRect.height - 2f);

            bool changed = false;
            if (DrawChoiceButton(leftRect, leftOption, isLeftSelected) && !isLeftSelected)
            {
                isLeftSelected = true;
                changed = true;
                SoundDefOf.Tick_High.PlayOneShotOnCamera();
            }
            if (DrawChoiceButton(rightRect, rightOption, !isLeftSelected) && isLeftSelected)
            {
                isLeftSelected = false;
                changed = true;
                SoundDefOf.Tick_High.PlayOneShotOnCamera();
            }
            return changed;
        }

        private static bool DrawChoiceButton(Rect rect, string text, bool selected)
        {
            Color prev = GUI.color;
            Color bg = selected
                ? ChoiceActiveBg
                : (Mouse.IsOver(rect) ? ChoiceHoverBg : ChoiceInactiveBg);
            Widgets.DrawBoxSolid(rect, bg);

            GUI.color = selected ? BorderOnColor : BorderOffColor;
            Widgets.DrawBox(rect, 1);

            GUI.color = selected ? Color.white : ChoiceInactiveText;
            Text.Font = GameFont.Tiny;
            Text.Anchor = TextAnchor.MiddleCenter;
            Widgets.Label(rect, text);
            Text.Anchor = TextAnchor.UpperLeft;
            Text.Font = GameFont.Small;
            GUI.color = prev;

            return Widgets.ButtonInvisible(rect);
        }

        private static void PlayToggleSound(bool on)
        {
            if (on)
            {
                SoundDefOf.Checkbox_TurnedOn.PlayOneShotOnCamera();
            }
            else
            {
                SoundDefOf.Checkbox_TurnedOff.PlayOneShotOnCamera();
            }
        }
    }
}
