using System.Collections.Generic;
using RimWorld;
using Verse;

namespace LaunchScheduler
{
    /// <summary>
    /// Manages cyan shuttle landing beacons (4 corners forming a rectangle with minimum interior 5x5).
    /// Landing pads are prioritized internally in completion order (FIFO) and cached to avoid per-frame
    /// recomputation. Preserves exact class name and Scribe keys for save compatibility.
    /// </summary>
    public class LandingMarkerMapComponent : MapComponent
    {
        public const int MinShortSide = LandingPadGeometry.MinShortSide;
        public const int MinLongSide = LandingPadGeometry.MinLongSide;
        public const int MaxSide = LandingPadGeometry.MaxSide;

        private const int AreaCacheTtlTicks = 30;

        public struct LandingPadArea
        {
            public CellRect rect; // interior landing zone (excludes the 4 corner beacons)
            public IntVec3 cornerSW;
            public IntVec3 cornerNW;
            public IntVec3 cornerSE;
            public IntVec3 cornerNE;
            public int completionOrder;
        }

        private List<IntVec3> markerCells = new List<IntVec3>();
        private HashSet<IntVec3> autoUnloadCells = new HashSet<IntVec3>();

        private List<IntVec3> cachedActiveCells = new List<IntVec3>();
        private List<LandingPadArea> cachedAreas = new List<LandingPadArea>();
        private int cachedAreasTick = -9999;
        private bool cacheDirty = true;

        public int MarkerCount
        {
            get { return GetLandingAreas().Count; }
        }

        public LandingMarkerMapComponent(Map map) : base(map)
        {
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Collections.Look(ref markerCells, "markerCells", LookMode.Value);
            Scribe_Collections.Look(ref autoUnloadCells, "autoUnloadCells", LookMode.Value);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (markerCells == null)
                {
                    markerCells = new List<IntVec3>();
                }
                if (autoUnloadCells == null)
                {
                    autoUnloadCells = new HashSet<IntVec3>();
                }
                InvalidateCache();
            }
        }

        public void InvalidateCache()
        {
            cacheDirty = true;
            cachedAreasTick = -9999;
        }

        public void Register(IntVec3 cell, bool defaultAutoUnload = false)
        {
            if (markerCells == null)
            {
                markerCells = new List<IntVec3>();
            }
            bool isNew = !markerCells.Contains(cell);
            if (isNew)
            {
                markerCells.Add(cell);
            }
            if (defaultAutoUnload && isNew)
            {
                if (autoUnloadCells == null)
                {
                    autoUnloadCells = new HashSet<IntVec3>();
                }
                autoUnloadCells.Add(cell);
            }
            InvalidateCache();
        }

        public void Unregister(IntVec3 cell)
        {
            if (markerCells != null)
            {
                markerCells.Remove(cell);
            }
            if (autoUnloadCells != null)
            {
                autoUnloadCells.Remove(cell);
            }
            InvalidateCache();
        }

        /// <summary>
        /// Notifies all spawned landing beacons on this map to immediately refresh their red/blue
        /// reserved visual state (called when reservations are created or released).
        /// </summary>
        public void NotifyReservationsChanged()
        {
            if (map == null || markerCells == null)
            {
                return;
            }
            for (int i = 0; i < markerCells.Count; i++)
            {
                IntVec3 c = markerCells[i];
                if (!c.InBounds(map))
                {
                    continue;
                }
                List<Thing> things = c.GetThingList(map);
                for (int j = 0; j < things.Count; j++)
                {
                    Building_LandingMarker bm = things[j] as Building_LandingMarker;
                    if (bm != null && bm.Spawned)
                    {
                        bm.RefreshReservedState(force: false);
                    }
                }
            }
        }

        private bool IsAnyPadCornerAutoUnload(LandingPadArea area)
        {
            return autoUnloadCells.Contains(area.cornerSW)
                || autoUnloadCells.Contains(area.cornerNW)
                || autoUnloadCells.Contains(area.cornerSE)
                || autoUnloadCells.Contains(area.cornerNE);
        }

        public bool IsPadOrBeaconAutoUnload(IntVec3 cell)
        {
            if (autoUnloadCells == null || autoUnloadCells.Count == 0)
            {
                return false;
            }
            if (autoUnloadCells.Contains(cell))
            {
                return true;
            }
            List<LandingPadArea> areas = GetLandingAreas();
            for (int i = 0; i < areas.Count; i++)
            {
                LandingPadArea a = areas[i];
                if (LandingPadGeometry.PadContainsCorner(a, cell) && IsAnyPadCornerAutoUnload(a))
                {
                    return true;
                }
            }
            return false;
        }

        public void SetPadOrBeaconAutoUnload(IntVec3 cell, bool enabled)
        {
            if (autoUnloadCells == null)
            {
                autoUnloadCells = new HashSet<IntVec3>();
            }
            List<LandingPadArea> areas = GetLandingAreasForBeacon(cell);
            if (areas.Count == 0)
            {
                if (enabled)
                {
                    autoUnloadCells.Add(cell);
                }
                else
                {
                    autoUnloadCells.Remove(cell);
                }
                return;
            }
            for (int i = 0; i < areas.Count; i++)
            {
                LandingPadArea a = areas[i];
                if (enabled)
                {
                    autoUnloadCells.Add(a.cornerSW);
                    autoUnloadCells.Add(a.cornerNW);
                    autoUnloadCells.Add(a.cornerSE);
                    autoUnloadCells.Add(a.cornerNE);
                }
                else
                {
                    autoUnloadCells.Remove(a.cornerSW);
                    autoUnloadCells.Remove(a.cornerNW);
                    autoUnloadCells.Remove(a.cornerSE);
                    autoUnloadCells.Remove(a.cornerNE);
                }
            }
        }

        public bool ShouldAutoUnloadAt(IntVec3 craftCenter, IntVec2 craftSize, Rot4 craftRot)
        {
            if (autoUnloadCells == null || autoUnloadCells.Count == 0)
            {
                return false;
            }
            CellRect craftRect = GenAdj.OccupiedRect(craftCenter, craftRot, craftSize);
            List<LandingPadArea> areas = GetLandingAreas();
            for (int i = 0; i < areas.Count; i++)
            {
                LandingPadArea a = areas[i];
                if (a.rect.Overlaps(craftRect) && IsAnyPadCornerAutoUnload(a))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Returns true if the given landing footprint lies completely inside at least one active
        /// 4-beacon landing pad on this map.
        /// </summary>
        public bool IsFootprintInsideAnyPad(IntVec3 center, IntVec2 craftSize, Rot4 rot)
        {
            List<LandingPadArea> areas = GetLandingAreas();
            if (areas.Count == 0)
            {
                return false;
            }
            CellRect craftRect = GenAdj.OccupiedRect(center, rot, craftSize);
            for (int i = 0; i < areas.Count; i++)
            {
                if (LandingPadResolver.IsRectInsidePad(craftRect, areas[i].rect))
                {
                    return true;
                }
            }
            return false;
        }

        private void EnsureCacheFresh()
        {
            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            if (!cacheDirty && now >= cachedAreasTick && now - cachedAreasTick < AreaCacheTtlTicks)
            {
                return;
            }
            cacheDirty = false;
            cachedAreasTick = now;

            cachedActiveCells.Clear();
            if (map != null && markerCells != null)
            {
                // Single pass: prune invalid beacons (and stale autoUnloadCells) while collecting powered ones.
                for (int i = markerCells.Count - 1; i >= 0; i--)
                {
                    IntVec3 c = markerCells[i];
                    Building_LandingMarker bm = FindMarkerAt(c);
                    if (bm == null)
                    {
                        markerCells.RemoveAt(i);
                        if (autoUnloadCells != null)
                        {
                            autoUnloadCells.Remove(c);
                        }
                    }
                }

                for (int i = 0; i < markerCells.Count; i++)
                {
                    IntVec3 c = markerCells[i];
                    Building_LandingMarker bm = FindMarkerAt(c);
                    if (bm == null)
                    {
                        continue;
                    }
                    CompPowerTrader power = bm.GetComp<CompPowerTrader>();
                    if (power == null || power.PowerOn)
                    {
                        cachedActiveCells.Add(c);
                    }
                }
            }

            cachedAreas = LandingPadGeometry.ComputeAreasFromCells(cachedActiveCells);
        }

        private Building_LandingMarker FindMarkerAt(IntVec3 c)
        {
            if (map == null || !c.InBounds(map))
            {
                return null;
            }
            List<Thing> things = c.GetThingList(map);
            for (int i = 0; i < things.Count; i++)
            {
                Building_LandingMarker bm = things[i] as Building_LandingMarker;
                if (bm != null)
                {
                    return bm;
                }
            }
            return null;
        }

        public List<IntVec3> GetActiveMarkerCellsReadOnly()
        {
            EnsureCacheFresh();
            return cachedActiveCells;
        }

        public static bool IsValidInteriorSize(int width, int height)
        {
            return LandingPadGeometry.IsValidInteriorSize(width, height);
        }

        public static void DrawLinkLinesFrom(IntVec3 origin, Map map)
        {
            LandingPadGeometry.DrawLinkLinesFrom(origin, map);
        }

        public List<CellRect> GetPreviewAreasIfPlacedAt(IntVec3 cell)
        {
            List<CellRect> rects = new List<CellRect>();
            List<IntVec3> active = GetActiveMarkerCellsReadOnly();
            List<IntVec3> sim = new List<IntVec3>(active.Count + 1);
            for (int i = 0; i < active.Count; i++)
            {
                sim.Add(active[i]);
            }
            if (!sim.Contains(cell))
            {
                sim.Add(cell);
            }
            List<LandingPadArea> areas = LandingPadGeometry.ComputeAreasFromCells(sim);
            for (int i = 0; i < areas.Count; i++)
            {
                if (LandingPadGeometry.PadContainsCorner(areas[i], cell))
                {
                    rects.Add(areas[i].rect);
                }
            }
            return rects;
        }

        public List<LandingPadArea> GetLandingAreasForBeacon(IntVec3 cell)
        {
            List<LandingPadArea> all = GetLandingAreas();
            List<LandingPadArea> result = new List<LandingPadArea>();
            for (int i = 0; i < all.Count; i++)
            {
                if (LandingPadGeometry.PadContainsCorner(all[i], cell))
                {
                    result.Add(all[i]);
                }
            }
            return result;
        }

        /// <summary>
        /// Returns all valid 4-corner landing pads formed by powered beacons on this map,
        /// sorted internally by completion order (earliest completed pad first).
        /// </summary>
        public List<LandingPadArea> GetLandingAreas()
        {
            EnsureCacheFresh();
            return cachedAreas;
        }

        public bool CanLandCraftAt(
            IntVec3 center,
            IntVec2 craftSize,
            Rot4 rot,
            List<CellRect> reservedRects,
            bool ignoreParkedShuttles = false)
        {
            return LandingPadResolver.CanLandCraftAt(map, center, craftSize, rot, reservedRects, ignoreParkedShuttles);
        }

        public int CountPackableSlots(CellRect pad, IntVec2 craftSize, Rot4 preferredRot, bool ignoreParkedShuttles = true)
        {
            return LandingPadResolver.CountPackableSlots(map, pad, craftSize, preferredRot, ignoreParkedShuttles);
        }

        public bool TryResolveLandingCell(
            IntVec2 craftSize,
            Rot4 rot,
            List<CellRect> reservedRects,
            out IntVec3 chosenMarkerCell,
            out IntVec3 chosenCenterCell,
            out Rot4 chosenRot,
            out int markerNumber,
            out bool usedFallback)
        {
            return LandingPadResolver.TryResolveLandingCell(
                map,
                GetLandingAreas(),
                craftSize,
                rot,
                reservedRects,
                out chosenMarkerCell,
                out chosenCenterCell,
                out chosenRot,
                out markerNumber,
                out usedFallback);
        }

        public bool TryFindSafeOpenSpot(
            IntVec2 craftSize,
            Rot4 rot,
            List<CellRect> reservedRects,
            out IntVec3 chosenCenter)
        {
            return LandingPadResolver.TryFindSafeOpenSpot(map, craftSize, rot, reservedRects, out chosenCenter);
        }
    }
}
