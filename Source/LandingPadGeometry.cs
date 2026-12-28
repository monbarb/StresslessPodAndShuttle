using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace LaunchScheduler
{
    /// <summary>
    /// Pure geometry and link-line helpers for 4-corner shuttle landing beacon pads.
    /// </summary>
    public static class LandingPadGeometry
    {
        public const int MinShortSide = 5;
        public const int MinLongSide = 5;
        public const int MaxSide = 25;

        public static bool IsValidInteriorSize(int width, int height)
        {
            int s = Math.Min(width, height);
            int l = Math.Max(width, height);
            return s >= MinShortSide && l >= MinLongSide && l <= MaxSide;
        }

        public static bool PadContainsCorner(LandingMarkerMapComponent.LandingPadArea area, IntVec3 cell)
        {
            return area.cornerSW == cell
                || area.cornerNW == cell
                || area.cornerSE == cell
                || area.cornerNE == cell;
        }

        /// <summary>
        /// Finds all valid 4-corner landing pads from a list of unique active beacon cells,
        /// sorted by completion order (index of the last-placed corner beacon).
        /// </summary>
        public static List<LandingMarkerMapComponent.LandingPadArea> ComputeAreasFromCells(List<IntVec3> cells)
        {
            List<LandingMarkerMapComponent.LandingPadArea> result = new List<LandingMarkerMapComponent.LandingPadArea>();
            if (cells == null || cells.Count < 4)
            {
                return result;
            }

            Dictionary<IntVec3, int> indexMap = new Dictionary<IntVec3, int>(cells.Count);
            for (int i = 0; i < cells.Count; i++)
            {
                if (!indexMap.ContainsKey(cells[i]))
                {
                    indexMap[cells[i]] = i;
                }
            }

            for (int i = 0; i < cells.Count; i++)
            {
                IntVec3 c1 = cells[i];
                for (int j = 0; j < cells.Count; j++)
                {
                    if (i == j)
                    {
                        continue;
                    }
                    IntVec3 c2 = cells[j];
                    if (c2.x <= c1.x || c2.z <= c1.z)
                    {
                        continue;
                    }

                    int intW = c2.x - c1.x - 1;
                    int intH = c2.z - c1.z - 1;
                    if (!IsValidInteriorSize(intW, intH))
                    {
                        continue;
                    }

                    IntVec3 nw = new IntVec3(c1.x, 0, c2.z);
                    IntVec3 se = new IntVec3(c2.x, 0, c1.z);
                    int idxNW, idxSE;
                    if (!indexMap.TryGetValue(nw, out idxNW) || !indexMap.TryGetValue(se, out idxSE))
                    {
                        continue;
                    }

                    int completionOrder = Math.Max(Math.Max(i, j), Math.Max(idxNW, idxSE));
                    result.Add(new LandingMarkerMapComponent.LandingPadArea
                    {
                        rect = CellRect.FromLimits(c1.x + 1, c1.z + 1, c2.x - 1, c2.z - 1),
                        cornerSW = c1,
                        cornerNE = c2,
                        cornerNW = nw,
                        cornerSE = se,
                        completionOrder = completionOrder
                    });
                }
            }

            result.Sort((a, b) => a.completionOrder.CompareTo(b.completionOrder));
            return result;
        }

        public static void DrawLinkLinesFrom(IntVec3 origin, Map map)
        {
            if (map == null || !origin.InBounds(map))
            {
                return;
            }
            LandingMarkerMapComponent comp = map.GetComponent<LandingMarkerMapComponent>();
            if (comp == null)
            {
                return;
            }
            List<IntVec3> active = comp.GetActiveMarkerCellsReadOnly();
            for (int i = 0; i < active.Count; i++)
            {
                IntVec3 other = active[i];
                if (other == origin)
                {
                    continue;
                }
                int dx = Math.Abs(other.x - origin.x);
                int dz = Math.Abs(other.z - origin.z);
                if ((dx == 0 && dz - 1 >= MinShortSide && dz - 1 <= MaxSide)
                    || (dz == 0 && dx - 1 >= MinShortSide && dx - 1 <= MaxSide))
                {
                    GenDraw.DrawLineBetween(origin.ToVector3Shifted(), other.ToVector3Shifted(), SimpleColor.Cyan);
                }
            }
        }
    }
}
