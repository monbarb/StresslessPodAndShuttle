using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace LaunchScheduler
{
    /// <summary>
    /// Owns all static materials, procedural SDF rounded-rect textures, procedural pie/ring/cap meshes,
    /// and unified overlay opacity synchronization for AutoLaunchCountdownOverlay.
    /// </summary>
    [StaticConstructorOnStartup]
    internal static class OverlayAssets
    {
        public const int PieSegments = 90;
        public const int RingSegments = 180;
        public const float QuadSize = 0.62f;
        public const float OccupantQuadSize = 0.48f;
        public const float PieRadius = 0.232f;
        public const float RingOuterRadius = 0.259f;
        public const float RingInnerRadius = 0.192f;
        public const float RingMidRadius = (RingInnerRadius + RingOuterRadius) * 0.5f;
        public const float HalfCapRadius = (RingOuterRadius - RingInnerRadius) * 0.5f;

        public static readonly float TwoCapGapDeg =
            2f * Mathf.Asin(Mathf.Clamp01(HalfCapRadius / RingMidRadius)) * Mathf.Rad2Deg;

        public static readonly Vector3 QuadScale = new Vector3(QuadSize, 1f, QuadSize);
        public static readonly Vector3 OccupantQuadScale = new Vector3(OccupantQuadSize, 1f, OccupantQuadSize);

        private static readonly Color CyanAccentColor = new Color(0.298f, 0.831f, 1.0f, 1.0f);
        private static readonly Color PawnYellowColor = new Color(0.98f, 0.82f, 0.25f, 1.0f);
        private static readonly Color PawnGrayColor = new Color(0.50f, 0.55f, 0.62f, 1.0f);
        private static readonly Color FrameBgBaseColor = new Color(0.06f, 0.09f, 0.13f, 0.72f);
        private static readonly Color EmeraldFillBaseColor = new Color(0.24f, 0.88f, 0.42f, 0.95f);
        private static readonly Color EmeraldRingBaseColor = new Color(0.24f, 0.88f, 0.42f, 1.0f);
        private static readonly Color RingTrackBaseColor = new Color(0.10f, 0.16f, 0.24f, 0.78f);
        private static readonly Color LoadRingYellowBaseColor = new Color(0.98f, 0.80f, 0.22f, 1.0f);

        public static readonly Material WaitClockMat =
            CloneOverlayMat(MaterialPool.MatFrom("UI/Overlays/AutoLaunchWaitClock", ShaderDatabase.Transparent));

        public static readonly Material DialBaseMat =
            CloneOverlayMat(MaterialPool.MatFrom("UI/Overlays/AutoLaunchDialBase", ShaderDatabase.Transparent));

        public static readonly Material DialFrameMat =
            CloneOverlayMat(MaterialPool.MatFrom("UI/Overlays/AutoLaunchDialFrame", ShaderDatabase.Transparent));

        public static readonly Material HandMat =
            CloneOverlayMat(MaterialPool.MatFrom("UI/Overlays/AutoLaunchHand", ShaderDatabase.Transparent));

        public static readonly Material OccupantMat =
            CloneOverlayMat(MaterialPool.MatFrom("UI/Overlays/AutoLaunchOccupant", ShaderDatabase.Transparent));

        public static readonly Material OccupantYellowMat =
            CloneOverlayMat(MaterialPool.MatFrom("UI/Overlays/AutoLaunchOccupantYellow", ShaderDatabase.Transparent));

        public static readonly Material OccupantGrayMat =
            CloneOverlayMat(MaterialPool.MatFrom("UI/Overlays/AutoLaunchOccupantGray", ShaderDatabase.Transparent));

        public static readonly Material PawnFillCyanMat =
            CloneOverlayMat(MaterialPool.MatFrom("UI/Overlays/AutoLaunchPawnFill", ShaderDatabase.Transparent));

        public static readonly Material PawnFillYellowMat =
            CloneOverlayMat(MaterialPool.MatFrom("UI/Overlays/AutoLaunchPawnFill", ShaderDatabase.Transparent));

        public static readonly Material PawnFillGrayMat =
            CloneOverlayMat(MaterialPool.MatFrom("UI/Overlays/AutoLaunchPawnFill", ShaderDatabase.Transparent));

        public static readonly Material FillMat =
            CloneOverlayMat(SolidColorMaterials.SimpleSolidColorMaterial(EmeraldFillBaseColor));

        public static readonly Material RingTrackMat =
            CloneOverlayMat(SolidColorMaterials.SimpleSolidColorMaterial(RingTrackBaseColor));

        public static readonly Material LoadRingMat =
            CloneOverlayMat(SolidColorMaterials.SimpleSolidColorMaterial(CyanAccentColor));

        public static readonly Material LoadRingYellowMat =
            CloneOverlayMat(SolidColorMaterials.SimpleSolidColorMaterial(LoadRingYellowBaseColor));

        public static readonly Material LoadRingGreenMat =
            CloneOverlayMat(SolidColorMaterials.SimpleSolidColorMaterial(EmeraldRingBaseColor));

        private static readonly Dictionary<int, Material> FrameCyanMats = new Dictionary<int, Material>();
        private static readonly Dictionary<int, Material> FrameYellowMats = new Dictionary<int, Material>();
        private static readonly Dictionary<int, Material> FrameBgMats = new Dictionary<int, Material>();

        public static readonly Mesh[] PieMeshes = BuildPieTable();
        public static readonly Mesh[] RingMeshes = BuildRingTable();
        public static readonly Mesh FullRingMesh = RingMeshes[RingSegments];
        public static readonly Mesh HalfCapMesh = BuildHalfCapMesh(HalfCapRadius, 16);

        private static float lastAppliedOpacity = -1f;

        private static Material CloneOverlayMat(Material src)
        {
            return src != null ? new Material(src) : null;
        }

        private static float GetConfiguredOpacity()
        {
            return LaunchSchedulerModEntry.Settings != null
                ? Mathf.Clamp(LaunchSchedulerModEntry.Settings.overlayOpacity, 0.2f, 1f)
                : 1f;
        }

        public static void EnsureOverlayOpacity()
        {
            float alpha = GetConfiguredOpacity();
            if (Mathf.Abs(alpha - lastAppliedOpacity) < 0.004f)
            {
                return;
            }
            lastAppliedOpacity = alpha;

            SetMatAlpha(WaitClockMat, Color.white, alpha);
            SetMatAlpha(DialBaseMat, Color.white, alpha);
            SetMatAlpha(DialFrameMat, Color.white, alpha);
            SetMatAlpha(HandMat, Color.white, alpha);
            SetMatAlpha(OccupantMat, Color.white, alpha);
            SetMatAlpha(OccupantYellowMat, Color.white, alpha);
            SetMatAlpha(OccupantGrayMat, Color.white, alpha);
            SetMatAlpha(PawnFillCyanMat, CyanAccentColor, alpha);
            SetMatAlpha(PawnFillYellowMat, PawnYellowColor, alpha);
            SetMatAlpha(PawnFillGrayMat, PawnGrayColor, alpha);
            SetMatAlpha(FillMat, EmeraldFillBaseColor, alpha);
            SetMatAlpha(RingTrackMat, RingTrackBaseColor, alpha);
            SetMatAlpha(LoadRingMat, CyanAccentColor, alpha);
            SetMatAlpha(LoadRingYellowMat, LoadRingYellowBaseColor, alpha);
            SetMatAlpha(LoadRingGreenMat, EmeraldRingBaseColor, alpha);

            foreach (KeyValuePair<int, Material> kvp in FrameBgMats)
            {
                SetMatAlpha(kvp.Value, FrameBgBaseColor, alpha);
            }
            foreach (KeyValuePair<int, Material> kvp in FrameCyanMats)
            {
                SetMatAlpha(kvp.Value, CyanAccentColor, alpha);
            }
            foreach (KeyValuePair<int, Material> kvp in FrameYellowMats)
            {
                SetMatAlpha(kvp.Value, PawnYellowColor, alpha);
            }
        }

        public static void GetPawnFrameMats(
            int count,
            float widthWorld,
            float heightWorld,
            bool isScheduled,
            out Material bgMat,
            out Material borderMat)
        {
            if (!FrameBgMats.TryGetValue(count, out bgMat))
            {
                float alpha = lastAppliedOpacity >= 0f ? lastAppliedOpacity : GetConfiguredOpacity();
                Texture2D bgTex = BuildRoundedRectTexture(widthWorld, heightWorld, false);
                Texture2D borderTex = BuildRoundedRectTexture(widthWorld, heightWorld, true);

                bgMat = new Material(ShaderDatabase.Transparent);
                bgMat.mainTexture = bgTex;
                SetMatAlpha(bgMat, FrameBgBaseColor, alpha);
                FrameBgMats[count] = bgMat;

                Material cyanM = new Material(ShaderDatabase.Transparent);
                cyanM.mainTexture = borderTex;
                SetMatAlpha(cyanM, CyanAccentColor, alpha);
                FrameCyanMats[count] = cyanM;

                Material yellowM = new Material(ShaderDatabase.Transparent);
                yellowM.mainTexture = borderTex;
                SetMatAlpha(yellowM, PawnYellowColor, alpha);
                FrameYellowMats[count] = yellowM;
            }
            borderMat = isScheduled ? FrameCyanMats[count] : FrameYellowMats[count];
        }

        private static void SetMatAlpha(Material mat, Color baseColor, float alpha)
        {
            if (mat == null)
            {
                return;
            }
            Color c = baseColor;
            c.a = baseColor.a * alpha;
            mat.color = c;
        }

        private static Texture2D BuildRoundedRectTexture(float widthWorld, float heightWorld, bool borderOnly)
        {
            const int h = 64;
            int w = Mathf.Clamp(Mathf.RoundToInt(h * (widthWorld / Mathf.Max(0.01f, heightWorld))), 64, 512);
            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;

            const float pad = 2.0f;
            float halfW = w * 0.5f - pad;
            float halfH = h * 0.5f - pad;
            float r = Mathf.Min(15.0f, halfH - 1.0f);
            const float borderThickness = 3.2f;
            const float aa = 1.2f;

            Color32[] pixels = new Color32[w * h];
            for (int y = 0; y < h; y++)
            {
                float py = (y + 0.5f) - h * 0.5f;
                for (int x = 0; x < w; x++)
                {
                    float px = (x + 0.5f) - w * 0.5f;
                    float qx = Mathf.Abs(px) - (halfW - r);
                    float qy = Mathf.Abs(py) - (halfH - r);
                    float ox = Mathf.Max(qx, 0f);
                    float oy = Mathf.Max(qy, 0f);
                    float sdf = Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(qx, qy), 0f) - r;

                    float a;
                    if (borderOnly)
                    {
                        float outer = 1f - Mathf.Clamp01((sdf + aa) / (aa * 2f));
                        float inner = Mathf.Clamp01((sdf + borderThickness + aa) / (aa * 2f));
                        a = outer * inner;
                    }
                    else
                    {
                        a = 1f - Mathf.Clamp01((sdf + aa) / (aa * 2f));
                    }

                    byte ab = (byte)Mathf.Clamp(Mathf.RoundToInt(a * 255f), 0, 255);
                    pixels[y * w + x] = new Color32(255, 255, 255, ab);
                }
            }
            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            return tex;
        }

        private static Mesh BuildHalfCapMesh(float radius, int segments)
        {
            Mesh mesh = new Mesh();
            mesh.name = "LaunchScheduler_HalfCap";
            Vector3[] verts = new Vector3[segments + 2];
            int[] tris = new int[segments * 3];
            verts[0] = Vector3.zero;
            for (int i = 0; i <= segments; i++)
            {
                float a = (i / (float)segments) * Mathf.PI;
                verts[i + 1] = new Vector3(Mathf.Sin(a) * radius, 0f, Mathf.Cos(a) * radius);
            }
            for (int i = 0; i < segments; i++)
            {
                tris[i * 3] = 0;
                tris[i * 3 + 1] = i + 1;
                tris[i * 3 + 2] = i + 2;
            }
            mesh.vertices = verts;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            mesh.UploadMeshData(true);
            return mesh;
        }

        private static Mesh[] BuildRingTable()
        {
            Mesh[] table = new Mesh[RingSegments + 1];
            for (int i = 1; i <= RingSegments; i++)
            {
                table[i] = BuildRingMesh(RingInnerRadius, RingOuterRadius, i, RingSegments);
            }
            return table;
        }

        private static Mesh BuildRingMesh(float innerRadius, float outerRadius, int filledSegments, int totalSegments)
        {
            Mesh mesh = new Mesh();
            int vertCount = (filledSegments + 1) * 2;
            Vector3[] verts = new Vector3[vertCount];
            int[] tris = new int[filledSegments * 6];

            for (int i = 0; i <= filledSegments; i++)
            {
                float angle = (i / (float)totalSegments) * Mathf.PI * 2f;
                float sin = Mathf.Sin(angle);
                float cos = Mathf.Cos(angle);
                verts[i * 2] = new Vector3(sin * innerRadius, 0f, cos * innerRadius);
                verts[i * 2 + 1] = new Vector3(sin * outerRadius, 0f, cos * outerRadius);
            }

            for (int i = 0; i < filledSegments; i++)
            {
                int v = i * 2;
                int t = i * 6;
                tris[t] = v;
                tris[t + 1] = v + 1;
                tris[t + 2] = v + 2;
                tris[t + 3] = v + 2;
                tris[t + 4] = v + 1;
                tris[t + 5] = v + 3;
            }

            mesh.vertices = verts;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            mesh.UploadMeshData(true);
            return mesh;
        }

        private static Mesh[] BuildPieTable()
        {
            Mesh[] table = new Mesh[PieSegments + 1];
            for (int i = 1; i <= PieSegments; i++)
            {
                table[i] = BuildPieMesh(PieRadius, i, PieSegments);
            }
            return table;
        }

        private static Mesh BuildPieMesh(float radius, int filledSegments, int totalSegments)
        {
            Mesh mesh = new Mesh();
            int vertCount = filledSegments + 2;
            Vector3[] verts = new Vector3[vertCount];
            int[] tris = new int[filledSegments * 3];

            verts[0] = Vector3.zero;
            for (int i = 0; i <= filledSegments; i++)
            {
                float angle = (i / (float)totalSegments) * Mathf.PI * 2f;
                verts[i + 1] = new Vector3(Mathf.Sin(angle) * radius, 0f, Mathf.Cos(angle) * radius);
            }

            for (int i = 0; i < filledSegments; i++)
            {
                int t = i * 3;
                tris[t] = 0;
                tris[t + 1] = i + 1;
                tris[t + 2] = i + 2;
            }

            mesh.vertices = verts;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            mesh.UploadMeshData(true);
            return mesh;
        }
    }
}
