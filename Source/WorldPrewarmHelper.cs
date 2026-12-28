using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using RimWorld.Planet;
using Verse;

namespace LaunchScheduler
{
    /// <summary>
    /// Incrementally pre-warms dirty WorldDrawLayerBase meshes across frames while
    /// Dialog_LoadTransporters is open, reducing the stutter when switching to the world map.
    /// </summary>
    public static class WorldPrewarmHelper
    {
        private const double MaxCleanupDrainMs = 40.0;

        private static readonly FieldInfo AsyncRegenActiveField =
            AccessTools.Field(typeof(WorldRenderer), "asynchronousRegenerationActive");

        private static readonly Stopwatch PrewarmStopwatch = new Stopwatch();
        private static readonly Queue<WorldDrawLayerBase> PendingLayers = new Queue<WorldDrawLayerBase>();

        private static World activeWorld;
        private static WorldDrawLayerBase currentLayer;
        private static IEnumerator currentEnumerator;
        private static bool active;
        private static bool disabledByError;
        private static bool warnedMissingAsyncField;

        public static bool IsActive
        {
            get { return active; }
        }

        /// <summary>
        /// Releases all WorldDrawLayerBase references and resets error suppression on save load / new world.
        /// </summary>
        public static void ResetForWorldChange()
        {
            DisposeCurrentEnumerator(markDirty: false);
            PendingLayers.Clear();
            activeWorld = null;
            active = false;
            disabledByError = false;
        }

        public static void StartPrewarm()
        {
            if (disabledByError)
            {
                return;
            }

            if (AsyncRegenActiveField == null)
            {
                if (!warnedMissingAsyncField)
                {
                    warnedMissingAsyncField = true;
                    Log.Warning("[LaunchScheduler] WorldRenderer.asynchronousRegenerationActive not found; world prewarm disabled for safety.");
                }
                disabledByError = true;
                return;
            }

            try
            {
                StopAndCleanup();

                World world = Find.World;
                if (world == null || world.renderer == null || world.renderer.AllDrawLayers == null)
                {
                    return;
                }

                if (IsWorldRendererAsyncActive(world.renderer))
                {
                    return;
                }

                activeWorld = world;
                foreach (WorldDrawLayerBase layer in world.renderer.AllDrawLayers)
                {
                    if (layer != null && layer.Dirty && layer.Visible)
                    {
                        PendingLayers.Enqueue(layer);
                    }
                }

                active = PendingLayers.Count > 0;
                if (!active)
                {
                    activeWorld = null;
                }
            }
            catch (Exception ex)
            {
                DisableOnFault(ex);
            }
        }

        public static void Step(double maxMilliseconds)
        {
            if (!active || disabledByError)
            {
                return;
            }

            World world = Find.World;
            if (world == null || world != activeWorld || world.renderer == null || IsWorldRendererAsyncActive(world.renderer))
            {
                StopAndCleanup();
                return;
            }

            try
            {
                PrewarmStopwatch.Restart();
                while (PrewarmStopwatch.Elapsed.TotalMilliseconds < maxMilliseconds)
                {
                    if (currentEnumerator == null)
                    {
                        currentLayer = null;
                        while (PendingLayers.Count > 0)
                        {
                            WorldDrawLayerBase next = PendingLayers.Dequeue();
                            if (next != null && next.Dirty && next.Visible)
                            {
                                currentLayer = next;
                                currentEnumerator = next.Regenerate().GetEnumerator();
                                break;
                            }
                        }

                        if (currentEnumerator == null)
                        {
                            active = false;
                            activeWorld = null;
                            return;
                        }
                    }

                    if (!currentEnumerator.MoveNext())
                    {
                        DisposeCurrentEnumerator(markDirty: false);
                    }
                }
            }
            catch (Exception ex)
            {
                DisableOnFault(ex);
            }
        }

        private static void DisableOnFault(Exception ex)
        {
            disabledByError = true;
            Log.Warning("[LaunchScheduler] WorldPrewarmHelper encountered an error and disabled prewarm for safety: " + (ex != null ? ex.Message : "unknown"));
            try
            {
                DisposeCurrentEnumerator(markDirty: true);
            }
            catch
            {
            }
            PendingLayers.Clear();
            activeWorld = null;
            active = false;
        }

        public static void StopAndCleanup()
        {
            // Finish an in-flight layer within a short budget to avoid discarding half-built mesh work;
            // if it does not finish in time, mark it dirty so RimWorld regenerates it cleanly.
            bool completedCleanly = false;
            if (currentEnumerator != null)
            {
                try
                {
                    World world = Find.World;
                    if (world != null && world == activeWorld && world.renderer != null && !IsWorldRendererAsyncActive(world.renderer))
                    {
                        PrewarmStopwatch.Restart();
                        while (PrewarmStopwatch.Elapsed.TotalMilliseconds < MaxCleanupDrainMs)
                        {
                            if (!currentEnumerator.MoveNext())
                            {
                                completedCleanly = true;
                                break;
                            }
                        }
                    }
                }
                catch
                {
                    completedCleanly = false;
                }
            }
            DisposeCurrentEnumerator(markDirty: !completedCleanly);
            PendingLayers.Clear();
            activeWorld = null;
            active = false;
        }

        private static void DisposeCurrentEnumerator(bool markDirty)
        {
            if (currentEnumerator != null)
            {
                IDisposable disposable = currentEnumerator as IDisposable;
                if (disposable != null)
                {
                    disposable.Dispose();
                }
                currentEnumerator = null;
            }

            if (markDirty && currentLayer != null)
            {
                currentLayer.SetDirty();
            }
            currentLayer = null;
        }

        private static bool IsWorldRendererAsyncActive(WorldRenderer renderer)
        {
            if (AsyncRegenActiveField == null || renderer == null)
            {
                return true;
            }
            object val = AsyncRegenActiveField.GetValue(renderer);
            return val is bool && (bool)val;
        }
    }
}
