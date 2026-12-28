using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LaunchScheduler
{
    /// <summary>
    /// Hooks Building spawn/despawn (avoiding global ThingWithComps overhead on items/pawns/plants)
    /// to release in-flight landing pad reservations, trigger pad cargo auto-unload, and clean up
    /// per-shuttle unload tracking dictionaries.
    /// </summary>
    [HarmonyPatch]
    public static class ShuttleArrivalLifecyclePatch
    {
        [HarmonyPatch(typeof(Building), "SpawnSetup", new[] { typeof(Map), typeof(bool) })]
        [HarmonyPostfix]
        public static void Building_SpawnSetup_Postfix(Building __instance, Map map, bool respawningAfterLoad)
        {
            if (respawningAfterLoad || __instance == null || map == null || __instance.Faction != Faction.OfPlayer)
            {
                return;
            }
            CompShuttle shuttle = __instance.GetComp<CompShuttle>();
            if (shuttle == null)
            {
                return;
            }

            if (LaunchScheduleManager.Current != null)
            {
                LaunchScheduleManager.Current.ReleaseInFlightReservationAt(
                    map.Tile,
                    __instance.Position,
                    __instance.def.size,
                    __instance.Rotation);
            }

            LandingMarkerMapComponent markerComp = map.GetComponent<LandingMarkerMapComponent>();
            if (markerComp != null && markerComp.ShouldAutoUnloadAt(__instance.Position, __instance.def.size, __instance.Rotation))
            {
                ShuttleInstantUnloadPatch.MarkAutoUnloadCargo(__instance.thingIDNumber);
            }
            ShuttleInstantUnloadPatch.MarkArrived(__instance.thingIDNumber);
        }

        [HarmonyPatch(typeof(Building), "DeSpawn", new[] { typeof(DestroyMode) })]
        [HarmonyPrefix]
        public static void Building_DeSpawn_Prefix(Building __instance)
        {
            if (__instance != null && __instance.GetComp<CompShuttle>() != null)
            {
                ShuttleInstantUnloadPatch.ForgetShuttle(__instance.thingIDNumber);
            }
        }
    }

    /// <summary>
    /// Hooks vanilla ShipJob_Unload so when "Disembark all at once" is enabled, all humanlike pawns
    /// disembark together in one tick via vanilla's ShipJob_Unload.UnloadThingFromShuttle.
    /// </summary>
    [HarmonyPatch(typeof(ShipJob_Unload), "TryStart")]
    public static class ShipJobUnloadTryStartInstantPatch
    {
        [HarmonyPostfix]
        public static void Postfix(ShipJob_Unload __instance, bool __result)
        {
            if (__result)
            {
                ShuttleInstantUnloadPatch.UnloadAllHumanlikesFromShipJob(__instance);
            }
        }
    }

    [HarmonyPatch(typeof(ShipJob_Unload), "Drop")]
    public static class ShipJobUnloadDropInstantPatch
    {
        [HarmonyPrefix]
        public static void Prefix(ShipJob_Unload __instance)
        {
            ShuttleInstantUnloadPatch.UnloadAllHumanlikesFromShipJob(__instance);
        }
    }

    /// <summary>
    /// Handles per-pad automatic cargo unloading and optional instant humanlike disembark on arrival
    /// for player-controlled shuttles.
    /// </summary>
    [HarmonyPatch(typeof(CompTransporter), "CompTick")]
    public static class ShuttleInstantUnloadPatch
    {
        private const int CargoAutoUnloadWindowTicks = 60;
        private const int ArrivalDisembarkWindowTicks = 300;

        private static readonly Dictionary<int, int> PendingArrivalTicks = new Dictionary<int, int>();
        private static readonly Dictionary<int, int> PendingCargoUnloadTicks = new Dictionary<int, int>();

        private static readonly FieldInfo DroppedThingsField = AccessTools.Field(typeof(ShipJob_Unload), "droppedThings");
        private static readonly FieldInfo UnforbidAllField = AccessTools.Field(typeof(ShipJob_Unload), "unforbidAll");

        public static void ClearRuntimeCaches()
        {
            PendingArrivalTicks.Clear();
            PendingCargoUnloadTicks.Clear();
        }

        public static void ForgetShuttle(int thingId)
        {
            PendingArrivalTicks.Remove(thingId);
            PendingCargoUnloadTicks.Remove(thingId);
        }

        public static void MarkAutoUnloadCargo(int thingId)
        {
            PendingCargoUnloadTicks[thingId] = CargoAutoUnloadWindowTicks;
        }

        public static void MarkArrived(int thingId)
        {
            if (LaunchSchedulerModEntry.Settings == null || !LaunchSchedulerModEntry.Settings.shuttleInstantUnloadAll)
            {
                return;
            }
            PendingArrivalTicks[thingId] = ArrivalDisembarkWindowTicks;
        }

        public static void UnloadAllHumanlikesFromShipJob(ShipJob_Unload job)
        {
            if (LaunchSchedulerModEntry.Settings == null || !LaunchSchedulerModEntry.Settings.shuttleInstantUnloadAll)
            {
                return;
            }
            if (job == null || job.transportShip == null || !job.transportShip.ShipExistsAndIsSpawned)
            {
                return;
            }
            TransportShip ship = job.transportShip;
            if (ship.shipThing == null || ship.shipThing.Faction != Faction.OfPlayer)
            {
                return;
            }
            CompTransporter ct = ship.TransporterComp;
            if (ct == null || ct.innerContainer == null || ct.innerContainer.Count == 0)
            {
                return;
            }

            List<Pawn> toDrop = CollectHumanlikes(ct.innerContainer);
            if (toDrop.Count == 0)
            {
                return;
            }

            List<Thing> droppedThings = DroppedThingsField != null ? DroppedThingsField.GetValue(job) as List<Thing> : null;
            bool unforbidAll = UnforbidAllField != null && (bool)UnforbidAllField.GetValue(job);

            for (int i = 0; i < toDrop.Count; i++)
            {
                Pawn p = toDrop[i];
                if (p != null && ct.innerContainer.Contains(p))
                {
                    ShipJob_Unload.UnloadThingFromShuttle(ship, p, droppedThings, unforbidAll);
                }
            }
            PendingArrivalTicks.Remove(ship.shipThing.thingIDNumber);
        }

        [HarmonyPostfix]
        public static void Postfix(CompTransporter __instance)
        {
            if (__instance == null
                || __instance.Shuttle == null
                || __instance.parent == null
                || !__instance.parent.Spawned
                || __instance.parent.Faction != Faction.OfPlayer
                || __instance.innerContainer == null)
            {
                return;
            }

            int id = __instance.parent.thingIDNumber;
            bool hasCargoTimer = PendingCargoUnloadTicks.Count > 0 && PendingCargoUnloadTicks.ContainsKey(id);
            bool hasArrivalTimer = PendingArrivalTicks.Count > 0 && PendingArrivalTicks.ContainsKey(id);
            if (!hasCargoTimer && !hasArrivalTimer)
            {
                return;
            }

            bool isScheduled = __instance.groupID >= 0
                && LaunchScheduleManager.Current != null
                && LaunchScheduleManager.Current.HasSchedule(__instance.groupID);
            bool hasPendingLoad = HasPendingLoad(__instance);

            if (hasCargoTimer)
            {
                int cargoTicksLeft = PendingCargoUnloadTicks[id];
                if (!isScheduled && !hasPendingLoad && CountCargoItems(__instance.innerContainer) > 0)
                {
                    PendingCargoUnloadTicks.Remove(id);
                    DropAllCargoItems(__instance);
                }
                else if (cargoTicksLeft <= 1)
                {
                    PendingCargoUnloadTicks.Remove(id);
                }
                else
                {
                    PendingCargoUnloadTicks[id] = cargoTicksLeft - 1;
                }
            }

            if (hasArrivalTimer)
            {
                if (LaunchSchedulerModEntry.Settings == null || !LaunchSchedulerModEntry.Settings.shuttleInstantUnloadAll)
                {
                    PendingArrivalTicks.Remove(id);
                    return;
                }

                int ticksLeft = PendingArrivalTicks[id];
                if (!isScheduled && !hasPendingLoad && HasAnyHumanlike(__instance.innerContainer))
                {
                    PendingArrivalTicks.Remove(id);
                    DropAllHumanlikes(__instance);
                }
                else if (ticksLeft <= 1)
                {
                    PendingArrivalTicks.Remove(id);
                }
                else
                {
                    PendingArrivalTicks[id] = ticksLeft - 1;
                }
            }
        }

        private static bool HasPendingLoad(CompTransporter transporter)
        {
            if (transporter.leftToLoad == null)
            {
                return false;
            }
            for (int i = 0; i < transporter.leftToLoad.Count; i++)
            {
                TransferableOneWay tr = transporter.leftToLoad[i];
                if (tr != null && tr.CountToTransfer > 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool HasAnyHumanlike(ThingOwner container)
        {
            for (int i = 0; i < container.Count; i++)
            {
                Pawn p = container[i] as Pawn;
                if (p != null && p.RaceProps != null && p.RaceProps.Humanlike)
                {
                    return true;
                }
            }
            return false;
        }

        private static List<Pawn> CollectHumanlikes(ThingOwner container)
        {
            List<Pawn> result = new List<Pawn>();
            for (int i = 0; i < container.Count; i++)
            {
                Pawn p = container[i] as Pawn;
                if (p != null && p.RaceProps != null && p.RaceProps.Humanlike)
                {
                    result.Add(p);
                }
            }
            return result;
        }

        private static int CountCargoItems(ThingOwner container)
        {
            int count = 0;
            for (int i = 0; i < container.Count; i++)
            {
                if (!(container[i] is Pawn))
                {
                    count++;
                }
            }
            return count;
        }

        private static IntVec3 GetDropCell(Thing parent)
        {
            return parent.def.hasInteractionCell ? parent.InteractionCell : parent.Position;
        }

        private static void DropAllCargoItems(CompTransporter transporter)
        {
            Map map = transporter.parent.Map;
            if (map == null)
            {
                return;
            }
            IntVec3 dropCell = GetDropCell(transporter.parent);
            List<Thing> toDrop = new List<Thing>();
            for (int i = 0; i < transporter.innerContainer.Count; i++)
            {
                Thing t = transporter.innerContainer[i];
                if (t != null && !(t is Pawn))
                {
                    toDrop.Add(t);
                }
            }
            for (int i = 0; i < toDrop.Count; i++)
            {
                Thing dropped;
                transporter.innerContainer.TryDrop(toDrop[i], dropCell, map, ThingPlaceMode.Near, out dropped);
            }
        }

        private static void DropAllHumanlikes(CompTransporter transporter)
        {
            Map map = transporter.parent.Map;
            if (map == null)
            {
                return;
            }
            List<Pawn> toDrop = CollectHumanlikes(transporter.innerContainer);
            if (toDrop.Count == 0)
            {
                return;
            }

            TransportShip ship = transporter.Shuttle != null ? transporter.Shuttle.shipParent : null;
            if (ship != null && ship.ShipExistsAndIsSpawned)
            {
                for (int i = 0; i < toDrop.Count; i++)
                {
                    if (transporter.innerContainer.Contains(toDrop[i]))
                    {
                        ShipJob_Unload.UnloadThingFromShuttle(ship, toDrop[i], null, false);
                    }
                }
                return;
            }

            IntVec3 dropCell = GetDropCell(transporter.parent);
            for (int i = 0; i < toDrop.Count; i++)
            {
                Thing dropped;
                transporter.innerContainer.TryDrop(toDrop[i], dropCell, map, ThingPlaceMode.Near, out dropped);
            }
        }
    }
}
