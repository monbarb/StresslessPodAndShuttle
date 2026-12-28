using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace LaunchScheduler
{
    /// <summary>
    /// Vanilla ShipLandingBeacon-style corner beacon for shuttle return pads.
    /// Tinted cyan; 4 placed at the corners of a clear area (minimum interior 5x5)
    /// form a landing pad. Pads are prioritized automatically in creation order (FIFO).
    /// </summary>
    public class Building_LandingMarker : Building
    {
        private const int InspectCapacityCacheTicks = 60;

        private static readonly Color PadEdgeColor = new Color(0.298f, 0.831f, 1.0f, 0.90f);
        private static readonly Color PadReservedEdgeColor = new Color(1.0f, 0.34f, 0.34f, 0.92f);
        private static readonly Color RoofedEdgeColor = new Color(1.0f, 0.42f, 0.15f, 0.92f);
        private static readonly Color RoofedFillColor = new Color(1.0f, 0.35f, 0.12f, 0.28f);
        private static readonly ColorInt BlueGlowColor = new ColorInt(28, 78, 96, 0);
        private static readonly ColorInt RedGlowColor = new ColorInt(96, 28, 28, 0);

        private static readonly Dictionary<ThingDef, Graphic> RedGraphicByDef = new Dictionary<ThingDef, Graphic>();
        private static Material roofedFillMatCached;
        private static readonly List<IntVec3> PadCellsScratch = new List<IntVec3>(128);
        private static readonly List<IntVec3> RoofedCellsScratch = new List<IntVec3>(64);

        private bool isReservedCached;
        private int cachedCapVersion = -1;
        private int cachedCapTick = -9999;
        private CellRect cachedCapRect = CellRect.Empty;
        private int cachedCapValue;

        private static Graphic GetRedGraphic(ThingDef def)
        {
            if (def == null)
            {
                return null;
            }
            Graphic cached;
            if (!RedGraphicByDef.TryGetValue(def, out cached))
            {
                Vector2 drawSize = (def.graphicData != null && def.graphicData.drawSize != Vector2.zero)
                    ? def.graphicData.drawSize
                    : Vector2.one;
                cached = GraphicDatabase.Get<Graphic_Single>(
                    "Things/Building/Misc/ShuttleLandingBeaconRed",
                    ShaderDatabase.Cutout,
                    drawSize,
                    Color.white);
                RedGraphicByDef[def] = cached;
            }
            return cached;
        }

        private static IntVec2 GetDefaultShuttleSize()
        {
            ThingDef shuttleDef = DefDatabase<ThingDef>.GetNamedSilentFail("PassengerShuttle");
            if (shuttleDef != null && shuttleDef.size.x > 0 && shuttleDef.size.z > 0)
            {
                return shuttleDef.size;
            }
            return new IntVec2(3, 5);
        }

        public override Graphic Graphic
        {
            get
            {
                if (isReservedCached)
                {
                    Graphic rg = GetRedGraphic(def);
                    if (rg != null)
                    {
                        return rg;
                    }
                }
                return base.Graphic;
            }
        }

        public void RefreshReservedState(bool force = false)
        {
            if (!Spawned || Map == null)
            {
                return;
            }

            bool reserved = false;
            LaunchScheduleManager mgr = LaunchScheduleManager.Current;
            if (mgr != null)
            {
                LandingMarkerMapComponent comp = Map.GetComponent<LandingMarkerMapComponent>();
                if (comp != null)
                {
                    List<LandingMarkerMapComponent.LandingPadArea> areas = comp.GetLandingAreasForBeacon(Position);
                    for (int i = 0; i < areas.Count; i++)
                    {
                        if (mgr.IsPadReserved(Map.Tile, areas[i].rect))
                        {
                            reserved = true;
                            break;
                        }
                    }
                }
            }

            if (reserved != isReservedCached || force)
            {
                isReservedCached = reserved;
                CompGlower glower = GetComp<CompGlower>();
                if (glower != null)
                {
                    ColorInt want = reserved ? RedGlowColor : BlueGlowColor;
                    if (glower.GlowColor != want || force)
                    {
                        if (Map.glowGrid != null)
                        {
                            Map.glowGrid.DeRegisterGlower(glower);
                        }
                        glower.GlowColor = want;
                        glower.UpdateLit(Map);
                    }
                }
                if (Map.mapDrawer != null)
                {
                    Map.mapDrawer.MapMeshDirty(Position, MapMeshFlagDefOf.Things);
                }
            }
        }

        public override void TickRare()
        {
            base.TickRare();
            RefreshReservedState();
        }

        public override void SpawnSetup(Map map, bool respawningAfterLoad)
        {
            base.SpawnSetup(map, respawningAfterLoad);
            LandingMarkerMapComponent comp = map.GetComponent<LandingMarkerMapComponent>();
            if (comp != null)
            {
                comp.Register(Position, !respawningAfterLoad);
            }
            RefreshReservedState(force: true);
        }

        public override void DeSpawn(DestroyMode mode = DestroyMode.Vanish)
        {
            Map map = Map;
            IntVec3 cell = Position;
            base.DeSpawn(mode);
            if (map != null)
            {
                LandingMarkerMapComponent comp = map.GetComponent<LandingMarkerMapComponent>();
                if (comp != null)
                {
                    comp.Unregister(cell);
                }
            }
        }

        public override void DrawExtraSelectionOverlays()
        {
            base.DrawExtraSelectionOverlays();
            if (Map == null)
            {
                return;
            }
            LandingMarkerMapComponent comp = Map.GetComponent<LandingMarkerMapComponent>();
            if (comp == null)
            {
                return;
            }
            LaunchScheduleManager mgr = LaunchScheduleManager.Current;
            List<LandingMarkerMapComponent.LandingPadArea> areas = comp.GetLandingAreasForBeacon(Position);
            for (int i = 0; i < areas.Count; i++)
            {
                CellRect rect = areas[i].rect;
                bool padReserved = mgr != null && mgr.IsPadReserved(Map.Tile, rect);
                Color edgeCol = padReserved ? PadReservedEdgeColor : PadEdgeColor;

                PadCellsScratch.Clear();
                RoofedCellsScratch.Clear();
                foreach (IntVec3 c in rect)
                {
                    PadCellsScratch.Add(c);
                    if (c.InBounds(Map) && c.Roofed(Map))
                    {
                        RoofedCellsScratch.Add(c);
                    }
                }
                GenDraw.DrawFieldEdges(PadCellsScratch, edgeCol);

                if (RoofedCellsScratch.Count > 0)
                {
                    if (roofedFillMatCached == null)
                    {
                        roofedFillMatCached = SolidColorMaterials.SimpleSolidColorMaterial(RoofedFillColor);
                    }
                    float alt = AltitudeLayer.MetaOverlays.AltitudeFor();
                    for (int j = 0; j < RoofedCellsScratch.Count; j++)
                    {
                        Vector3 pos = RoofedCellsScratch[j].ToVector3ShiftedWithAltitude(alt);
                        Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(pos, Quaternion.identity, Vector3.one), roofedFillMatCached, 0);
                    }
                    GenDraw.DrawFieldEdges(RoofedCellsScratch, RoofedEdgeColor);
                }
            }
            PadCellsScratch.Clear();
            RoofedCellsScratch.Clear();
            LandingMarkerMapComponent.DrawLinkLinesFrom(Position, Map);
        }

        public override string GetInspectString()
        {
            string baseStr = base.GetInspectString();
            LandingMarkerMapComponent comp = Map != null ? Map.GetComponent<LandingMarkerMapComponent>() : null;
            if (comp == null)
            {
                return baseStr;
            }
            List<LandingMarkerMapComponent.LandingPadArea> areas = comp.GetLandingAreasForBeacon(Position);
            string line;
            if (areas.Count > 0)
            {
                LandingMarkerMapComponent.LandingPadArea a = areas[0];
                int curVer = LaunchSchedulerSettings.ShuttleParkingSettingsVersion;
                int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
                if (cachedCapVersion != curVer
                    || cachedCapRect != a.rect
                    || now < cachedCapTick
                    || now - cachedCapTick >= InspectCapacityCacheTicks)
                {
                    Rot4 primaryRot = LaunchSchedulerModEntry.Settings != null
                        ? LaunchSchedulerModEntry.Settings.PrimaryShuttleRot
                        : Rot4.East;
                    cachedCapValue = comp.CountPackableSlots(a.rect, GetDefaultShuttleSize(), primaryRot, true);
                    cachedCapRect = a.rect;
                    cachedCapVersion = curVer;
                    cachedCapTick = now;
                }
                line = "LaunchScheduler_BeaconPadReady".Translate(a.rect.Width, a.rect.Height, cachedCapValue).ToString();
                int roofed = 0;
                foreach (IntVec3 c in a.rect)
                {
                    if (c.InBounds(Map) && c.Roofed(Map))
                    {
                        roofed++;
                    }
                }
                if (roofed > 0)
                {
                    line = line + "\n" + "LaunchScheduler_BeaconPadRoofed".Translate(roofed).ToString();
                }
            }
            else
            {
                line = "LaunchScheduler_BeaconWaitingCorners".Translate().ToString();
            }
            if (comp.IsPadOrBeaconAutoUnload(Position))
            {
                line = line + "\n" + "LaunchScheduler_MarkerAutoUnloadOn".Translate().ToString();
            }
            return baseStr.NullOrEmpty() ? line : baseStr + "\n" + line;
        }

        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (Gizmo g in base.GetGizmos())
            {
                yield return g;
            }

            if (Faction != Faction.OfPlayer)
            {
                yield break;
            }

            Map map = Map;
            IntVec3 cell = Position;
            LandingMarkerMapComponent markerComp = map != null ? map.GetComponent<LandingMarkerMapComponent>() : null;

            if (markerComp != null)
            {
                yield return new Command_Toggle
                {
                    defaultLabel = "LaunchScheduler_MarkerAutoUnload".Translate(),
                    defaultDesc = "LaunchScheduler_MarkerAutoUnloadDesc".Translate(),
                    icon = LaunchSchedulerMod.AutoUnloadTex,
                    isActive = () => markerComp.IsPadOrBeaconAutoUnload(cell),
                    toggleAction = () => markerComp.SetPadOrBeaconAutoUnload(cell, !markerComp.IsPadOrBeaconAutoUnload(cell))
                };
            }
        }
    }

    public class PlaceWorker_ShuttleLandingBeacon : PlaceWorker
    {
        private static readonly Color GhostPadColor = new Color(0.298f, 0.831f, 1.0f, 0.85f);
        private static readonly List<IntVec3> GhostCellsScratch = new List<IntVec3>(128);

        public override void DrawGhost(ThingDef def, IntVec3 center, Rot4 rot, Color ghostCol, Thing thing = null)
        {
            base.DrawGhost(def, center, rot, ghostCol, thing);
            Map map = Find.CurrentMap;
            if (map == null || !center.InBounds(map))
            {
                return;
            }
            LandingMarkerMapComponent.DrawLinkLinesFrom(center, map);
            LandingMarkerMapComponent comp = map.GetComponent<LandingMarkerMapComponent>();
            if (comp != null)
            {
                List<CellRect> previewRects = comp.GetPreviewAreasIfPlacedAt(center);
                for (int i = 0; i < previewRects.Count; i++)
                {
                    GhostCellsScratch.Clear();
                    foreach (IntVec3 c in previewRects[i])
                    {
                        GhostCellsScratch.Add(c);
                    }
                    GenDraw.DrawFieldEdges(GhostCellsScratch, GhostPadColor);
                }
                GhostCellsScratch.Clear();
            }
        }
    }
}
