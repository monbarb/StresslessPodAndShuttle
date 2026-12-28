using System.Collections.Generic;
using RimWorld;
using Verse;

namespace LaunchScheduler
{
    /// <summary>
    /// Landing footprint validation, 2D shuttle packing inside beacon pads, and open-spot fallback search.
    /// </summary>
    public static class LandingPadResolver
    {
        private const float PadFallbackSearchRadius = 12f;
        private const float OpenSpotSearchRadius = 30f;
        private const int RandomDropSpotAttempts = 60;

        public static Rot4[] GetOrientationOrder(Rot4 preferredRot, IntVec2 craftSize)
        {
            if (craftSize.x == craftSize.z)
            {
                return new[] { preferredRot };
            }
            Rot4 altRot;
            if (LaunchSchedulerModEntry.Settings != null)
            {
                altRot = preferredRot.IsHorizontal
                    ? LaunchSchedulerModEntry.Settings.PreferredVerticalRot
                    : LaunchSchedulerModEntry.Settings.PreferredHorizontalRot;
            }
            else
            {
                altRot = preferredRot.IsHorizontal ? Rot4.North : Rot4.East;
            }
            return new[] { preferredRot, altRot };
        }

        public static bool IsRectInsidePad(CellRect craftRect, CellRect padRect)
        {
            return craftRect.minX >= padRect.minX
                && craftRect.maxX <= padRect.maxX
                && craftRect.minZ >= padRect.minZ
                && craftRect.maxZ <= padRect.maxZ;
        }

        public static bool CanLandCraftAt(
            Map map,
            IntVec3 center,
            IntVec2 craftSize,
            Rot4 rot,
            List<CellRect> reservedRects,
            bool ignoreParkedShuttles)
        {
            if (map == null || !center.InBounds(map))
            {
                return false;
            }
            CellRect rect = GenAdj.OccupiedRect(center, rot, craftSize);
            return CanLandRectAt(map, rect, reservedRects, ignoreParkedShuttles);
        }

        public static bool CanLandRectAt(
            Map map,
            CellRect rect,
            List<CellRect> reservedRects,
            bool ignoreParkedShuttles)
        {
            if (map == null || !rect.InBounds(map))
            {
                return false;
            }

            if (reservedRects != null)
            {
                for (int i = 0; i < reservedRects.Count; i++)
                {
                    if (rect.Overlaps(reservedRects[i]))
                    {
                        return false;
                    }
                }
            }

            foreach (IntVec3 c in rect)
            {
                if (!c.InBounds(map) || c.Fogged(map) || c.InNoZoneEdgeArea(map) || c.Roofed(map))
                {
                    return false;
                }
                if (!ignoreParkedShuttles)
                {
                    if (!c.Standable(map))
                    {
                        return false;
                    }
                }
                else
                {
                    TerrainDef terr = c.GetTerrain(map);
                    if (terr == null || terr.passability == Traversability.Impassable)
                    {
                        return false;
                    }
                }

                List<Thing> things = c.GetThingList(map);
                for (int i = 0; i < things.Count; i++)
                {
                    Thing t = things[i];
                    if (t == null || t is Building_LandingMarker)
                    {
                        continue;
                    }
                    if (t is Skyfaller)
                    {
                        return false;
                    }
                    bool isShuttleThing = t.TryGetComp<CompTransporter>() != null
                        || (t.def.category == ThingCategory.Building && t.TryGetComp<CompShuttle>() != null);
                    if (ignoreParkedShuttles && isShuttleThing)
                    {
                        continue;
                    }
                    // Allow conduits, hidden conduits, buried pipes, carpets, and standable floor pads.
                    if (t.def.altitudeLayer <= AltitudeLayer.FloorEmplacement)
                    {
                        continue;
                    }
                    if (t.def.passability == Traversability.Impassable)
                    {
                        return false;
                    }
                    if (t is Building && t.def.building != null && t.def.building.isEdifice)
                    {
                        return false;
                    }
                    if (isShuttleThing)
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        /// <summary>
        /// Counts how many craft of the given size fit inside the pad rect by packing with preferredRot
        /// from top-left first, then filling remaining gaps using the fallback orientation from mod settings.
        /// </summary>
        public static int CountPackableSlots(
            Map map,
            CellRect pad,
            IntVec2 craftSize,
            Rot4 preferredRot,
            bool ignoreParkedShuttles)
        {
            List<CellRect> placed = new List<CellRect>();
            Rot4[] passRots = GetOrientationOrder(preferredRot, craftSize);

            for (int r = 0; r < passRots.Length; r++)
            {
                Rot4 rot = passRots[r];
                int minX, maxX, minZ, maxZ;
                ComputeCandidateCenterBounds(pad, craftSize, rot, out minX, out maxX, out minZ, out maxZ);
                for (int z = maxZ; z >= minZ; z--)
                {
                    for (int x = minX; x <= maxX; x++)
                    {
                        IntVec3 c = new IntVec3(x, 0, z);
                        CellRect craftRect = GenAdj.OccupiedRect(c, rot, craftSize);
                        if (IsRectInsidePad(craftRect, pad)
                            && CanLandRectAt(map, craftRect, placed, ignoreParkedShuttles))
                        {
                            placed.Add(craftRect);
                        }
                    }
                }
            }
            return placed.Count;
        }

        /// <summary>
        /// Checks 4-beacon landing pads in completion order using the configured orientation priority
        /// (horizontal/vertical first). If all pads are occupied, falls back near pad #1.
        /// </summary>
        public static bool TryResolveLandingCell(
            Map map,
            List<LandingMarkerMapComponent.LandingPadArea> areas,
            IntVec2 craftSize,
            Rot4 rot,
            List<CellRect> reservedRects,
            out IntVec3 chosenMarkerCell,
            out IntVec3 chosenCenterCell,
            out Rot4 chosenRot,
            out int markerNumber,
            out bool usedFallback)
        {
            chosenMarkerCell = IntVec3.Invalid;
            chosenCenterCell = IntVec3.Invalid;
            chosenRot = rot;
            markerNumber = 0;
            usedFallback = false;

            if (map == null || areas == null || areas.Count == 0)
            {
                return false;
            }

            Rot4[] tryRots = GetOrientationOrder(rot, craftSize);

            // 1. Try each formed 4-beacon pad in completion order.
            for (int i = 0; i < areas.Count; i++)
            {
                CellRect pad = areas[i].rect;
                for (int r = 0; r < tryRots.Length; r++)
                {
                    Rot4 curRot = tryRots[r];
                    IntVec2 rSize = curRot.IsHorizontal ? new IntVec2(craftSize.z, craftSize.x) : craftSize;
                    bool multiFit = pad.Width >= rSize.x * 2 || pad.Height >= rSize.z * 2;
                    if (!multiFit && r == 0)
                    {
                        // Single-shuttle pad in preferred orientation: prefer dead center.
                        IntVec3 center = pad.CenterCell;
                        CellRect centerRect = GenAdj.OccupiedRect(center, curRot, craftSize);
                        if (IsRectInsidePad(centerRect, pad) && CanLandRectAt(map, centerRect, reservedRects, false))
                        {
                            chosenMarkerCell = areas[i].cornerNW;
                            chosenCenterCell = center;
                            chosenRot = curRot;
                            markerNumber = i + 1;
                            usedFallback = false;
                            return true;
                        }
                    }

                    // Pack neatly from top-left (minX -> maxX, maxZ -> minZ).
                    int minX, maxX, minZ, maxZ;
                    ComputeCandidateCenterBounds(pad, craftSize, curRot, out minX, out maxX, out minZ, out maxZ);
                    for (int z = maxZ; z >= minZ; z--)
                    {
                        for (int x = minX; x <= maxX; x++)
                        {
                            IntVec3 c = new IntVec3(x, 0, z);
                            CellRect craftRect = GenAdj.OccupiedRect(c, curRot, craftSize);
                            if (IsRectInsidePad(craftRect, pad) && CanLandRectAt(map, craftRect, reservedRects, false))
                            {
                                chosenMarkerCell = areas[i].cornerNW;
                                chosenCenterCell = c;
                                chosenRot = curRot;
                                markerNumber = i + 1;
                                usedFallback = false;
                                return true;
                            }
                        }
                    }
                }
            }

            // 2. Fallback: search radially around the first pad's center.
            IntVec3 firstCenter = areas[0].rect.CenterCell;
            int maxCells = GenRadial.NumCellsInRadius(PadFallbackSearchRadius);
            for (int i = 1; i < maxCells; i++)
            {
                IntVec3 candidate = firstCenter + GenRadial.RadialPattern[i];
                if (CanLandCraftAt(map, candidate, craftSize, rot, reservedRects, false))
                {
                    chosenMarkerCell = IntVec3.Invalid;
                    chosenCenterCell = candidate;
                    markerNumber = 1;
                    usedFallback = true;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Fallback when a base has no formed shuttle landing pad: finds the nearest safe open
        /// landing cell near the colony trade drop spot (or a random drop spot on the map).
        /// </summary>
        public static bool TryFindSafeOpenSpot(
            Map map,
            IntVec2 craftSize,
            Rot4 rot,
            List<CellRect> reservedRects,
            out IntVec3 chosenCenter)
        {
            chosenCenter = IntVec3.Invalid;
            if (map == null)
            {
                return false;
            }

            IntVec3 anchor = DropCellFinder.TradeDropSpot(map);
            if (!anchor.IsValid || !anchor.InBounds(map))
            {
                anchor = map.Center;
            }

            int maxCells = GenRadial.NumCellsInRadius(OpenSpotSearchRadius);
            for (int i = 0; i < maxCells; i++)
            {
                IntVec3 candidate = anchor + GenRadial.RadialPattern[i];
                if (CanLandCraftAt(map, candidate, craftSize, rot, reservedRects, false))
                {
                    chosenCenter = candidate;
                    return true;
                }
            }

            for (int attempt = 0; attempt < RandomDropSpotAttempts; attempt++)
            {
                IntVec3 candidate = DropCellFinder.RandomDropSpot(map);
                if (candidate.IsValid && CanLandCraftAt(map, candidate, craftSize, rot, reservedRects, false))
                {
                    chosenCenter = candidate;
                    return true;
                }
            }

            return false;
        }

        private static void ComputeCandidateCenterBounds(
            CellRect pad,
            IntVec2 craftSize,
            Rot4 rot,
            out int minX,
            out int maxX,
            out int minZ,
            out int maxZ)
        {
            // Determine exact offset of OccupiedRect relative to center at origin to tighten the search loop.
            CellRect originRect = GenAdj.OccupiedRect(IntVec3.Zero, rot, craftSize);
            minX = pad.minX - originRect.minX;
            maxX = pad.maxX - originRect.maxX;
            minZ = pad.minZ - originRect.minZ;
            maxZ = pad.maxZ - originRect.maxZ;
        }
    }
}
