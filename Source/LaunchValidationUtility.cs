using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LaunchScheduler
{
    /// <summary>
    /// Pre-launch safety validation, launch-readiness checks, destination label formatting,
    /// and thin forwarding methods for cargo reconciliation (kept for test compatibility).
    /// </summary>
    public static class LaunchValidationUtility
    {
        /// <summary>
        /// Checks whether a transporter can currently accept a new auto-launch schedule command
        /// (fueling port connection and non-shuttle fuel check).
        /// </summary>
        public static bool CanScheduleLoad(CompTransporter instance, out string disableReason)
        {
            disableReason = null;
            if (instance == null)
            {
                disableReason = "LaunchScheduler_ReasonNotSpawned".Translate();
                return false;
            }

            CompLaunchable launchable = instance.Launchable;
            if (launchable == null)
            {
                disableReason = "LaunchScheduler_ReasonNotSpawned".Translate();
                return false;
            }

            CompLaunchable_TransportPod podLaunchable = launchable as CompLaunchable_TransportPod;
            if (launchable.RequiresFuelingPort
                && podLaunchable != null
                && !podLaunchable.ConnectedToFuelingPort)
            {
                disableReason = "CommandLoadTransporterFailNotConnectedToFuelingPort".Translate();
                return false;
            }

            if (launchable.Refuelable != null && !launchable.Refuelable.HasFuel && instance.Shuttle == null)
            {
                disableReason = "CommandLoadTransporterFailNoFuel".Translate();
                return false;
            }

            return true;
        }

        /// <summary>
        /// Checks whether any transporter in the group is currently under a roof.
        /// </summary>
        public static bool AnyInGroupIsUnderRoof(List<CompTransporter> group, Map map)
        {
            if (map == null || group == null)
            {
                return true;
            }

            for (int i = 0; i < group.Count; i++)
            {
                Thing parent = group[i] != null ? group[i].parent : null;
                if (parent == null || !parent.Spawned)
                {
                    return true;
                }

                CellRect rect = parent.OccupiedRect();
                foreach (IntVec3 cell in rect)
                {
                    if (cell.Roofed(map))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// Returns the minimum available fuel level across all launchables in the group,
        /// and checks fueling port connectivity for transport pods.
        /// </summary>
        public static bool TryGetGroupMinFuel(List<CompTransporter> group, out float minFuel, out string failReason)
        {
            minFuel = float.MaxValue;
            failReason = null;

            if (group == null || group.Count == 0)
            {
                minFuel = 0f;
                failReason = "LaunchScheduler_ReasonNotSpawned".Translate();
                return false;
            }

            for (int i = 0; i < group.Count; i++)
            {
                CompLaunchable launchable = group[i] != null ? group[i].Launchable : null;
                if (launchable == null)
                {
                    failReason = "LaunchScheduler_ReasonNotSpawned".Translate();
                    return false;
                }

                CompLaunchable_TransportPod podLaunchable = launchable as CompLaunchable_TransportPod;
                if (podLaunchable != null
                    && podLaunchable.RequiresFuelingPort
                    && !podLaunchable.ConnectedToFuelingPort)
                {
                    failReason = "CommandLaunchGroupFailNotConnectedToFuelingPort".Translate();
                    return false;
                }

                float fuel = launchable.FuelLevel;
                if (fuel < minFuel)
                {
                    minFuel = fuel;
                }
            }

            if (minFuel == float.MaxValue)
            {
                minFuel = 0f;
            }
            return true;
        }

        /// <summary>
        /// Checks whether any launchable in the group is still on launch cooldown.
        /// </summary>
        public static bool AnyOnCooldown(List<CompTransporter> group)
        {
            if (group == null || Find.TickManager == null)
            {
                return false;
            }
            int ticksGame = Find.TickManager.TicksGame;
            for (int i = 0; i < group.Count; i++)
            {
                CompLaunchable launchable = group[i] != null ? group[i].Launchable : null;
                if (launchable == null || launchable.Props == null)
                {
                    continue;
                }

                int cooldown = launchable.Props.cooldownTicks;
                if (cooldown > 0 && launchable.lastLaunchTick >= 0 && ticksGame < launchable.lastLaunchTick + cooldown)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Performs pre-launch validation shared between initial scheduling and final auto-launch.
        /// </summary>
        public static bool ValidateLaunchConditions(
            CompLaunchable primaryLaunchable,
            List<CompTransporter> group,
            PlanetTile destinationTile,
            TransportersArrivalAction arrivalAction,
            bool checkCanLaunchFinal,
            out string failReason)
        {
            failReason = null;

            if (primaryLaunchable == null || primaryLaunchable.parent == null || !primaryLaunchable.parent.Spawned)
            {
                failReason = "LaunchScheduler_ReasonNotSpawned".Translate();
                return false;
            }

            Map map = primaryLaunchable.parent.Map;
            if (map == null || !Find.Maps.Contains(map) || group == null || group.Count == 0)
            {
                failReason = "LaunchScheduler_ReasonNotSpawned".Translate();
                return false;
            }

            if (!destinationTile.Valid)
            {
                failReason = "LaunchScheduler_ReasonInvalidDestination".Translate();
                return false;
            }

            if (arrivalAction == null && Find.World.Impassable(destinationTile))
            {
                failReason = "LaunchScheduler_ReasonInvalidDestination".Translate();
                return false;
            }

            if (AnyInGroupIsUnderRoof(group, map))
            {
                failReason = "CommandLaunchGroupFailUnderRoof".Translate();
                return false;
            }

            float minFuel;
            if (!TryGetGroupMinFuel(group, out minFuel, out failReason))
            {
                return false;
            }

            PlanetTile originTile = map.Tile;
            if (!originTile.Valid)
            {
                failReason = "LaunchScheduler_ReasonNotSpawned".Translate();
                return false;
            }

            int distance = Find.WorldGrid.TraversalDistanceBetween(
                originTile,
                destinationTile,
                passImpassable: true,
                maxDist: int.MaxValue,
                canTraverseLayers: true);

            for (int i = 0; i < group.Count; i++)
            {
                CompLaunchable launchable = group[i] != null ? group[i].Launchable : null;
                if (launchable == null)
                {
                    failReason = "LaunchScheduler_ReasonNotSpawned".Translate();
                    return false;
                }
                float fuel = launchable.FuelLevel;
                int maxRange = launchable.MaxLaunchDistanceAtFuelLevel(fuel, destinationTile.Layer);
                if (distance < 0 || distance > maxRange)
                {
                    failReason = "LaunchScheduler_ReasonOutOfRange".Translate(distance, maxRange);
                    return false;
                }
                float fuelNeeded = Mathf.Max(
                    launchable.FuelNeededToLaunchAtDist(distance, destinationTile.Layer),
                    launchable.Props.minFuelCost);
                if (fuel < fuelNeeded)
                {
                    failReason = "LaunchScheduler_ReasonInsufficientFuel".Translate(fuelNeeded.ToString("F0"), fuel.ToString("F0"));
                    return false;
                }
            }

            if (arrivalAction != null)
            {
                FloatMenuAcceptanceReport arrivalReport;
                if (!checkCanLaunchFinal && group[0] != null)
                {
                    // Before loading completes, expose planned contents via CompTransporter.GetDirectlyHeldThings
                    // while passing the real CompTransporter list so vanilla and mods can inspect craft defs too.
                    PlannedTransporterHolder.BeginPlannedView(group[0].groupID);
                    try
                    {
                        arrivalReport = arrivalAction.StillValid(group, destinationTile);
                    }
                    finally
                    {
                        PlannedTransporterHolder.EndPlannedView();
                    }
                }
                else
                {
                    arrivalReport = arrivalAction.StillValid(group, destinationTile);
                }

                if (!arrivalReport.Accepted)
                {
                    string msg = !string.IsNullOrEmpty(arrivalReport.FailMessage)
                        ? arrivalReport.FailMessage
                        : arrivalReport.FailReason;
                    failReason = !string.IsNullOrEmpty(msg)
                        ? msg
                        : (string)"LaunchScheduler_ReasonInvalidDestination".Translate();
                    return false;
                }
            }

            if (ModsConfig.OdysseyActive && Find.WorldObjects != null)
            {
                foreach (WorldObject obj in Find.WorldObjects.ObjectsAt(destinationTile))
                {
                    if (obj != null && obj.RequiresSignalJammerToReach)
                    {
                        failReason = "TransportPodDestinationRequiresSignalJammer".Translate();
                        return false;
                    }
                }
            }

            if (checkCanLaunchFinal)
            {
                for (int i = 0; i < group.Count; i++)
                {
                    CompLaunchable launchable = group[i] != null ? group[i].Launchable : null;
                    if (launchable == null)
                    {
                        failReason = "LaunchScheduler_ReasonNotSpawned".Translate();
                        return false;
                    }

                    AcceptanceReport report = launchable.CanLaunch();
                    if (!report.Accepted)
                    {
                        failReason = !string.IsNullOrEmpty(report.Reason)
                            ? report.Reason
                            : (string)"LaunchScheduler_ReasonInvalidDestination".Translate();
                        return false;
                    }
                }
            }

            return true;
        }

        /// <summary>
        /// Checks if any pawn belonging to the loading lord is still spawned on the map waiting to board.
        /// </summary>
        public static bool HasPawnsWaitingToBoard(int groupID, Map map)
        {
            if (groupID < 0 || map == null)
            {
                return false;
            }

            Lord lord = TransporterUtility.FindLord(groupID, map);
            if (lord == null || lord.ownedPawns == null)
            {
                return false;
            }

            for (int i = 0; i < lord.ownedPawns.Count; i++)
            {
                Pawn p = lord.ownedPawns[i];
                if (p != null && p.Spawned && !p.Dead)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Formats a user-readable destination label for the inspect pane and notifications.
        /// </summary>
        public static string BuildDestinationLabel(PlanetTile tile)
        {
            if (!tile.Valid)
            {
                return "?";
            }

            if (Find.WorldObjects != null)
            {
                foreach (WorldObject obj in Find.WorldObjects.ObjectsAt(tile))
                {
                    if (obj != null && obj.def != null && obj.def.validLaunchTarget)
                    {
                        return obj.LabelCap;
                    }
                }
            }

            Tile gridTile = Find.WorldGrid[tile];
            if (gridTile != null && gridTile.PrimaryBiome != null)
            {
                return string.Format("{0} ({1})", gridTile.PrimaryBiome.LabelCap, tile);
            }

            return tile.ToString();
        }

        // Forwarding methods retained for backwards/test compatibility with ScheduledCargoReconciler.
        public static bool IsItemAvailableOnMap(Thing t, Map map)
        {
            return ScheduledCargoReconciler.IsItemAvailableOnMap(t, map);
        }

        public static void SanitizeScheduledLeftToLoad(List<CompTransporter> group, Map map)
        {
            ScheduledCargoReconciler.SanitizeScheduledLeftToLoad(group, map);
        }

        internal static bool SameKind(Thing a, Thing b)
        {
            return ScheduledCargoReconciler.SameKind(a, b);
        }

        public static int CountAvailable(Thing sample, Map map)
        {
            return ScheduledCargoReconciler.CountAvailable(sample, map);
        }
    }
}
