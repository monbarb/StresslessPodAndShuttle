using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LaunchScheduler
{
    /// <summary>
    /// Shared mass-accounting helpers used by pod packing, pre-launch overweight balancing,
    /// planned pawn upkeep, and quick-board lane distribution.
    /// </summary>
    public static class TransporterMassUtility
    {
        public const float MassEpsilon = 0.01f;
        public const float UnitMassEpsilon = 0.0001f;

        private static readonly FieldInfo MassUsageDirtyField =
            AccessTools.Field(typeof(CompTransporter), "massUsageDirty");

        private static bool warnedMissingMassDirtyField;

        private static readonly List<Thing> SingleThingScratch = new List<Thing>(1);
        private static readonly List<Thing> ContainerScratch = new List<Thing>(32);

        /// <summary>
        /// Computes a pawn's full transport mass (body + apparel + inventory), matching RimWorld's
        /// transporter loading dialog.
        /// </summary>
        public static float GetPawnMass(Pawn pawn, IgnorePawnsInventoryMode inventoryMode)
        {
            if (pawn == null)
            {
                return 0f;
            }
            SingleThingScratch.Clear();
            SingleThingScratch.Add(pawn);
            try
            {
                return CollectionsMassCalculator.MassUsage(SingleThingScratch, inventoryMode, includePawnsMass: true);
            }
            finally
            {
                SingleThingScratch.Clear();
            }
        }

        /// <summary>
        /// Computes a transporter's current inner-container mass fresh (ignoring CompTransporter's cached
        /// MassUsage, which is not invalidated when items leave a boarded pawn's inventory).
        /// </summary>
        public static float GetContainerMassFresh(CompTransporter pod, IgnorePawnsInventoryMode inventoryMode)
        {
            if (pod == null || pod.innerContainer == null || pod.innerContainer.Count == 0)
            {
                return 0f;
            }
            ContainerScratch.Clear();
            for (int i = 0; i < pod.innerContainer.Count; i++)
            {
                Thing t = pod.innerContainer[i];
                if (t != null)
                {
                    ContainerScratch.Add(t);
                }
            }
            try
            {
                return CollectionsMassCalculator.MassUsage(ContainerScratch, inventoryMode, includePawnsMass: true);
            }
            finally
            {
                ContainerScratch.Clear();
            }
        }

        /// <summary>
        /// Computes the total mass of all items and pawns remaining in a transporter's leftToLoad list,
        /// accurately accounting for multi-pawn transferables and pawn gear/inventory.
        /// </summary>
        public static float GetPlannedLeftToLoadMass(CompTransporter pod, IgnorePawnsInventoryMode pawnInventoryMode)
        {
            if (pod == null || pod.leftToLoad == null)
            {
                return 0f;
            }
            float total = 0f;
            for (int i = 0; i < pod.leftToLoad.Count; i++)
            {
                TransferableOneWay tr = pod.leftToLoad[i];
                if (tr == null || tr.CountToTransfer <= 0 || !tr.HasAnyThing)
                {
                    continue;
                }
                if (tr.AnyThing is Pawn)
                {
                    int remaining = tr.CountToTransfer;
                    if (tr.things != null)
                    {
                        for (int j = 0; j < tr.things.Count && remaining > 0; j++)
                        {
                            Pawn p = tr.things[j] as Pawn;
                            if (p != null)
                            {
                                total += GetPawnMass(p, pawnInventoryMode);
                                remaining--;
                            }
                        }
                    }
                    if (remaining > 0)
                    {
                        Pawn fallback = tr.AnyThing as Pawn;
                        total += GetPawnMass(fallback, pawnInventoryMode) * remaining;
                    }
                }
                else
                {
                    total += tr.AnyThing.GetStatValue(StatDefOf.Mass) * tr.CountToTransfer;
                }
            }
            return total;
        }

        /// <summary>
        /// Computes current innerContainer mass plus all queued leftToLoad mass for a transporter.
        /// </summary>
        public static float GetTotalPlannedMass(CompTransporter pod, IgnorePawnsInventoryMode pawnInventoryMode)
        {
            if (pod == null)
            {
                return 0f;
            }
            float used = GetContainerMassFresh(pod, pawnInventoryMode);
            used += GetPlannedLeftToLoadMass(pod, pawnInventoryMode);
            return used;
        }

        /// <summary>
        /// Invalidates CompTransporter's cached massUsageDirty flag after direct container mutations.
        /// </summary>
        public static void MarkMassUsageDirty(CompTransporter pod)
        {
            if (pod == null)
            {
                return;
            }
            if (MassUsageDirtyField != null)
            {
                MassUsageDirtyField.SetValue(pod, true);
            }
            else if (!warnedMissingMassDirtyField)
            {
                warnedMissingMassDirtyField = true;
                Log.Warning("[LaunchScheduler] CompTransporter.massUsageDirty field not found; mass cache invalidation skipped.");
            }
        }
    }
}
