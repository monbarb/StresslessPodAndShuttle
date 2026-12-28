using HarmonyLib;
using RimWorld;
using Verse;

namespace LaunchScheduler
{
    /// <summary>
    /// Vanilla ShuttleCanLandHere rejects cells containing hidden conduits, buried pipes,
    /// or standable floor pads (such as Shuttle Dock), causing returning shuttles to bounce
    /// away from a formed shuttle landing beacon pad.
    /// Scoped strictly to footprints inside a formed beacon pad so non-pad landings and
    /// third-party ShuttleCanLandHere restrictions remain untouched.
    /// </summary>
    [HarmonyPatch(typeof(RoyalTitlePermitWorker_CallShuttle), "ShuttleCanLandHere")]
    public static class ShuttleCanLandHerePatch
    {
        [HarmonyPostfix]
        public static void Postfix(
            LocalTargetInfo target,
            Map map,
            ThingDef shuttleDef,
            Rot4? rot,
            ref AcceptanceReport __result)
        {
            if (__result.Accepted || map == null || !target.IsValid || !target.Cell.InBounds(map))
            {
                return;
            }
            LandingMarkerMapComponent markerComp = map.GetComponent<LandingMarkerMapComponent>();
            if (markerComp == null || markerComp.MarkerCount <= 0)
            {
                return;
            }
            ThingDef def = shuttleDef ?? ThingDefOf.Shuttle;
            IntVec2 size = def != null ? def.size : new IntVec2(5, 3);
            Rot4 useRot = rot.HasValue ? rot.Value : (def != null ? def.defaultPlacingRot : Rot4.East);
            if (!markerComp.IsFootprintInsideAnyPad(target.Cell, size, useRot))
            {
                return;
            }
            if (markerComp.CanLandCraftAt(target.Cell, size, useRot, null))
            {
                __result = AcceptanceReport.WasAccepted;
            }
        }
    }
}
