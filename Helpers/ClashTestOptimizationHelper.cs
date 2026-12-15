using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ClashManager.Helpers
{
    public enum ClashSpatialTestKind
    {
        Hard,
        HardConservative,
        Clearance,
        Duplicate,
        Custom
    }

    public enum Bounds3DKind
    {
        Unknown,
        Empty,
        Valid
    }

    public readonly struct Bounds3D
    {
        public static readonly Bounds3D Unknown = new Bounds3D(Bounds3DKind.Unknown, 0, 0, 0, 0, 0, 0);
        public static readonly Bounds3D Empty = new Bounds3D(Bounds3DKind.Empty, 0, 0, 0, 0, 0, 0);

        private Bounds3D(
            Bounds3DKind kind,
            double minX,
            double minY,
            double minZ,
            double maxX,
            double maxY,
            double maxZ)
        {
            Kind = kind;
            MinX = minX;
            MinY = minY;
            MinZ = minZ;
            MaxX = maxX;
            MaxY = maxY;
            MaxZ = maxZ;
        }

        public Bounds3DKind Kind { get; }
        public double MinX { get; }
        public double MinY { get; }
        public double MinZ { get; }
        public double MaxX { get; }
        public double MaxY { get; }
        public double MaxZ { get; }

        public double SizeX => Kind == Bounds3DKind.Valid ? MaxX - MinX : 0.0;
        public double SizeY => Kind == Bounds3DKind.Valid ? MaxY - MinY : 0.0;
        public double SizeZ => Kind == Bounds3DKind.Valid ? MaxZ - MinZ : 0.0;
        public double Volume => Kind == Bounds3DKind.Valid ? SizeX * SizeY * SizeZ : 0.0;

        public static Bounds3D FromMinMax(
            double minX,
            double minY,
            double minZ,
            double maxX,
            double maxY,
            double maxZ)
        {
            if (IsNonFinite(minX) || IsNonFinite(minY) || IsNonFinite(minZ)
                || IsNonFinite(maxX) || IsNonFinite(maxY) || IsNonFinite(maxZ))
            {
                return Unknown;
            }

            return new Bounds3D(
                Bounds3DKind.Valid,
                Math.Min(minX, maxX),
                Math.Min(minY, maxY),
                Math.Min(minZ, maxZ),
                Math.Max(minX, maxX),
                Math.Max(minY, maxY),
                Math.Max(minZ, maxZ));
        }

        public bool Intersects(Bounds3D other, double margin = 0.0)
        {
            if (Kind == Bounds3DKind.Empty || other.Kind == Bounds3DKind.Empty)
            {
                return false;
            }

            if (Kind == Bounds3DKind.Unknown || other.Kind == Bounds3DKind.Unknown)
            {
                return true;
            }

            if (IsNonFinite(margin))
            {
                return true;
            }

            double effectiveMargin = margin > 0.0 ? margin : 0.0;
            return MaxX + effectiveMargin >= other.MinX
                && other.MaxX + effectiveMargin >= MinX
                && MaxY + effectiveMargin >= other.MinY
                && other.MaxY + effectiveMargin >= MinY
                && MaxZ + effectiveMargin >= other.MinZ
                && other.MaxZ + effectiveMargin >= MinZ;
        }

        private static bool IsNonFinite(double value)
        {
            return double.IsNaN(value) || double.IsInfinity(value);
        }
    }

    public sealed class PlannedModelGroup<T>
    {
        public PlannedModelGroup(
            T source,
            Discipline targetDiscipline,
            IReadOnlyList<T> targets,
            IReadOnlyList<T> allTargets)
        {
            Source = source;
            TargetDiscipline = targetDiscipline;
            Targets = targets;
            AllTargets = allTargets;
        }

        public T Source { get; }
        public Discipline TargetDiscipline { get; }
        public IReadOnlyList<T> Targets { get; }
        public IReadOnlyList<T> AllTargets { get; }
        public int PrunedTargetCount => AllTargets.Count - Targets.Count;
        public bool HasOverlappingTargets => Targets.Count > 0;
    }

    public static class ClashTestOptimizationHelper
    {
        public const double SpatialIntersectionEpsilon = 1e-6;
        public const string LegacyGeneratedTestPrefix = "[CM] ";
        private const string LegacyTestNameSeparator = " vs ";
        private const string TestNameSeparator = " / ";
        private static readonly Discipline[] DefinedDisciplines = Enum.GetValues(typeof(Discipline))
            .Cast<Discipline>()
            .Where(discipline => discipline != Discipline.Undefined)
            .ToArray();
        private static readonly Dictionary<string, Discipline> DisciplinesByDisplayName = DefinedDisciplines
            .ToDictionary(DisciplineNames.GetDisplayName, StringComparer.Ordinal);
        private static readonly Dictionary<string, Discipline> DisciplinesByFormerDisplayName = new Dictionary<string, Discipline>(StringComparer.Ordinal)
        {
            { "Системы связи (СС)", Discipline.CommunicationSystems },
            { "Отопление и вентиляция (ОВ)", Discipline.HeatingVentilation },
            { "Водоснабжение и канализация (ВК)", Discipline.PlumbingSystems },
            { "Отопление, вентиляция и кондиционирование (ОВиК)", Discipline.HVACSystems },
            { "Пожарная сигнализация (ПС)", Discipline.FireAlarmSystems }
        };
        private static readonly HashSet<string> LegacyDisciplineNames = new HashSet<string>(
            DefinedDisciplines.Select(discipline => discipline.ToString()), StringComparer.Ordinal)
        {
            "LowVoltageSystems" // Managed tests created before SS and PS were split.
        };

        internal static string GetManagedTestName(string sourceName, Discipline discipline)
        {
            return sourceName + TestNameSeparator + DisciplineNames.GetDisplayName(discipline);
        }

        internal static string GetManagedTestIdentity(string name)
        {
            int separatorIndex = name.LastIndexOf(TestNameSeparator, StringComparison.Ordinal);
            if (separatorIndex <= 0)
            {
                return name;
            }

            string displayName = name.Substring(separatorIndex + TestNameSeparator.Length);
            if (DisciplinesByDisplayName.TryGetValue(displayName, out Discipline discipline)
                || DisciplinesByFormerDisplayName.TryGetValue(displayName, out discipline))
            {
                return name.Substring(0, separatorIndex) + LegacyTestNameSeparator + discipline;
            }

            return name;
        }

        public static bool TryExtractManagedTestKey(string displayName, out string key, out bool isLegacyPrefixed)
        {
            key = string.Empty;
            isLegacyPrefixed = false;

            if (string.IsNullOrWhiteSpace(displayName))
            {
                return false;
            }

            if (displayName.StartsWith(LegacyGeneratedTestPrefix, StringComparison.Ordinal))
            {
                string stripped = displayName.Substring(LegacyGeneratedTestPrefix.Length);
                if (string.IsNullOrWhiteSpace(stripped))
                {
                    return false;
                }

                key = stripped;
                isLegacyPrefixed = true;
                return true;
            }

            string identity = GetManagedTestIdentity(displayName);
            int sepIndex = identity.LastIndexOf(LegacyTestNameSeparator, StringComparison.Ordinal);
            if (sepIndex <= 0
                || string.IsNullOrWhiteSpace(identity.Substring(0, sepIndex))
                || !LegacyDisciplineNames.Contains(identity.Substring(sepIndex + LegacyTestNameSeparator.Length)))
            {
                return false;
            }

            key = displayName;
            return true;
        }

        public static (bool CanPrune, double Margin) GetSpatialPruningRule(
            ClashSpatialTestKind testKind,
            double tolerance,
            bool hasSimulation,
            bool hasSelfIntersect = false)
        {
            if (hasSimulation || hasSelfIntersect || testKind == ClashSpatialTestKind.Custom)
            {
                return (false, 0.0);
            }

            switch (testKind)
            {
                case ClashSpatialTestKind.Hard:
                case ClashSpatialTestKind.HardConservative:
                    return (true, SpatialIntersectionEpsilon);

                case ClashSpatialTestKind.Clearance:
                case ClashSpatialTestKind.Duplicate:
                    if (double.IsNaN(tolerance) || double.IsInfinity(tolerance))
                    {
                        return (false, 0.0);
                    }

                    double effectiveTolerance = tolerance > 0.0 ? tolerance : 0.0;
                    return (true, effectiveTolerance + SpatialIntersectionEpsilon);

                default:
                    return (false, 0.0);
            }
        }

        public static List<PlannedModelGroup<T>> PlanModelGroups<T>(
            IReadOnlyList<T> models,
            Func<T, Discipline> getDiscipline,
            Func<T, Bounds3D> getBounds,
            Func<T, Discipline, (bool CanPrune, double Margin)> getPruningRule)
        {
            if (models.Count < 2)
            {
                return new List<PlannedModelGroup<T>>();
            }

            Bounds3D[] bounds = new Bounds3D[models.Count];
            SortedDictionary<Discipline, List<int>> indicesByDiscipline = new SortedDictionary<Discipline, List<int>>();

            for (int i = 0; i < models.Count; i++)
            {
                T model = models[i];
                bounds[i] = getBounds(model);

                Discipline discipline = getDiscipline(model);
                if (!indicesByDiscipline.TryGetValue(discipline, out List<int> list))
                {
                    list = new List<int>();
                    indicesByDiscipline.Add(discipline, list);
                }

                list.Add(i);
            }

            List<PlannedModelGroup<T>> groups = new List<PlannedModelGroup<T>>();

            for (int index = 0; index < models.Count - 1; index++)
            {
                T source = models[index];
                Bounds3D sourceBounds = bounds[index];

                foreach (KeyValuePair<Discipline, List<int>> bucket in indicesByDiscipline)
                {
                    Discipline targetDiscipline = bucket.Key;
                    List<int> disciplineIndices = bucket.Value;

                    int searchIndex = disciplineIndices.BinarySearch(index);
                    int startPos = searchIndex >= 0 ? searchIndex + 1 : ~searchIndex;
                    if (startPos >= disciplineIndices.Count)
                    {
                        continue;
                    }

                    int totalTargets = disciplineIndices.Count - startPos;
                    (bool canPrune, double margin) = getPruningRule(source, targetDiscipline);

                    List<T> allTargets = new List<T>(totalTargets);
                    List<T> filteredTargets = canPrune ? new List<T>(totalTargets) : allTargets;

                    for (int pos = startPos; pos < disciplineIndices.Count; pos++)
                    {
                        int targetIndex = disciplineIndices[pos];
                        T targetModel = models[targetIndex];
                        allTargets.Add(targetModel);

                        if (canPrune && sourceBounds.Intersects(bounds[targetIndex], margin))
                        {
                            filteredTargets.Add(targetModel);
                        }
                    }

                    groups.Add(new PlannedModelGroup<T>(
                        source,
                        targetDiscipline,
                        filteredTargets,
                        allTargets));
                }
            }

            return groups;
        }
    }
}
