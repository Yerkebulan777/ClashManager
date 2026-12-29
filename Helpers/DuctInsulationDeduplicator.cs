using System;
using System.Collections.Generic;

namespace ClashManager.Helpers
{
    internal enum DuctLayerRole
    {
        None = 0,
        DuctLining = 1,
        DuctHost = 2,
        DuctInsulation = 3
    }

    internal sealed class ClashElementSnapshot
    {
        public string ElementKey { get; set; }
        public string SourceFile { get; set; }
        public DuctLayerRole Role { get; set; }
        public string SystemName { get; set; }
        public string SystemAbbreviation { get; set; }
        public Bounds3D Bounds { get; set; }
    }

    internal sealed class ClashPairSnapshot
    {
        public ClashElementSnapshot SideA { get; set; }
        public ClashElementSnapshot SideB { get; set; }
        public bool IsResolved { get; set; }
    }

    /// <summary>
    /// Identifies inner duct/lining clashes that duplicate an outer duct insulation clash
    /// against the same counterpart element, keeping only the larger outer layer.
    /// </summary>
    internal static class DuctInsulationDeduplicator
    {
        public const double ContainmentToleranceMm = 15.0;
        public const double MinOuterGrowthMm = 1.0;
        public const double MaxAxisGrowthMm = 400.0;

        private static readonly Dictionary<string, DuctLayerRole> CategoryRoles = new Dictionary<string, DuctLayerRole>(StringComparer.OrdinalIgnoreCase)
        {
            ["Материалы изоляции воздуховодов"] = DuctLayerRole.DuctInsulation,
            ["Изоляция воздуховодов"] = DuctLayerRole.DuctInsulation,
            ["Duct Insulations"] = DuctLayerRole.DuctInsulation,
            ["Duct Insulation"] = DuctLayerRole.DuctInsulation,
            ["OST_DuctInsulations"] = DuctLayerRole.DuctInsulation,

            ["Внутренняя изоляция воздуховодов"] = DuctLayerRole.DuctLining,
            ["Материалы внутренней изоляции воздуховодов"] = DuctLayerRole.DuctLining,
            ["Duct Linings"] = DuctLayerRole.DuctLining,
            ["Duct Lining"] = DuctLayerRole.DuctLining,
            ["OST_DuctLinings"] = DuctLayerRole.DuctLining,

            ["Воздуховоды"] = DuctLayerRole.DuctHost,
            ["Воздуховод"] = DuctLayerRole.DuctHost,
            ["Соединительные детали воздуховодов"] = DuctLayerRole.DuctHost,
            ["Гибкие воздуховоды"] = DuctLayerRole.DuctHost,
            ["Арматура воздуховодов"] = DuctLayerRole.DuctHost,
            ["Ducts"] = DuctLayerRole.DuctHost,
            ["Duct"] = DuctLayerRole.DuctHost,
            ["Duct Fittings"] = DuctLayerRole.DuctHost,
            ["Duct Fitting"] = DuctLayerRole.DuctHost,
            ["Flex Ducts"] = DuctLayerRole.DuctHost,
            ["Flex Duct"] = DuctLayerRole.DuctHost,
            ["Duct Accessories"] = DuctLayerRole.DuctHost,
            ["Duct Accessory"] = DuctLayerRole.DuctHost,
            ["OST_DuctCurves"] = DuctLayerRole.DuctHost,
            ["OST_DuctFitting"] = DuctLayerRole.DuctHost,
            ["OST_FlexDuctCurves"] = DuctLayerRole.DuctHost,
            ["OST_DuctAccessory"] = DuctLayerRole.DuctHost
        };

        public static DuctLayerRole ClassifyCategory(string category)
        {
            return !string.IsNullOrWhiteSpace(category) && CategoryRoles.TryGetValue(category.Trim(), out DuctLayerRole role)
                ? role
                : DuctLayerRole.None;
        }

        // Fixed arity avoids allocating a params array on every clashing element.
        public static DuctLayerRole ClassifyCategory(string first, string second, string third, string fourth, string fifth)
        {
            DuctLayerRole role = ClassifyCategory(first);
            if (role != DuctLayerRole.None) return role;
            role = ClassifyCategory(second);
            if (role != DuctLayerRole.None) return role;
            role = ClassifyCategory(third);
            if (role != DuctLayerRole.None) return role;
            role = ClassifyCategory(fourth);
            return role != DuctLayerRole.None ? role : ClassifyCategory(fifth);
        }


        public static DuctLayerRole ClassifyCategory(params string[] candidates)
        {
            if (candidates != null)
            {
                foreach (string candidate in candidates)
                {
                    DuctLayerRole role = ClassifyCategory(candidate);
                    if (role != DuctLayerRole.None)
                    {
                        return role;
                    }
                }
            }

            return DuctLayerRole.None;
        }

        public static bool EnclosesAsOuterLayer(ClashElementSnapshot outer, ClashElementSnapshot inner)
        {
            if (outer == null || inner == null || inner.Role == DuctLayerRole.None || outer.Role <= inner.Role)
            {
                return false;
            }

            if (!string.IsNullOrEmpty(outer.ElementKey)
                && string.Equals(outer.ElementKey, inner.ElementKey, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (Differs(outer.SourceFile, inner.SourceFile)
                || Differs(outer.SystemName, inner.SystemName)
                || Differs(outer.SystemAbbreviation, inner.SystemAbbreviation))
            {
                return false;
            }

            if (outer.Bounds.Kind != Bounds3DKind.Valid || inner.Bounds.Kind != Bounds3DKind.Valid)
            {
                return false;
            }

            if (outer.Bounds.MinX - ContainmentToleranceMm > inner.Bounds.MinX
                || inner.Bounds.MaxX > outer.Bounds.MaxX + ContainmentToleranceMm
                || outer.Bounds.MinY - ContainmentToleranceMm > inner.Bounds.MinY
                || inner.Bounds.MaxY > outer.Bounds.MaxY + ContainmentToleranceMm
                || outer.Bounds.MinZ - ContainmentToleranceMm > inner.Bounds.MinZ
                || inner.Bounds.MaxZ > outer.Bounds.MaxZ + ContainmentToleranceMm)
            {
                return false;
            }

            double dx = outer.Bounds.SizeX - inner.Bounds.SizeX;
            double dy = outer.Bounds.SizeY - inner.Bounds.SizeY;
            double dz = outer.Bounds.SizeZ - inner.Bounds.SizeZ;

            if (dx > MaxAxisGrowthMm || dy > MaxAxisGrowthMm || dz > MaxAxisGrowthMm
                || Math.Max(dx, Math.Max(dy, dz)) < MinOuterGrowthMm)
            {
                return false;
            }

            double outerVol = outer.Bounds.Volume;
            double innerVol = inner.Bounds.Volume;
            return (outerVol > 0.0 || innerVol > 0.0) ? outerVol > innerVol : dx + dy + dz >= MinOuterGrowthMm;
        }

        public static HashSet<int> FindDuplicateIndices(IReadOnlyList<ClashPairSnapshot> pairs)
        {
            HashSet<int> duplicates = new HashSet<int>();
            if (pairs == null || pairs.Count < 2)
            {
                return duplicates;
            }

            var byCounterpart = new Dictionary<string, List<(int Index, ClashElementSnapshot Element, bool IsResolved)>>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < pairs.Count; i++)
            {
                ClashPairSnapshot pair = pairs[i];
                if (pair == null)
                {
                    continue;
                }

                bool addedSelfPair = false;
                if (pair.SideA != null && pair.SideA.Role != DuctLayerRole.None && !string.IsNullOrEmpty(pair.SideB?.ElementKey))
                {
                    AddCandidate(byCounterpart, pair.SideB.ElementKey, (i, pair.SideA, pair.IsResolved));
                    addedSelfPair = string.Equals(pair.SideA.ElementKey, pair.SideB.ElementKey, StringComparison.OrdinalIgnoreCase);
                }

                if (pair.SideB != null && pair.SideB.Role != DuctLayerRole.None && !string.IsNullOrEmpty(pair.SideA?.ElementKey) && !addedSelfPair)
                {
                    AddCandidate(byCounterpart, pair.SideA.ElementKey, (i, pair.SideB, pair.IsResolved));
                }
            }

            foreach (var bucket in byCounterpart.Values)
            {
                if (bucket.Count < 2 || !HasMultipleRoles(bucket))
                {
                    continue;
                }

                for (int i = 0; i < bucket.Count; i++)
                {
                    var inner = bucket[i];
                    if (duplicates.Contains(inner.Index))
                    {
                        continue;
                    }

                    for (int j = 0; j < bucket.Count; j++)
                    {
                        var outer = bucket[j];
                        if (outer.Index != inner.Index
                            && (!outer.IsResolved || inner.IsResolved)
                            && EnclosesAsOuterLayer(outer.Element, inner.Element))
                        {
                            duplicates.Add(inner.Index);
                            break;
                        }
                    }
                }
            }

            return duplicates;
        }

        private static bool HasMultipleRoles(List<(int Index, ClashElementSnapshot Element, bool IsResolved)> bucket)
        {
            DuctLayerRole firstRole = bucket[0].Element.Role;
            for (int i = 1; i < bucket.Count; i++)
            {
                if (bucket[i].Element.Role != firstRole)
                {
                    return true;
                }
            }

            return false;
        }


        private static bool Differs(string a, string b)
        {
            return !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) && !string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        private static void AddCandidate(
            Dictionary<string, List<(int Index, ClashElementSnapshot Element, bool IsResolved)>> byCounterpart,
            string counterpartKey,
            (int Index, ClashElementSnapshot Element, bool IsResolved) candidate)
        {
            if (!byCounterpart.TryGetValue(counterpartKey, out var list))
            {
                list = new List<(int Index, ClashElementSnapshot Element, bool IsResolved)>();
                byCounterpart.Add(counterpartKey, list);
            }

            list.Add(candidate);
        }
    }
}
