using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI.Group;

namespace LaunchScheduler
{
    /// <summary>
    /// Keeps the pawns of a scheduled launch together until liftoff so a launch never leaves
    /// someone behind just because they stepped out momentarily.
    ///
    /// - A pawn who left the pod (a hungry baby taken out to be fed, someone who walked off) is put back
    ///   on the load list once they are ready again, and the launch waits for them.
    /// - Downed pawns and prisoners are never ejected back out of a pod; if still outside, they remain
    ///   on the load list so colonists carry them in (vanilla behavior).
    ///
    /// Runs only for scheduled groups, at most once every 60 ticks per group.
    /// </summary>
    public static class PlannedPawnKeeper
    {
        public const int Interval = 60;
        private const float BabyFeedWaitThreshold = 0.3f;

        public enum Result { Ready, Hold }

        /// <summary>Records which pawns belong to the launch: everyone on the load list or already inside.</summary>
        public static void EnsurePlanned(ScheduledLaunch schedule, List<CompTransporter> group)
        {
            if (schedule == null || group == null || schedule.plannedPawns != null)
            {
                return;
            }
            schedule.plannedPawns = new List<Pawn>();
            for (int g = 0; g < group.Count; g++)
            {
                CompTransporter c = group[g];
                if (c == null)
                {
                    continue;
                }
                if (c.innerContainer != null)
                {
                    for (int i = 0; i < c.innerContainer.Count; i++)
                    {
                        Pawn p = c.innerContainer[i] as Pawn;
                        if (p != null && !schedule.plannedPawns.Contains(p))
                        {
                            schedule.plannedPawns.Add(p);
                        }
                    }
                }
                if (c.leftToLoad == null)
                {
                    continue;
                }
                for (int i = 0; i < c.leftToLoad.Count; i++)
                {
                    TransferableOneWay tr = c.leftToLoad[i];
                    if (tr == null || tr.CountToTransfer <= 0 || tr.things == null)
                    {
                        continue;
                    }
                    for (int j = 0; j < tr.things.Count; j++)
                    {
                        Pawn p = tr.things[j] as Pawn;
                        if (p != null && !schedule.plannedPawns.Contains(p))
                        {
                            schedule.plannedPawns.Add(p);
                        }
                    }
                }
            }
        }

        /// <summary>Downed in the sense that matters here. Babies cannot walk anyway and are always carried.</summary>
        public static bool IsDowned(Pawn p)
        {
            return p != null && p.Downed && !p.DevelopmentalStage.Baby();
        }

        public static Result Process(ScheduledLaunch schedule, int groupID, List<CompTransporter> group, Map map)
        {
            if (schedule == null || group == null || map == null)
            {
                return Result.Ready;
            }
            EnsurePlanned(schedule, group);

            bool hold = false;
            List<Pawn> planned = schedule.plannedPawns;
            for (int i = planned.Count - 1; i >= 0; i--)
            {
                Pawn p = planned[i];
                if (p == null || p.Destroyed || p.Dead)
                {
                    planned.RemoveAt(i);
                    continue;
                }

                if (PodContaining(p, group) != null)
                {
                    // Already aboard (never kick a downed pawn/prisoner back out of the pod or shuttle).
                    continue;
                }

                if (p.MapHeld != map)
                {
                    // Not on this map any more (left the map, kidnapped, etc.): remove from launch.
                    planned.RemoveAt(i);
                    RemoveFromLoadList(p, group);
                    continue;
                }

                if (p.ParentHolder is Pawn_CarryTracker)
                {
                    hold = true; // on the way in (or being carried somewhere to be cared for)
                    continue;
                }

                if (!p.Spawned)
                {
                    hold = true; // inside a bed-like building, cryptosleep, etc.: wait
                    continue;
                }

                if (IsDowned(p))
                {
                    // Always keep downed pawns/prisoners on the load list so colonists carry them in (vanilla behavior).
                    EnsureOnLoadList(p, group);
                    hold = true;
                    continue;
                }

                if (p.InMentalState || p.Drafted)
                {
                    hold = true; // wait until undrafted / mental state ends
                    continue;
                }

                // A baby taken out to be fed: let the caretaker finish first.
                if (p.DevelopmentalStage.Baby()
                    && p.needs != null
                    && p.needs.food != null
                    && p.needs.food.CurLevelPercentage < BabyFeedWaitThreshold)
                {
                    hold = true;
                    continue;
                }

                EnsureOnLoadList(p, group);

                // Only add pawns that vanilla puts in the loading lord (TransporterUtility.MakeLordsAsAppropriate):
                // colonists and player-controlled mechs. Pets, prisoners, and guests are carried in by others.
                // Adding a pet to the lord caused it to try to haul itself and freeze ThingOwnerUtility.GetRootMap.
                if (!p.DevelopmentalStage.Baby() && p.GetLord() == null && (p.IsColonist || p.IsColonyMechPlayerControlled))
                {
                    Lord lord = TransporterUtility.FindLord(groupID, map);
                    if (lord != null)
                    {
                        lord.AddPawn(p);
                    }
                    else
                    {
                        LordMaker.MakeNewLord(Faction.OfPlayer, new LordJob_LoadAndEnterTransporters(groupID), map, new List<Pawn> { p });
                    }
                }
                hold = true;
            }
            return hold ? Result.Hold : Result.Ready;
        }

        private static CompTransporter PodContaining(Pawn p, List<CompTransporter> group)
        {
            for (int g = 0; g < group.Count; g++)
            {
                CompTransporter c = group[g];
                if (c != null && c.innerContainer != null && c.innerContainer.Contains(p))
                {
                    return c;
                }
            }
            return null;
        }

        private static bool OnLoadList(Pawn p, List<CompTransporter> group)
        {
            for (int g = 0; g < group.Count; g++)
            {
                CompTransporter c = group[g];
                if (c == null || c.leftToLoad == null)
                {
                    continue;
                }
                for (int i = 0; i < c.leftToLoad.Count; i++)
                {
                    TransferableOneWay tr = c.leftToLoad[i];
                    if (tr != null && tr.CountToTransfer > 0 && tr.things != null && tr.things.Contains(p))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static void EnsureOnLoadList(Pawn p, List<CompTransporter> group)
        {
            if (OnLoadList(p, group))
            {
                return;
            }

            CompTransporter best = null;
            float bestFree = float.MinValue;
            for (int g = 0; g < group.Count; g++)
            {
                CompTransporter c = group[g];
                if (c == null || c.parent == null || !c.parent.Spawned)
                {
                    continue;
                }
                float plannedMass = TransporterMassUtility.GetPlannedLeftToLoadMass(c, IgnorePawnsInventoryMode.IgnoreIfAssignedToUnload);
                float free = c.MassCapacity - c.MassUsage - plannedMass;
                if (free > bestFree)
                {
                    bestFree = free;
                    best = c;
                }
            }
            if (best == null)
            {
                return;
            }

            TransferableOneWay tr = new TransferableOneWay();
            tr.things.Add(p);
            best.AddToTheToLoadList(tr, 1);
        }

        private static void RemoveFromLoadList(Pawn p, List<CompTransporter> group)
        {
            for (int g = 0; g < group.Count; g++)
            {
                CompTransporter c = group[g];
                if (c == null || c.leftToLoad == null)
                {
                    continue;
                }
                for (int i = c.leftToLoad.Count - 1; i >= 0; i--)
                {
                    TransferableOneWay tr = c.leftToLoad[i];
                    if (tr != null && tr.things != null && tr.things.Contains(p))
                    {
                        tr.AdjustTo(0);
                        c.leftToLoad.RemoveAt(i);
                    }
                }
            }
        }
    }
}
