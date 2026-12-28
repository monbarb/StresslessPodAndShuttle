using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace LaunchScheduler
{
    [StaticConstructorOnStartup]
    public static class LaunchSchedulerMod
    {
        public static readonly Texture2D ScheduleLaunchTex =
            ContentFinder<Texture2D>.Get("UI/Commands/ScheduleLaunch");

        public static readonly Texture2D CancelScheduleTex =
            ContentFinder<Texture2D>.Get("UI/Commands/CancelSchedule");

        public static readonly Texture2D ReturnToBaseTex =
            ContentFinder<Texture2D>.Get("UI/Commands/ReturnToBase", false) ?? ScheduleLaunchTex;

        public static readonly Texture2D ReturnToBaseCaravanTex =
            ContentFinder<Texture2D>.Get("UI/Commands/ReturnToBaseCaravan", false) ?? ReturnToBaseTex;

        public static readonly Texture2D AutoUnloadTex =
            ContentFinder<Texture2D>.Get("UI/Commands/AutoUnload", false) ?? ScheduleLaunchTex;

        public static readonly Texture2D QuickScheduleClockTex =
            ContentFinder<Texture2D>.Get("UI/Commands/QuickScheduleClock", false) ?? ScheduleLaunchTex;

        static LaunchSchedulerMod()
        {
            Harmony harmony = new Harmony("barbedwire.launchscheduler");
            harmony.PatchAll(Assembly.GetExecutingAssembly());
            Log.Message("[LaunchScheduler] Initialized.");
        }

        /// <summary>
        /// Clears all static runtime caches across the mod on new game or save load so state
        /// from a previous session never leaks across saves (e.g. reused thingIDNumbers or old World refs).
        /// </summary>
        public static void ClearAllRuntimeCaches()
        {
            LoadDialogPatches.ClearRuntimeState();
            PlannedTransporterHolder.ResetThreadState();
            WorldPrewarmHelper.ResetForWorldChange();
            LaunchViewKeeper.Reset();
            ShuttleInstantUnloadPatch.ClearRuntimeCaches();
            ShiftMultiSelectPatch.ClearCache();
            AutoLaunchCountdownOverlay.ClearCaches();
        }
    }
}
