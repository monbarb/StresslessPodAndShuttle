using System.Collections.Generic;
using RimWorld.Planet;
using Verse;

namespace LaunchScheduler
{
    public class ScheduledLaunch : IExposable
    {
        public const int CountdownDurationTicks = 60;

        public PlanetTile destinationTile = PlanetTile.Invalid;
        public TransportersArrivalAction arrivalAction;
        public PlanetTile originTile = PlanetTile.Invalid;
        public string destinationLabel;
        public int scheduledTick;
        public int timeoutBaseTick = -1;
        public int launchCountdownStartTick = -1;

        /// <summary>Legacy policy value kept in Scribe for save-data backwards compatibility.</summary>
        public const int DownedWait = 0, DownedCarryIn = 1, DownedCancel = 2;
        public int downedPolicy = DownedCarryIn;

        /// <summary>Pawns that belong to this launch (populated when the schedule first ticks).</summary>
        public List<Pawn> plannedPawns;

        // Return-to-base landing marker reservation (value types only — no Map reference stored).
        public bool useReturnMarker;
        public IntVec3 reservedMarkerCell = IntVec3.Invalid;
        public IntVec3 reservedLandingCenter = IntVec3.Invalid;
        public IntVec2 reservedCraftSize = IntVec2.One;
        public Rot4 reservedCraftRot = Rot4.East;

        [System.NonSerialized]
        public int lastProcessedTick = -1;

        [System.NonSerialized]
        public int lastKeeperTick = -1;

        [System.NonSerialized]
        public bool keeperHold;

        [System.NonSerialized]
        public float visualElapsedTicks = 0f;

        [System.NonSerialized]
        public bool timeoutDialogOpen;

        public void ExposeData()
        {
            Scribe_Values.Look(ref destinationTile, "destinationTile", PlanetTile.Invalid);
            Scribe_Deep.Look(ref arrivalAction, "arrivalAction");
            Scribe_Values.Look(ref originTile, "originTile", PlanetTile.Invalid);
            Scribe_Values.Look(ref destinationLabel, "destinationLabel");
            Scribe_Values.Look(ref scheduledTick, "scheduledTick", 0);
            Scribe_Values.Look(ref timeoutBaseTick, "timeoutBaseTick", -1);
            Scribe_Values.Look(ref launchCountdownStartTick, "launchCountdownStartTick", -1);
            Scribe_Values.Look(ref downedPolicy, "downedPolicy", DownedCarryIn);
            Scribe_Collections.Look(ref plannedPawns, "plannedPawns", LookMode.Reference);
            Scribe_Values.Look(ref useReturnMarker, "useReturnMarker", false);
            Scribe_Values.Look(ref reservedMarkerCell, "reservedMarkerCell", IntVec3.Invalid);
            Scribe_Values.Look(ref reservedLandingCenter, "reservedLandingCenter", IntVec3.Invalid);
            Scribe_Values.Look(ref reservedCraftSize, "reservedCraftSize", IntVec2.One);
            Scribe_Values.Look(ref reservedCraftRot, "reservedCraftRot", Rot4.East);
            if (Scribe.mode == LoadSaveMode.PostLoadInit && plannedPawns != null)
            {
                plannedPawns.RemoveAll(p => p == null);
            }
        }
    }
}
