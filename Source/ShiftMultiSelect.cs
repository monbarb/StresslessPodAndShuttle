using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace LaunchScheduler
{
    /// <summary>
    /// Allows holding Shift while toggling/adjusting an item row in Dialog_LoadTransporters
    /// to select or clear the whole range between the previously interacted row and the current row.
    /// Controlled by LaunchSchedulerSettings.enableShiftMultiSelect (on by default).
    /// </summary>
    [HarmonyPatch(typeof(TransferableOneWayWidget), "DoRow")]
    public static class ShiftMultiSelectPatch
    {
        private static readonly FieldInfo SectionsField =
            AccessTools.Field(typeof(TransferableOneWayWidget), "sections");

        private static readonly Action<Dialog_LoadTransporters> CountChangedDelegate =
            CreateCountChangedDelegate();

        private static FieldInfo cachedSectionTransferablesField;

        private static TransferableOneWayWidget lastWidget;
        // Field name retained for test reflection compatibility (Tests/LSDemoTest.cs).
        private static TransferableOneWay lastTrad;

        private static Action<Dialog_LoadTransporters> CreateCountChangedDelegate()
        {
            MethodInfo mi = AccessTools.Method(typeof(Dialog_LoadTransporters), "CountToTransferChanged");
            if (mi == null)
            {
                return null;
            }
            try
            {
                return (Action<Dialog_LoadTransporters>)Delegate.CreateDelegate(typeof(Action<Dialog_LoadTransporters>), mi);
            }
            catch
            {
                return dialog => mi.Invoke(dialog, null);
            }
        }

        public static void ClearCache()
        {
            lastWidget = null;
            lastTrad = null;
        }

        public struct RowState
        {
            public bool active;
            public int beforeCount;
            public bool shiftHeld;
            public Dialog_LoadTransporters dialog;
        }

        [HarmonyPrefix]
        public static void Prefix(TransferableOneWayWidget __instance, TransferableOneWay trad, out RowState __state)
        {
            __state = default(RowState);
            if (trad == null || __instance == null)
            {
                return;
            }
            if (LaunchSchedulerModEntry.Settings != null && !LaunchSchedulerModEntry.Settings.enableShiftMultiSelect)
            {
                return;
            }

            // O(1) active-window check avoids scanning open windows on Trade/Caravan dialogs and prevents stacked-window mismatches.
            Dialog_LoadTransporters dialog = Find.WindowStack != null
                ? Find.WindowStack.currentlyDrawnWindow as Dialog_LoadTransporters
                : null;
            if (dialog == null)
            {
                return;
            }

            __state.active = true;
            __state.beforeCount = trad.CountToTransfer;
            __state.shiftHeld = IsModifierHeld(Event.current);
            __state.dialog = dialog;
        }

        private static bool IsModifierHeld(Event ev)
        {
            if (ev == null)
            {
                return false;
            }
            MultiSelectKey key = LaunchSchedulerModEntry.Settings != null
                ? LaunchSchedulerModEntry.Settings.multiSelectKey
                : MultiSelectKey.Shift;
            switch (key)
            {
                case MultiSelectKey.Ctrl: return ev.control;
                case MultiSelectKey.Alt: return ev.alt;
                default: return ev.shift;
            }
        }

        [HarmonyPostfix]
        public static void Postfix(TransferableOneWayWidget __instance, TransferableOneWay trad, RowState __state)
        {
            if (!__state.active || trad == null)
            {
                return;
            }
            int afterCount = trad.CountToTransfer;
            if (afterCount == __state.beforeCount)
            {
                return;
            }

            if (__state.shiftHeld && lastWidget == __instance && lastTrad != null && lastTrad != trad)
            {
                bool selectOn = afterCount > __state.beforeCount;
                int applied = ApplyRange(__instance, lastTrad, trad, selectOn);
                if (applied > 0)
                {
                    if (CountChangedDelegate != null)
                    {
                        CountChangedDelegate(__state.dialog);
                    }
                    SoundDefOf.Tick_High.PlayOneShotOnCamera();
                }
            }

            lastWidget = __instance;
            lastTrad = trad;
        }

        private static int ApplyRange(TransferableOneWayWidget widget, TransferableOneWay from, TransferableOneWay to, bool selectOn)
        {
            List<TransferableOneWay> ordered = CollectCachedTransferables(widget);
            if (ordered == null || ordered.Count == 0)
            {
                return 0;
            }
            int a = ordered.IndexOf(from);
            int b = ordered.IndexOf(to);
            if (a < 0 || b < 0)
            {
                return 0;
            }
            if (a > b)
            {
                int tmp = a;
                a = b;
                b = tmp;
            }

            int changed = 0;
            for (int i = a; i <= b; i++)
            {
                TransferableOneWay t = ordered[i];
                if (t == null || !t.Interactive || t == to)
                {
                    continue;
                }
                int target = selectOn ? t.GetMaximumToTransfer() : t.GetMinimumToTransfer();
                if (t.CountToTransfer != target)
                {
                    t.AdjustTo(target);
                    changed++;
                }
            }
            return changed;
        }

        private static List<TransferableOneWay> CollectCachedTransferables(TransferableOneWayWidget widget)
        {
            if (SectionsField == null)
            {
                return null;
            }
            IList sections = SectionsField.GetValue(widget) as IList;
            if (sections == null)
            {
                return null;
            }

            List<TransferableOneWay> result = new List<TransferableOneWay>();
            for (int s = 0; s < sections.Count; s++)
            {
                object sec = sections[s];
                if (sec == null)
                {
                    continue;
                }
                if (cachedSectionTransferablesField == null)
                {
                    cachedSectionTransferablesField = AccessTools.Field(sec.GetType(), "cachedTransferables");
                }
                if (cachedSectionTransferablesField == null)
                {
                    continue;
                }
                List<TransferableOneWay> list = cachedSectionTransferablesField.GetValue(sec) as List<TransferableOneWay>;
                if (list == null)
                {
                    continue;
                }
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i] != null)
                    {
                        result.Add(list[i]);
                    }
                }
            }
            return result;
        }
    }
}
