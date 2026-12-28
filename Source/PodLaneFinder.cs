using System.Collections.Generic;
using RimWorld;
using Verse;

namespace LaunchScheduler
{
    /// <summary>
    /// Discovers contiguous transport-pod / fueling-port lanes for multi-colonist quick boarding
    /// without hijacking pods belonging to another active or scheduled loading group.
    /// </summary>
    public static class PodLaneFinder
    {
        private static readonly IntVec3[] CardinalDirs =
        {
            IntVec3.North,
            IntVec3.East,
            IntVec3.South,
            IntVec3.West
        };

        /// <summary>
        /// For a shuttle: returns only that shuttle.
        /// For a drop pod: flood-fills contiguous fueling-port / transport-pod cells (4-directional)
        /// in the same lane and returns all available player-owned pods connected to a fueling port.
        /// </summary>
        public static List<CompTransporter> CollectLanePods(CompTransporter clickedPod)
        {
            List<CompTransporter> pods = new List<CompTransporter>();
            if (clickedPod == null || clickedPod.parent == null || !clickedPod.parent.Spawned)
            {
                return pods;
            }
            pods.Add(clickedPod);

            if (clickedPod.Shuttle != null)
            {
                return pods;
            }

            Map map = clickedPod.Map;
            if (map == null)
            {
                return pods;
            }

            HashSet<IntVec3> visited = new HashSet<IntVec3>();
            Queue<IntVec3> queue = new Queue<IntVec3>();

            IntVec3 startCell = clickedPod.parent.Position;
            visited.Add(startCell);
            queue.Enqueue(startCell);

            CompLaunchable_TransportPod clickedPodLaunchable = clickedPod.Launchable as CompLaunchable_TransportPod;
            Thing launcher = (clickedPodLaunchable != null && clickedPodLaunchable.FuelingPortSource != null)
                ? clickedPodLaunchable.FuelingPortSource.parent
                : null;
            if (launcher != null)
            {
                foreach (IntVec3 c in launcher.OccupiedRect())
                {
                    if (visited.Add(c))
                    {
                        queue.Enqueue(c);
                    }
                }
            }

            while (queue.Count > 0)
            {
                IntVec3 cur = queue.Dequeue();
                for (int d = 0; d < CardinalDirs.Length; d++)
                {
                    IntVec3 next = cur + CardinalDirs[d];
                    if (!next.InBounds(map) || visited.Contains(next))
                    {
                        continue;
                    }

                    bool isLaneTile = false;
                    List<Thing> things = next.GetThingList(map);
                    for (int i = 0; i < things.Count; i++)
                    {
                        Thing t = things[i];
                        if (t == null || t.Faction != Faction.OfPlayer)
                        {
                            continue;
                        }
                        if (IsFuelingPortLauncher(t))
                        {
                            isLaneTile = true;
                            foreach (IntVec3 lc in t.OccupiedRect())
                            {
                                if (lc != next && visited.Add(lc))
                                {
                                    queue.Enqueue(lc);
                                    CollectPodAtCell(map, lc, clickedPod, pods);
                                }
                            }
                            continue;
                        }

                        ThingWithComps twc = t as ThingWithComps;
                        if (twc == null)
                        {
                            continue;
                        }
                        CompTransporter ct = twc.GetComp<CompTransporter>();
                        if (ct == null || ct.Shuttle != null)
                        {
                            continue;
                        }
                        isLaneTile = true;
                        if (!pods.Contains(ct) && IsPodAvailableForLaneBoarding(ct, clickedPod))
                        {
                            pods.Add(ct);
                        }
                    }

                    if (isLaneTile && visited.Add(next))
                    {
                        queue.Enqueue(next);
                    }
                }
            }

            return pods;
        }

        private static void CollectPodAtCell(Map map, IntVec3 cell, CompTransporter clickedPod, List<CompTransporter> pods)
        {
            if (!cell.InBounds(map))
            {
                return;
            }
            List<Thing> things = cell.GetThingList(map);
            for (int i = 0; i < things.Count; i++)
            {
                ThingWithComps twc = things[i] as ThingWithComps;
                if (twc == null || twc.Faction != Faction.OfPlayer)
                {
                    continue;
                }
                CompTransporter ct = twc.GetComp<CompTransporter>();
                if (ct != null && ct.Shuttle == null && !pods.Contains(ct) && IsPodAvailableForLaneBoarding(ct, clickedPod))
                {
                    pods.Add(ct);
                }
            }
        }

        private static bool IsFuelingPortLauncher(Thing t)
        {
            if (t == null || t.def == null)
            {
                return false;
            }
            if (t.def.hasInteractionCell && t.TryGetComp<CompRefuelable>() != null && FuelingPortUtility.FuelingPortGiverAtFuelingPortCell(t.InteractionCell, t.Map) == t)
            {
                return true;
            }
            return t.def.defName == "PodLauncher";
        }

        public static bool IsPodAvailableForLaneBoarding(CompTransporter pod, CompTransporter clickedPod)
        {
            if (pod == null || pod.parent == null || !pod.parent.Spawned)
            {
                return false;
            }
            CompLaunchable launchable = pod.Launchable;
            if (launchable == null)
            {
                return false;
            }
            CompLaunchable_TransportPod podLaunchable = launchable as CompLaunchable_TransportPod;
            if (launchable.RequiresFuelingPort && podLaunchable != null && !podLaunchable.ConnectedToFuelingPort)
            {
                return false;
            }
            // Do not hijack a pod that is already actively loading or scheduled in a DIFFERENT group.
            if (pod.groupID >= 0 && pod.groupID != clickedPod.groupID)
            {
                if (pod.LoadingInProgressOrReadyToLaunch)
                {
                    return false;
                }
                if (LaunchScheduleManager.Current != null && LaunchScheduleManager.Current.HasSchedule(pod.groupID))
                {
                    return false;
                }
            }
            return true;
        }
    }
}
