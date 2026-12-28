using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace LaunchScheduler
{
    public static class ScheduleDialogContext
    {
        public static bool NextDialogIsScheduled;
        public static PlanetTile NextReturnBaseTile = PlanetTile.Invalid;

        public static void OpenScheduledDialog(Map map, List<CompTransporter> group)
        {
            if (map == null || group == null || group.Count == 0)
            {
                return;
            }
            NextDialogIsScheduled = true;
            NextReturnBaseTile = PlanetTile.Invalid;
            try
            {
                Find.WindowStack.Add(new Dialog_LoadTransporters(map, group));
            }
            finally
            {
                NextDialogIsScheduled = false;
            }
        }

        public static void OpenReturnBaseDialog(Map map, List<CompTransporter> group, PlanetTile baseTile)
        {
            if (map == null || group == null || group.Count == 0 || !baseTile.Valid)
            {
                return;
            }
            NextDialogIsScheduled = false;
            NextReturnBaseTile = baseTile;
            try
            {
                Find.WindowStack.Add(new Dialog_LoadTransporters(map, group));
            }
            finally
            {
                NextReturnBaseTile = PlanetTile.Invalid;
            }
        }

        public static void Reset()
        {
            NextDialogIsScheduled = false;
            NextReturnBaseTile = PlanetTile.Invalid;
        }
    }

    public class Command_ScheduleLoad : Command_LoadToTransporter
    {
        public override bool GroupsWith(Gizmo other)
        {
            Command_ScheduleLoad otherSched = other as Command_ScheduleLoad;
            if (otherSched == null)
            {
                return false;
            }
            if (transComp == null || otherSched.transComp == null)
            {
                return base.GroupsWith(other);
            }
            // Non-groupable transporters (such as Odyssey shuttles) must never merge into one loading dialog.
            if (!transComp.Groupable || !otherSched.transComp.Groupable)
            {
                return false;
            }
            return transComp.Map == otherSched.transComp.Map
                && (transComp.Shuttle != null) == (otherSched.transComp.Shuttle != null);
        }

        public override bool InheritInteractionsFrom(Gizmo other)
        {
            // Selected pods (even non-adjacent ones) are collected directly in ProcessInput.
            return true;
        }

        public override void ProcessInput(Event ev)
        {
            if (transComp == null || transComp.Map == null)
            {
                return;
            }

            Map map = transComp.Map;
            List<CompTransporter> group = new List<CompTransporter>();
            string disableReason = null;

            if (!transComp.Groupable)
            {
                if (!transComp.LoadingInProgressOrReadyToLaunch && LaunchValidationUtility.CanScheduleLoad(transComp, out disableReason))
                {
                    group.Add(transComp);
                }
            }
            else
            {
                bool wantShuttle = transComp.Shuttle != null;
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
                        || (ct.Shuttle != null) != wantShuttle)
                    {
                        continue;
                    }
                    if (!LaunchValidationUtility.CanScheduleLoad(ct, out disableReason))
                    {
                        continue;
                    }
                    if (!group.Contains(ct))
                    {
                        group.Add(ct);
                    }
                }
            }

            if (group.Count == 0)
            {
                if (!transComp.LoadingInProgressOrReadyToLaunch && LaunchValidationUtility.CanScheduleLoad(transComp, out disableReason))
                {
                    group.Add(transComp);
                }
                else
                {
                    if (!string.IsNullOrEmpty(disableReason))
                    {
                        Messages.Message(disableReason, new LookTargets(transComp.parent), MessageTypeDefOf.RejectInput, historical: false);
                    }
                    return;
                }
            }

            SoundDefOf.Tick_Tiny.PlayOneShotOnCamera();
            ScheduleDialogContext.OpenScheduledDialog(map, group);
        }
    }
}
