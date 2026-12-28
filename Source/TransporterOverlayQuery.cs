using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace LaunchScheduler
{
    /// <summary>
    /// Cached gameplay-state queries for AutoLaunchCountdownOverlay (loaded item fraction,
    /// unscheduled mass fraction, boarded/waiting occupant counts, and entering-pawn jobs)
    /// to keep per-frame rendering allocation-free.
    /// </summary>
    internal static class TransporterOverlayQuery
    {
        private const int LoadedCacheTtlTicks = 30;
        private const int MassCacheTtlTicks = 15;
        private const int OccupantCacheTtlTicks = 15;
        private const int EnteringJobsCacheTtlTicks = 15;

        private struct CachedFraction
        {
            public int tick;
            public float value;
        }

        private struct CachedOccupants
        {
            public int tick;
            public int boarded;
            public int waiting;
        }

        private static readonly Dictionary<int, CachedFraction> LoadedCache = new Dictionary<int, CachedFraction>();
        private static readonly Dictionary<int, CachedFraction> MassFractionCache = new Dictionary<int, CachedFraction>();
        private static readonly Dictionary<int, CachedOccupants> OccupantCache = new Dictionary<int, CachedOccupants>();

        private static int cachedJobMapId = -1;
        private static int cachedJobTick = -9999;
        private static readonly Dictionary<int, HashSet<Pawn>> CachedEnteringPawns = new Dictionary<int, HashSet<Pawn>>();
        private static readonly Stack<HashSet<Pawn>> PawnSetPool = new Stack<HashSet<Pawn>>();
        private static readonly HashSet<Pawn> CountedWaitingScratch = new HashSet<Pawn>();

        public static void ClearCaches()
        {
            LoadedCache.Clear();
            MassFractionCache.Clear();
            OccupantCache.Clear();
            RecycleEnteringSets();
            cachedJobMapId = -1;
            cachedJobTick = -9999;
            CountedWaitingScratch.Clear();
        }

        private static void RecycleEnteringSets()
        {
            foreach (KeyValuePair<int, HashSet<Pawn>> kvp in CachedEnteringPawns)
            {
                if (kvp.Value != null)
                {
                    kvp.Value.Clear();
                    PawnSetPool.Push(kvp.Value);
                }
            }
            CachedEnteringPawns.Clear();
        }

        private static HashSet<Pawn> RentPawnSet()
        {
            return PawnSetPool.Count > 0 ? PawnSetPool.Pop() : new HashSet<Pawn>();
        }

        /// <summary>
        /// Share of this pod's planned cargo already aboard, by count (0..1), cached for 30 ticks.
        /// Returns -1 when the pod has nothing inside and nothing to load.
        /// </summary>
        public static float LoadedFraction(CompTransporter transporter)
        {
            if (transporter == null || transporter.parent == null || Find.TickManager == null)
            {
                return -1f;
            }
            int now = Find.TickManager.TicksGame;
            int key = transporter.parent.thingIDNumber;
            CachedFraction c;
            if (LoadedCache.TryGetValue(key, out c) && now - c.tick < LoadedCacheTtlTicks && now >= c.tick)
            {
                return c.value;
            }
            float v = LoadedFractionNow(transporter);
            c.tick = now;
            c.value = v;
            LoadedCache[key] = c;
            return v;
        }

        /// <summary>Uncached item-count loaded fraction (0..1, or -1 if empty/unloaded).</summary>
        public static float LoadedFractionNow(CompTransporter transporter)
        {
            if (transporter == null || transporter.innerContainer == null)
            {
                return -1f;
            }
            int inside = 0;
            int left = 0;
            for (int j = 0; j < transporter.innerContainer.Count; j++)
            {
                Thing t = transporter.innerContainer[j];
                if (t != null)
                {
                    inside += t is Pawn ? 1 : t.stackCount;
                }
            }
            if (transporter.leftToLoad != null)
            {
                for (int j = 0; j < transporter.leftToLoad.Count; j++)
                {
                    TransferableOneWay tr = transporter.leftToLoad[j];
                    if (tr != null && tr.CountToTransfer > 0)
                    {
                        left += tr.CountToTransfer;
                    }
                }
            }
            return inside + left > 0 ? Mathf.Clamp01(inside / (float)(inside + left)) : -1f;
        }

        /// <summary>
        /// Cached mass / capacity fraction (0..1) for unscheduled pods/shuttles, recomputed at most every 15 ticks.
        /// Returns 0 if empty or negligible mass.
        /// </summary>
        public static float GetUnscheduledMassFraction(CompTransporter transporter)
        {
            if (transporter == null || transporter.parent == null || transporter.innerContainer == null || transporter.innerContainer.Count == 0)
            {
                return 0f;
            }
            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            int key = transporter.parent.thingIDNumber;
            CachedFraction c;
            if (MassFractionCache.TryGetValue(key, out c) && now - c.tick < MassCacheTtlTicks && now >= c.tick)
            {
                return c.value;
            }

            float capacity = transporter.MassCapacity;
            float frac = 0f;
            if (capacity > 0.001f)
            {
                float massUsed = TransporterMassUtility.GetContainerMassFresh(
                    transporter,
                    IgnorePawnsInventoryMode.IgnoreIfAssignedToUnload);
                if (massUsed > TransporterMassUtility.MassEpsilon)
                {
                    frac = Mathf.Clamp01(massUsed / capacity);
                }
            }

            c.tick = now;
            c.value = frac;
            MassFractionCache[key] = c;
            return frac;
        }

        public static void GetBoardedAndWaitingCounts(CompTransporter transporter, out int boarded, out int waiting)
        {
            boarded = 0;
            waiting = 0;
            if (transporter == null || transporter.parent == null)
            {
                return;
            }

            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            int key = transporter.parent.thingIDNumber;
            CachedOccupants cached;
            if (OccupantCache.TryGetValue(key, out cached) && now - cached.tick < OccupantCacheTtlTicks && now >= cached.tick)
            {
                boarded = cached.boarded;
                waiting = cached.waiting;
                return;
            }

            ComputeBoardedAndWaitingCounts(transporter, out boarded, out waiting);
            cached.tick = now;
            cached.boarded = boarded;
            cached.waiting = waiting;
            OccupantCache[key] = cached;
        }

        private static void ComputeBoardedAndWaitingCounts(CompTransporter transporter, out int boarded, out int waiting)
        {
            boarded = 0;
            waiting = 0;
            if (transporter.innerContainer != null)
            {
                for (int i = 0; i < transporter.innerContainer.Count; i++)
                {
                    if (transporter.innerContainer[i] is Pawn)
                    {
                        boarded++;
                    }
                }
            }

            CountedWaitingScratch.Clear();
            if (transporter.leftToLoad != null)
            {
                for (int i = 0; i < transporter.leftToLoad.Count; i++)
                {
                    TransferableOneWay tr = transporter.leftToLoad[i];
                    if (tr == null || tr.CountToTransfer <= 0 || tr.things == null)
                    {
                        continue;
                    }
                    int rem = tr.CountToTransfer;
                    for (int j = 0; j < tr.things.Count && rem > 0; j++)
                    {
                        Pawn p = tr.things[j] as Pawn;
                        if (p == null)
                        {
                            continue;
                        }
                        if (transporter.innerContainer != null && transporter.innerContainer.Contains(p))
                        {
                            continue;
                        }
                        if (CountedWaitingScratch.Add(p))
                        {
                            waiting++;
                        }
                        rem--;
                    }
                }
            }

            // Also count pawns walking to board via vanilla right-click (EnterTransporter job).
            if (transporter.parent.Spawned && transporter.Map != null)
            {
                RefreshEnteringPawnsCache(transporter.Map);
                HashSet<Pawn> entering;
                if (CachedEnteringPawns.TryGetValue(transporter.parent.thingIDNumber, out entering))
                {
                    foreach (Pawn p in entering)
                    {
                        if (p == null || !p.Spawned)
                        {
                            continue;
                        }
                        if (transporter.innerContainer != null && transporter.innerContainer.Contains(p))
                        {
                            continue;
                        }
                        if (CountedWaitingScratch.Contains(p))
                        {
                            continue;
                        }
                        waiting++;
                    }
                }
            }
            CountedWaitingScratch.Clear();
        }

        private static void RefreshEnteringPawnsCache(Map map)
        {
            if (map == null || map.mapPawns == null)
            {
                return;
            }
            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            if (cachedJobMapId == map.uniqueID && now - cachedJobTick < EnteringJobsCacheTtlTicks && now >= cachedJobTick)
            {
                return;
            }
            cachedJobMapId = map.uniqueID;
            cachedJobTick = now;
            RecycleEnteringSets();

            IReadOnlyList<Pawn> pawns = map.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn p = pawns[i];
                if (p == null || p.jobs == null || p.jobs.curJob == null)
                {
                    continue;
                }
                Job job = p.jobs.curJob;
                if (job.def != JobDefOf.EnterTransporter || job.targetA.Thing == null)
                {
                    continue;
                }
                int targetId = job.targetA.Thing.thingIDNumber;
                HashSet<Pawn> set;
                if (!CachedEnteringPawns.TryGetValue(targetId, out set))
                {
                    set = RentPawnSet();
                    CachedEnteringPawns[targetId] = set;
                }
                set.Add(p);
            }
        }
    }
}
