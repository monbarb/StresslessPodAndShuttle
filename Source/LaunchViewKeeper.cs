using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LaunchScheduler
{
    /// <summary>
    /// Prevents vanilla CompLaunchable.TryLaunch from yanking the camera back to the launch map
    /// (Current.Game.CurrentMap = origin / CameraJumper.TryHideWorld) during automated launches.
    /// Manual launches from home maps remain untouched.
    /// </summary>
    public static class LaunchViewKeeper
    {
        private static int suppressDepth;

        public static void Reset()
        {
            suppressDepth = 0;
        }

        public static void LaunchKeepingView(CompLaunchable launchable, PlanetTile destinationTile, TransportersArrivalAction arrivalAction)
        {
            bool keep = LaunchSchedulerModEntry.Settings == null || LaunchSchedulerModEntry.Settings.keepViewOnAutoLaunch;
            if (keep)
            {
                BeginSuppressView();
            }
            try
            {
                launchable.TryLaunch(destinationTile, arrivalAction);
            }
            finally
            {
                if (keep)
                {
                    EndSuppressView();
                }
            }
        }

        public static void BeginSuppressView()
        {
            suppressDepth++;
        }

        public static void EndSuppressView()
        {
            if (suppressDepth > 0)
            {
                suppressDepth--;
            }
        }

        public static bool Suppressing
        {
            get { return suppressDepth > 0; }
        }

        [HarmonyPatch(typeof(Game), "CurrentMap", MethodType.Setter)]
        public static class CurrentMapSetterPatch
        {
            private static bool Prefix()
            {
                return suppressDepth <= 0;
            }
        }

        [HarmonyPatch(typeof(CameraJumper), "TryHideWorld")]
        public static class TryHideWorldPatch
        {
            private static bool Prefix()
            {
                return suppressDepth <= 0;
            }
        }
    }

    /// <summary>
    /// Suppresses forced camera switches when launching from non-home (away/expedition) maps
    /// while still playing the normal liftoff animation.
    /// </summary>
    public static class LeaveEmptyMapInstantly
    {
        [HarmonyPatch(typeof(CompLaunchable), "TryLaunch", new[] { typeof(PlanetTile), typeof(TransportersArrivalAction) })]
        public static class TryLaunchPatch
        {
            private static void Prefix(CompLaunchable __instance, out bool __state)
            {
                __state = false;
                if (LaunchSchedulerModEntry.Settings != null && !LaunchSchedulerModEntry.Settings.skipLeavingAnimationWhenEmpty)
                {
                    return;
                }
                if (__instance == null || __instance.parent == null || !__instance.parent.Spawned)
                {
                    return;
                }
                Map map = __instance.parent.Map;
                if (map == null || map.IsPlayerHome)
                {
                    return;
                }
                __state = true;
                LaunchViewKeeper.BeginSuppressView();
            }

            private static void Postfix(bool __state)
            {
                if (__state)
                {
                    LaunchViewKeeper.EndSuppressView();
                }
            }
        }
    }

    /// <summary>
    /// Controls automatic camera jumps when player shuttles or transport pods land:
    /// - Home map (IsPlayerHome): jump only if keepViewOnHomeArrival is OFF (default ON = keep view).
    /// - Away map (!IsPlayerHome): jump unless keepViewOnAwayArrival is ON (default OFF = jump to arrival).
    /// </summary>
    public static class ArrivalCameraFocus
    {
        private static void HandleArrivalCamera(Map map, IntVec3 near)
        {
            if (Current.ProgramState != ProgramState.Playing
                || LaunchViewKeeper.Suppressing
                || map == null
                || !Find.Maps.Contains(map))
            {
                return;
            }

            if (map.IsPlayerHome)
            {
                bool keepHome = LaunchSchedulerModEntry.Settings == null
                    || LaunchSchedulerModEntry.Settings.keepViewOnHomeArrival;
                if (keepHome)
                {
                    return;
                }
            }
            else
            {
                bool keepAway = LaunchSchedulerModEntry.Settings != null
                    && LaunchSchedulerModEntry.Settings.keepViewOnAwayArrival;
                if (keepAway)
                {
                    return;
                }
            }

            if (Find.CurrentMap == map && !WorldRendererUtility.WorldRendered)
            {
                return;
            }
            IntVec3 cell = (near.IsValid && near.InBounds(map)) ? near : map.Center;
            CameraJumper.TryJump(new GlobalTargetInfo(cell, map), CameraJumper.MovementMode.Cut);
        }

        [HarmonyPatch(typeof(TransportersArrivalActionUtility), "DropShuttle")]
        public static class DropShuttleArrivalFocusPatch
        {
            [HarmonyPostfix]
            public static void Postfix(Map map, IntVec3 near, Faction faction)
            {
                if (faction != null && faction != Faction.OfPlayer)
                {
                    return;
                }
                HandleArrivalCamera(map, near);
            }
        }

        [HarmonyPatch(typeof(TransportersArrivalActionUtility), "DropTravellingDropPods")]
        public static class DropPodsArrivalFocusPatch
        {
            [HarmonyPostfix]
            public static void Postfix(IntVec3 near, Map map)
            {
                HandleArrivalCamera(map, near);
            }
        }
    }
}
