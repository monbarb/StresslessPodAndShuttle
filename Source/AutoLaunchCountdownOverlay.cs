using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace LaunchScheduler
{
    /// <summary>
    /// Draws anti-aliased world overlays on player transport pods and shuttles:
    /// - Top-right occupant badge (single circular icon or compact rounded-rect row of silhouettes).
    /// - Bottom-right unscheduled mass ring (yellow arc, emerald green at 100%).
    /// - Bottom-right scheduled clock overlay (translucent 10:10 wait clock + cyan/green progress ring
    ///   while loading, transitioning to a 1-second emerald-green eased countdown pie + rotating hand).
    /// </summary>
    public static class AutoLaunchCountdownOverlay
    {
        private const int MaxVisibleOccupantIcons = 8;
        private const float MultiPawnIconSize = 0.35f;
        private const float MultiPawnStepX = 0.205f;
        private const float RingSmoothingSpeed = 20f;

        private const float BadgeBaseYOffset = 0.05f;
        private const float RingBaseYOffset = 0.04f;
        private const float TrackYOffset = 0.004f;
        private const float PieYOffset = 0.006f;
        private const float ActiveRingYOffset = 0.008f;
        private const float DialFrameYOffset = 0.010f;
        private const float CountdownRingYOffset = 0.012f;
        private const float FixedHandYOffset = 0.014f;
        private const float SweepHandYOffset = 0.018f;

        // Separate smoothing maps for scheduled count rings and unscheduled mass rings.
        private static readonly Dictionary<int, float> DisplayedScheduledRing = new Dictionary<int, float>();
        private static readonly Dictionary<int, float> DisplayedMassRing = new Dictionary<int, float>();

        public static void ClearCaches()
        {
            DisplayedScheduledRing.Clear();
            DisplayedMassRing.Clear();
            TransporterOverlayQuery.ClearCaches();
        }

        // Public forwarding methods preserved for test suite compatibility (Tests/LSAutoTest.cs).
        public static float LoadedFraction(CompTransporter transporter)
        {
            return TransporterOverlayQuery.LoadedFraction(transporter);
        }

        public static float LoadedFractionNow(CompTransporter transporter)
        {
            return TransporterOverlayQuery.LoadedFractionNow(transporter);
        }

        private static Vector3 GetCornerOverlayPos(Thing parent, bool topRight, float altitudeOffset)
        {
            Vector3 basePos = parent.DrawPos;
            IntVec2 size = parent.RotatedSize;
            float insetX = size.x > 1 ? 0.34f : 0.14f;
            float insetZ = size.z > 1 ? 0.34f : 0.14f;
            float offsetX = size.x * 0.5f - insetX;
            float offsetZ = size.z * 0.5f - insetZ;
            if (!topRight)
            {
                offsetZ = -offsetZ;
            }
            float baseY = AltitudeLayer.MetaOverlays.AltitudeFor() + altitudeOffset;
            return new Vector3(basePos.x + offsetX, baseY, basePos.z + offsetZ);
        }

        private static float SmoothFraction(Dictionary<int, float> map, int key, float target)
        {
            float current;
            if (!map.TryGetValue(key, out current))
            {
                map[key] = target;
                return target;
            }
            float dt = Mathf.Clamp(Time.unscaledDeltaTime, 0f, 0.05f);
            float factor = 1f - Mathf.Exp(-RingSmoothingSpeed * dt);
            float next = Mathf.Lerp(current, target, factor);
            if (Mathf.Abs(target - next) < 0.001f)
            {
                next = target;
            }
            map[key] = next;
            return next;
        }

        private static void DrawRingEndCaps(Vector3 centerPos, float y, int segLoad, Material mat)
        {
            if (OverlayAssets.HalfCapMesh == null || mat == null || segLoad <= 0 || segLoad >= OverlayAssets.RingSegments)
            {
                return;
            }
            float angleDeg = segLoad * (360f / OverlayAssets.RingSegments);
            float gapDeg = 360f - angleDeg;
            if (gapDeg <= 0.1f)
            {
                return;
            }
            float bulgeScale = gapDeg < OverlayAssets.TwoCapGapDeg
                ? Mathf.Clamp01(gapDeg / OverlayAssets.TwoCapGapDeg)
                : 1f;
            Vector3 capScale = new Vector3(bulgeScale, 1f, 1f);

            Vector3 startPos = new Vector3(centerPos.x, y, centerPos.z + OverlayAssets.RingMidRadius);
            Graphics.DrawMesh(OverlayAssets.HalfCapMesh, Matrix4x4.TRS(startPos, Quaternion.AngleAxis(180f, Vector3.up), capScale), mat, 0);

            float angleRad = angleDeg * Mathf.Deg2Rad;
            Vector3 endPos = new Vector3(
                centerPos.x + Mathf.Sin(angleRad) * OverlayAssets.RingMidRadius,
                y,
                centerPos.z + Mathf.Cos(angleRad) * OverlayAssets.RingMidRadius);
            Graphics.DrawMesh(OverlayAssets.HalfCapMesh, Matrix4x4.TRS(endPos, Quaternion.AngleAxis(angleDeg, Vector3.up), capScale), mat, 0);
        }

        private static void DrawProgressRing(Vector3 posBase, float fraction, Material normalMat)
        {
            float baseY = posBase.y;
            if (OverlayAssets.FullRingMesh != null)
            {
                Graphics.DrawMesh(
                    OverlayAssets.FullRingMesh,
                    new Vector3(posBase.x, baseY + TrackYOffset, posBase.z),
                    Quaternion.identity,
                    OverlayAssets.RingTrackMat,
                    0);
            }

            int segLoad = Mathf.Clamp(Mathf.RoundToInt(fraction * OverlayAssets.RingSegments), 0, OverlayAssets.RingSegments);
            if (segLoad == 0 && fraction > 0f)
            {
                segLoad = 1;
            }
            if (segLoad > 0 && OverlayAssets.RingMeshes[segLoad] != null)
            {
                Material ringMat = segLoad >= OverlayAssets.RingSegments ? OverlayAssets.LoadRingGreenMat : normalMat;
                float ringY = baseY + ActiveRingYOffset;
                Graphics.DrawMesh(
                    OverlayAssets.RingMeshes[segLoad],
                    new Vector3(posBase.x, ringY, posBase.z),
                    Quaternion.identity,
                    ringMat,
                    0);
                DrawRingEndCaps(posBase, ringY, segLoad, ringMat);
            }
        }

        public static void DrawOccupantBadgeIfNeeded(CompTransporter transporter, bool isScheduled = false)
        {
            if (LaunchSchedulerModEntry.Settings != null && !LaunchSchedulerModEntry.Settings.showOccupantBadgeOverlay)
            {
                return;
            }
            if (transporter == null || transporter.parent == null || !transporter.parent.Spawned)
            {
                return;
            }

            int boarded;
            int waiting;
            TransporterOverlayQuery.GetBoardedAndWaitingCounts(transporter, out boarded, out waiting);
            int total = boarded + waiting;
            if (total <= 0)
            {
                return;
            }

            OverlayAssets.EnsureOverlayOpacity();
            Vector3 anchor = GetCornerOverlayPos(transporter.parent, topRight: true, altitudeOffset: BadgeBaseYOffset);

            if (total == 1)
            {
                Material singleMat;
                if (boarded > 0)
                {
                    singleMat = isScheduled
                        ? OverlayAssets.OccupantMat
                        : (OverlayAssets.OccupantYellowMat ?? OverlayAssets.OccupantMat);
                }
                else
                {
                    singleMat = OverlayAssets.OccupantGrayMat ?? OverlayAssets.OccupantMat;
                }
                Matrix4x4 matrix = Matrix4x4.TRS(anchor, Quaternion.identity, OverlayAssets.OccupantQuadScale);
                Graphics.DrawMesh(MeshPool.plane10, matrix, singleMat, 0);
                return;
            }

            int showCount = total > MaxVisibleOccupantIcons ? MaxVisibleOccupantIcons : total;
            int showBoarded;
            if (total > MaxVisibleOccupantIcons)
            {
                showBoarded = Mathf.RoundToInt((boarded / (float)total) * showCount);
                if (boarded > 0 && boarded < total)
                {
                    showBoarded = Mathf.Clamp(showBoarded, 1, showCount - 1);
                }
            }
            else
            {
                showBoarded = boarded;
            }

            Vector3 iconScale = new Vector3(MultiPawnIconSize, 1f, MultiPawnIconSize);
            float leftMostX = anchor.x - (showCount - 1) * MultiPawnStepX;
            float centerX = (leftMostX + anchor.x) * 0.5f;
            float frameW = (showCount - 1) * MultiPawnStepX + MultiPawnIconSize * 0.82f + 0.10f;
            float frameH = MultiPawnIconSize * 1.06f;

            Material bgMat;
            Material borderMat;
            OverlayAssets.GetPawnFrameMats(showCount, frameW, frameH, isScheduled, out bgMat, out borderMat);
            Vector3 frameScale = new Vector3(frameW, 1f, frameH);
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(new Vector3(centerX, anchor.y - 0.002f, anchor.z), Quaternion.identity, frameScale), bgMat, 0);
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(new Vector3(centerX, anchor.y + 0.012f, anchor.z), Quaternion.identity, frameScale), borderMat, 0);

            Material filledMat = isScheduled
                ? (OverlayAssets.PawnFillCyanMat ?? OverlayAssets.OccupantMat)
                : (OverlayAssets.PawnFillYellowMat ?? OverlayAssets.OccupantYellowMat);
            Material emptyMat = OverlayAssets.PawnFillGrayMat ?? OverlayAssets.OccupantGrayMat;

            for (int i = 0; i < showCount; i++)
            {
                float iconX = anchor.x - (showCount - 1 - i) * MultiPawnStepX;
                Vector3 pos = new Vector3(iconX, anchor.y + i * 0.001f, anchor.z);
                Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(pos, Quaternion.identity, iconScale), i < showBoarded ? filledMat : emptyMat, 0);
            }
        }

        /// <summary>
        /// Draws a circumference mass ring (yellow while filling, emerald green at 100%)
        /// on unscheduled pods/shuttles containing cargo or pawns.
        /// </summary>
        public static void DrawUnscheduledMassRingIfNeeded(CompTransporter transporter)
        {
            if (transporter == null || transporter.parent == null || !transporter.parent.Spawned)
            {
                return;
            }
            int key = transporter.parent.thingIDNumber;
            if (LaunchSchedulerModEntry.Settings != null && !LaunchSchedulerModEntry.Settings.showRoundBarOverlay)
            {
                DisplayedMassRing.Remove(key);
                return;
            }

            float targetFraction = TransporterOverlayQuery.GetUnscheduledMassFraction(transporter);
            if (targetFraction <= 0.001f)
            {
                DisplayedMassRing.Remove(key);
                return;
            }

            float fraction = SmoothFraction(DisplayedMassRing, key, targetFraction);
            if (fraction <= 0.001f)
            {
                return;
            }

            OverlayAssets.EnsureOverlayOpacity();
            Vector3 posBase = GetCornerOverlayPos(transporter.parent, topRight: false, altitudeOffset: RingBaseYOffset);
            DrawProgressRing(posBase, fraction, OverlayAssets.LoadRingYellowMat);
        }

        public static void DrawScheduledOverlay(CompTransporter transporter, ScheduledLaunch schedule)
        {
            if (LaunchSchedulerModEntry.Settings != null && !LaunchSchedulerModEntry.Settings.showRoundBarOverlay)
            {
                return;
            }
            if (transporter == null || transporter.parent == null || !transporter.parent.Spawned || schedule == null)
            {
                return;
            }

            OverlayAssets.EnsureOverlayOpacity();
            Thing parent = transporter.parent;
            Vector3 posBase = GetCornerOverlayPos(parent, topRight: false, altitudeOffset: RingBaseYOffset);
            float baseY = posBase.y;

            // State 1: Waiting / loading -> translucent 10:10 clock + cyan/green progress ring.
            if (schedule.launchCountdownStartTick < 0)
            {
                float loaded = TransporterOverlayQuery.LoadedFraction(transporter);
                if (loaded < 0f)
                {
                    return; // empty pod that will stay behind: no clock
                }
                Matrix4x4 waitMatrix = Matrix4x4.TRS(posBase, Quaternion.identity, OverlayAssets.QuadScale);
                Graphics.DrawMesh(MeshPool.plane10, waitMatrix, OverlayAssets.WaitClockMat, 0);

                float smoothLoaded = SmoothFraction(DisplayedScheduledRing, parent.thingIDNumber, loaded);
                DrawProgressRing(posBase, smoothLoaded, OverlayAssets.LoadRingMat);
                return;
            }

            // State 2: Pre-launch 1s countdown -> dark dial + emerald-green eased pie + AA frame + full green rim + hands.
            float tickElapsed = Mathf.Max(0f, Find.TickManager.TicksGame - schedule.launchCountdownStartTick);
            float smoothTicks = Mathf.Max(tickElapsed, schedule.visualElapsedTicks);
            float linear = Mathf.Clamp01(smoothTicks / (float)ScheduledLaunch.CountdownDurationTicks);

            // Cubic Ease-In-Out for a smooth 0 -> 360 degree sweep.
            float progress = linear < 0.5f
                ? 4f * linear * linear * linear
                : 1f - Mathf.Pow(-2f * linear + 2f, 3f) * 0.5f;

            Matrix4x4 baseMatrix = Matrix4x4.TRS(posBase, Quaternion.identity, OverlayAssets.QuadScale);
            Graphics.DrawMesh(MeshPool.plane10, baseMatrix, OverlayAssets.DialBaseMat, 0);

            int seg = Mathf.Clamp(Mathf.RoundToInt(progress * OverlayAssets.PieSegments), 0, OverlayAssets.PieSegments);
            if (seg > 0 && OverlayAssets.PieMeshes[seg] != null)
            {
                Vector3 posPie = new Vector3(posBase.x, baseY + PieYOffset, posBase.z);
                Graphics.DrawMesh(OverlayAssets.PieMeshes[seg], posPie, Quaternion.identity, OverlayAssets.FillMat, 0);
            }

            Vector3 posFrame = new Vector3(posBase.x, baseY + DialFrameYOffset, posBase.z);
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(posFrame, Quaternion.identity, OverlayAssets.QuadScale), OverlayAssets.DialFrameMat, 0);

            // Draw the emerald-green 100% ring above DialFrameMat so the rim stays green during countdown.
            if (OverlayAssets.FullRingMesh != null)
            {
                Vector3 posRingGreen = new Vector3(posBase.x, baseY + CountdownRingYOffset, posBase.z);
                Graphics.DrawMesh(OverlayAssets.FullRingMesh, posRingGreen, Quaternion.identity, OverlayAssets.LoadRingGreenMat, 0);
            }

            Vector3 posFixedHand = new Vector3(posBase.x, baseY + FixedHandYOffset, posBase.z);
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(posFixedHand, Quaternion.identity, OverlayAssets.QuadScale), OverlayAssets.HandMat, 0);

            Vector3 posSweepHand = new Vector3(posBase.x, baseY + SweepHandYOffset, posBase.z);
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(posSweepHand, Quaternion.AngleAxis(progress * 360f, Vector3.up), OverlayAssets.QuadScale), OverlayAssets.HandMat, 0);
        }
    }
}
