using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace LaunchScheduler
{
    /// <summary>
    /// Reconciles leftToLoad entries for scheduled launches against items physically available on the map:
    /// - Adopts split/dropped matching stacks on the ground so haulers do not stall.
    /// - Shrinks or removes entries only when items were truly consumed/destroyed (counting ground stacks,
    ///   storage containers, carried items, and inventories of boarding/loading pawns).
    /// </summary>
    public static class ScheduledCargoReconciler
    {
        private static readonly HashSet<Thing> ListedThingScratch = new HashSet<Thing>();
        private static readonly List<Thing> StorageHeldScratch = new List<Thing>(32);

        /// <summary>
        /// Checks whether an item is physically available on the map (spawned on ground or held in hands).
        /// </summary>
        public static bool IsItemAvailableOnMap(Thing t, Map map)
        {
            if (t == null || t.Destroyed || map == null)
            {
                return false;
            }
            if (t.Spawned && t.Map == map)
            {
                return true;
            }
            Pawn_CarryTracker carry = t.ParentHolder as Pawn_CarryTracker;
            if (carry != null && carry.pawn != null && carry.pawn.Spawned && carry.pawn.Map == map && !carry.pawn.Dead)
            {
                return true;
            }
            return false;
        }

        /// <summary>
        /// Removes or clamps leftToLoad entries whose items/pawns were consumed, drunk, eaten,
        /// or destroyed mid-loading so scheduled pods/shuttles never stall forever.
        /// Scans storage buildings and pawns at most once per call across all queued kinds.
        /// </summary>
        public static void SanitizeScheduledLeftToLoad(List<CompTransporter> group, Map map)
        {
            if (group == null || map == null)
            {
                return;
            }

            List<List<TransferableOneWay>> kinds = new List<List<TransferableOneWay>>();
            for (int g = 0; g < group.Count; g++)
            {
                CompTransporter comp = group[g];
                if (comp == null || comp.leftToLoad == null || comp.leftToLoad.Count == 0)
                {
                    continue;
                }

                for (int i = comp.leftToLoad.Count - 1; i >= 0; i--)
                {
                    TransferableOneWay tr = comp.leftToLoad[i];
                    if (tr == null || tr.CountToTransfer <= 0 || tr.things == null || tr.things.Count == 0)
                    {
                        comp.leftToLoad.RemoveAt(i);
                        continue;
                    }

                    if (tr.AnyThing is Pawn)
                    {
                        bool anyAliveOnMap = false;
                        for (int j = 0; j < tr.things.Count; j++)
                        {
                            Pawn p = tr.things[j] as Pawn;
                            // A baby/downed pawn being carried has p.Spawned == false while p.MapHeld == map.
                            if (p != null && !p.Destroyed && !p.Dead && (p.MapHeld == map || IsItemAvailableOnMap(p, map)))
                            {
                                anyAliveOnMap = true;
                                break;
                            }
                        }

                        if (!anyAliveOnMap)
                        {
                            tr.AdjustTo(0);
                            comp.leftToLoad.RemoveAt(i);
                        }
                        continue;
                    }

                    List<TransferableOneWay> kind = null;
                    for (int k = 0; k < kinds.Count; k++)
                    {
                        if (SameKind(kinds[k][0].AnyThing, tr.AnyThing))
                        {
                            kind = kinds[k];
                            break;
                        }
                    }
                    if (kind == null)
                    {
                        kind = new List<TransferableOneWay>();
                        kinds.Add(kind);
                    }
                    kind.Add(tr);
                }
            }

            if (kinds.Count == 0)
            {
                return;
            }

            int kindCount = kinds.Count;
            Thing[] samples = new Thing[kindCount];
            int[] wantedByKind = new int[kindCount];
            int[] availableByKind = new int[kindCount];
            HashSet<ThingDef> wantedDefs = new HashSet<ThingDef>();

            for (int k = 0; k < kindCount; k++)
            {
                List<TransferableOneWay> entries = kinds[k];
                Thing sample = entries[0].AnyThing;
                samples[k] = sample;
                int wanted = 0;
                for (int i = 0; i < entries.Count; i++)
                {
                    wanted += entries[i].CountToTransfer;
                }
                wantedByKind[k] = wanted;
                if (sample != null && sample.def != null)
                {
                    wantedDefs.Add(sample.def);
                }
                AdoptOrphans(entries, map, wanted);
            }

            // 1) Ground stacks (per distinct sample def)
            for (int k = 0; k < kindCount; k++)
            {
                Thing sample = samples[k];
                if (sample == null || sample.def == null)
                {
                    continue;
                }
                List<Thing> onMap = map.listerThings.ThingsOfDef(sample.def);
                for (int i = 0; i < onMap.Count; i++)
                {
                    Thing t = onMap[i];
                    if (t != null && !t.Destroyed && t.Spawned && SameKind(sample, t))
                    {
                        availableByKind[k] += t.stackCount;
                    }
                }
            }

            // 2) Single pass over storage buildings (supports Adaptive Storage / NeatStorage / Deep Storage
            //    while excluding non-storage holders like biosculpters, growth vats, and gene banks).
            if (AnyKindShort(availableByKind, wantedByKind))
            {
                List<Building> buildings = map.listerBuildings.allBuildingsColonist;
                for (int i = 0; i < buildings.Count; i++)
                {
                    Building b = buildings[i];
                    if (!IsStorageHolderBuilding(b))
                    {
                        continue;
                    }
                    IThingHolder holder = b as IThingHolder;
                    StorageHeldScratch.Clear();
                    ThingOwnerUtility.GetAllThingsRecursively(holder, StorageHeldScratch, false);
                    for (int j = 0; j < StorageHeldScratch.Count; j++)
                    {
                        Thing t = StorageHeldScratch[j];
                        if (t == null || t.Destroyed || t.Spawned || !wantedDefs.Contains(t.def))
                        {
                            continue;
                        }
                        for (int k = 0; k < kindCount; k++)
                        {
                            if (availableByKind[k] < wantedByKind[k] && SameKind(samples[k], t))
                            {
                                availableByKind[k] += t.stackCount;
                                break;
                            }
                        }
                    }
                }
                StorageHeldScratch.Clear();
            }

            // 3) Single pass over spawned pawns (carried items + inventories of boarding/loading pawns).
            if (AnyKindShort(availableByKind, wantedByKind))
            {
                LaunchScheduleManager mgr = LaunchScheduleManager.Current;
                IReadOnlyList<Pawn> pawns = map.mapPawns.AllPawnsSpawned;
                for (int p = 0; p < pawns.Count; p++)
                {
                    Pawn pawn = pawns[p];
                    if (pawn == null || pawn.Dead)
                    {
                        continue;
                    }
                    Thing carried = pawn.carryTracker != null ? pawn.carryTracker.CarriedThing : null;
                    if (carried != null && !carried.Destroyed && wantedDefs.Contains(carried.def))
                    {
                        for (int k = 0; k < kindCount; k++)
                        {
                            if (availableByKind[k] < wantedByKind[k] && SameKind(samples[k], carried))
                            {
                                availableByKind[k] += carried.stackCount;
                                break;
                            }
                        }
                    }
                    if (pawn.inventory != null
                        && pawn.inventory.innerContainer.Count > 0
                        && (IsLoadingTransporters(pawn) || (mgr != null && mgr.IsPlannedForScheduledLaunch(pawn))))
                    {
                        ThingOwner<Thing> inv = pawn.inventory.innerContainer;
                        for (int j = 0; j < inv.Count; j++)
                        {
                            Thing invThing = inv[j];
                            if (invThing == null || invThing.Destroyed || !wantedDefs.Contains(invThing.def))
                            {
                                continue;
                            }
                            for (int k = 0; k < kindCount; k++)
                            {
                                if (availableByKind[k] < wantedByKind[k] && SameKind(samples[k], invThing))
                                {
                                    availableByKind[k] += invThing.stackCount;
                                    break;
                                }
                            }
                        }
                    }
                }
            }

            // 4) Clamp any kind whose available supply fell below wanted, then prune zeroed entries once.
            bool anyClamped = false;
            for (int k = 0; k < kindCount; k++)
            {
                if (availableByKind[k] >= wantedByKind[k])
                {
                    continue;
                }
                List<TransferableOneWay> entries = kinds[k];
                int left = availableByKind[k];
                for (int i = 0; i < entries.Count; i++)
                {
                    TransferableOneWay tr = entries[i];
                    int keep = Mathf.Min(tr.CountToTransfer, left);
                    left -= keep;
                    if (keep < tr.CountToTransfer)
                    {
                        tr.AdjustTo(keep);
                        anyClamped = true;
                    }
                }
            }

            if (anyClamped)
            {
                for (int g = 0; g < group.Count; g++)
                {
                    CompTransporter comp = group[g];
                    if (comp != null && comp.leftToLoad != null)
                    {
                        comp.leftToLoad.RemoveAll(t => t != null && t.CountToTransfer <= 0);
                    }
                }
            }
        }

        private static bool AnyKindShort(int[] available, int[] wanted)
        {
            for (int i = 0; i < available.Length; i++)
            {
                if (available[i] < wanted[i])
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsStorageHolderBuilding(Building b)
        {
            if (b == null || b.Destroyed || !b.Spawned)
            {
                return false;
            }
            if (!(b is IThingHolder))
            {
                return false;
            }
            if (!(b is IStoreSettingsParent) && !(b is ISlotGroupParent))
            {
                return false;
            }
            if (b is Building_NutrientPasteDispenser)
            {
                return false;
            }
            if (b.TryGetComp<CompTransporter>() != null)
            {
                return false;
            }
            return true;
        }

        /// <summary>
        /// Vanilla haulers only fetch exact Things listed in tr.things. When a hauler puts down part of
        /// a stack (e.g. drafted mid-haul), that split stack is a new Thing not on the list. If listed
        /// Things on the map are insufficient, adopt other non-forbidden matching stacks on the map.
        /// </summary>
        private static void AdoptOrphans(List<TransferableOneWay> entries, Map map, int wanted)
        {
            Thing sample = entries[0].AnyThing;
            if (sample == null || sample.def == null)
            {
                return;
            }

            ListedThingScratch.Clear();
            int listed = 0;
            for (int i = 0; i < entries.Count; i++)
            {
                List<Thing> things = entries[i].things;
                if (things == null)
                {
                    continue;
                }
                for (int j = 0; j < things.Count; j++)
                {
                    Thing t = things[j];
                    if (t != null && ListedThingScratch.Add(t) && IsItemAvailableOnMap(t, map))
                    {
                        listed += t.stackCount;
                    }
                }
            }
            if (listed >= wanted)
            {
                ListedThingScratch.Clear();
                return;
            }

            List<Thing> onMap = map.listerThings.ThingsOfDef(sample.def);
            for (int i = 0; i < onMap.Count && listed < wanted; i++)
            {
                Thing t = onMap[i];
                if (t == null || t.Destroyed || !t.Spawned || t.IsForbidden(Faction.OfPlayer) || !SameKind(sample, t))
                {
                    continue;
                }
                if (!ListedThingScratch.Add(t))
                {
                    continue;
                }
                for (int e = 0; e < entries.Count; e++)
                {
                    entries[e].things.Add(t);
                }
                listed += t.stackCount;
            }
            ListedThingScratch.Clear();
        }

        internal static bool SameKind(Thing a, Thing b)
        {
            if (a == null || b == null)
            {
                return false;
            }
            if (a.def != b.def)
            {
                return false;
            }
            // A load list can retain a Thing reference that already merged into a pod stack (Destroyed).
            // TransferAsOne rejects destroyed Things, so fall back to Stuff + Quality comparison.
            if (a.Destroyed || b.Destroyed)
            {
                if (a.Stuff != b.Stuff)
                {
                    return false;
                }
                QualityCategory qa, qb;
                if (a.TryGetQuality(out qa) && b.TryGetQuality(out qb) && qa != qb)
                {
                    return false;
                }
                return true;
            }
            return TransferableUtility.TransferAsOne(a, b, TransferAsOneMode.PodsOrCaravanPacking);
        }

        /// <summary>
        /// Counts how many items of this kind exist on the map and can still enter pods: on ground,
        /// inside storage buildings, in a pawn's hands, or in the inventory of a boarding/loading pawn.
        /// </summary>
        public static int CountAvailable(Thing sample, Map map)
        {
            if (sample == null || sample.def == null || map == null)
            {
                return 0;
            }

            int count = 0;
            List<Thing> onMap = map.listerThings.ThingsOfDef(sample.def);
            for (int i = 0; i < onMap.Count; i++)
            {
                Thing t = onMap[i];
                if (t != null && !t.Destroyed && t.Spawned && SameKind(sample, t))
                {
                    count += t.stackCount;
                }
            }

            List<Building> buildings = map.listerBuildings.allBuildingsColonist;
            for (int i = 0; i < buildings.Count; i++)
            {
                Building b = buildings[i];
                if (!IsStorageHolderBuilding(b))
                {
                    continue;
                }
                StorageHeldScratch.Clear();
                ThingOwnerUtility.GetAllThingsRecursively((IThingHolder)b, StorageHeldScratch, false);
                for (int j = 0; j < StorageHeldScratch.Count; j++)
                {
                    Thing t = StorageHeldScratch[j];
                    if (t != null && !t.Destroyed && !t.Spawned && t.def == sample.def && SameKind(sample, t))
                    {
                        count += t.stackCount;
                    }
                }
            }
            StorageHeldScratch.Clear();

            LaunchScheduleManager mgr = LaunchScheduleManager.Current;
            IReadOnlyList<Pawn> pawns = map.mapPawns.AllPawnsSpawned;
            for (int p = 0; p < pawns.Count; p++)
            {
                Pawn pawn = pawns[p];
                if (pawn == null || pawn.Dead)
                {
                    continue;
                }
                Thing carried = pawn.carryTracker != null ? pawn.carryTracker.CarriedThing : null;
                if (carried != null && SameKind(sample, carried))
                {
                    count += carried.stackCount;
                }
                if (pawn.inventory != null
                    && pawn.inventory.innerContainer.Count > 0
                    && (IsLoadingTransporters(pawn) || (mgr != null && mgr.IsPlannedForScheduledLaunch(pawn))))
                {
                    ThingOwner<Thing> inv = pawn.inventory.innerContainer;
                    for (int j = 0; j < inv.Count; j++)
                    {
                        if (SameKind(sample, inv[j]))
                        {
                            count += inv[j].stackCount;
                        }
                    }
                }
            }
            return count;
        }

        private static bool IsLoadingTransporters(Pawn pawn)
        {
            Job job = pawn.CurJob;
            if (job == null || job.def == null || job.def.defName == null)
            {
                return false;
            }
            if (job.def == JobDefOf.HaulToTransporter)
            {
                return true;
            }
            string n = job.def.defName;
            return n.IndexOf("Transporter", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("BulkLoad", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
