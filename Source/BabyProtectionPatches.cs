using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace LaunchScheduler
{
    /// <summary>
    /// Prevents Biotech childcare/feeding jobs and baby crying/giggling fits from pulling babies
    /// back out of scheduled transport pods while other pods in the group are still loading,
    /// while preserving a malnutrition safety valve against starvation.
    /// </summary>
    [HarmonyPatch]
    public static class BabyProtectionPatches
    {
        private const float CriticalMalnutritionSeverity = 0.4f;

        private static readonly FieldInfo MentalStatePawnField =
            AccessTools.Field(typeof(MentalStateHandler), "pawn");

        private static bool IsCriticallyStarving(Pawn pawn)
        {
            if (pawn == null || pawn.health == null || pawn.health.hediffSet == null)
            {
                return false;
            }
            Hediff mal = pawn.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Malnutrition);
            return mal != null && mal.Severity >= CriticalMalnutritionSeverity;
        }

        [HarmonyPatch(typeof(ChildcareUtility), "CanHaulBaby")]
        [HarmonyPrefix]
        public static bool ChildcareUtility_CanHaulBaby_Prefix(
            Pawn baby,
            out ChildcareUtility.BreastfeedFailReason? reason,
            ref bool __result)
        {
            reason = null;
            LaunchScheduleManager mgr = LaunchScheduleManager.Current;
            if (mgr != null && baby != null && mgr.IsInScheduledPod(baby) && !IsCriticallyStarving(baby))
            {
                __result = false;
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(ChildcareUtility), "CanFeedBaby")]
        [HarmonyPrefix]
        public static bool ChildcareUtility_CanFeedBaby_Prefix(
            Pawn baby,
            out ChildcareUtility.BreastfeedFailReason? reason,
            ref bool __result)
        {
            reason = null;
            LaunchScheduleManager mgr = LaunchScheduleManager.Current;
            if (mgr != null && baby != null && mgr.IsInScheduledPod(baby) && !IsCriticallyStarving(baby))
            {
                __result = false;
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(MentalStateHandler), "TryStartMentalState")]
        [HarmonyPrefix]
        public static bool MentalStateHandler_TryStartMentalState_Prefix(MentalStateHandler __instance, ref bool __result)
        {
            Pawn pawn = (__instance != null && MentalStatePawnField != null)
                ? MentalStatePawnField.GetValue(__instance) as Pawn
                : null;
            if (pawn == null || pawn.Spawned || !pawn.DevelopmentalStage.Baby())
            {
                return true;
            }
            LaunchScheduleManager mgr = LaunchScheduleManager.Current;
            if (mgr != null && mgr.IsInScheduledPod(pawn))
            {
                __result = false;
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(ChildcareUtility), "SafePlaceForBaby")]
        [HarmonyPrefix]
        public static bool ChildcareUtility_SafePlaceForBaby_Prefix(Pawn baby, ref LocalTargetInfo __result)
        {
            LaunchScheduleManager mgr = LaunchScheduleManager.Current;
            if (mgr != null && baby != null && (mgr.IsInScheduledPod(baby) || mgr.IsPlannedForScheduledLaunch(baby)))
            {
                __result = LocalTargetInfo.Invalid;
                return false;
            }
            return true;
        }
    }
}
