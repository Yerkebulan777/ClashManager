using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using GroupItem = Autodesk.Navisworks.Api.GroupItem;

namespace ClashManager.Helpers
{
    /// <summary>
    /// Reads Revit duct/insulation metadata and bounding boxes from Navisworks clash results
    /// and removes inner duct duplicates when the enclosing outer insulation clash is present.
    /// </summary>
    internal static class ClashDuctInsulationDeduplicatorHelper
    {
        private const string RevitCategoryProperty = "LcRevitPropertyElementCategory";
        private static readonly string[] SystemNameProperties = { "Имя системы", "System Name" };
        private static readonly string[] SystemAbbreviationProperties = { "Сокращение системы", "System Abbreviation" };

        public static List<ClashResult> FilterOutDuplicates(
            List<ClashResult> results,
            SnapshotReader reader,
            out int removedCount,
            Progress progress = null)
        {
            removedCount = 0;
            if (results == null || results.Count < 2)
            {
                return results;
            }

            HashSet<int> duplicates = FindDuplicateIndices(results, reader, progress);
            if ((progress != null && progress.IsCanceled) || duplicates.Count == 0)
            {
                return results;
            }

            removedCount = duplicates.Count;
            List<ClashResult> filtered = new List<ClashResult>(results.Count - duplicates.Count);
            for (int i = 0; i < results.Count; i++)
            {
                if (!duplicates.Contains(i))
                {
                    filtered.Add(results[i]);
                }
            }

            return filtered;
        }

        public static int DeduplicateTests(
            Document document,
            DocumentClashTests clashData,
            IList<ClashTest> tests,
            Progress progress,
            out bool wasCanceled)
        {
            wasCanceled = false;
            if (document == null || document.IsDisposed || clashData == null || tests == null || tests.Count == 0)
            {
                return 0;
            }

            List<Guid> testIds = tests
                .Where(test => !ClashGroupingKeyReader.IsDisposed(test))
                .Select(test => test.Guid)
                .ToList();
            if (testIds.Count == 0)
            {
                return 0;
            }

            int totalRemoved = 0;
            SnapshotReader reader = new SnapshotReader(document);
            Transaction batchTransaction = null;
            try
            {
                for (int i = 0; i < testIds.Count; i++)
                {
                    if (progress != null && progress.IsCanceled)
                    {
                        wasCanceled = true;
                        break;
                    }

                    Guid testId = testIds[i];
                    try
                    {
                        ClashTest resolved = ClashDetectHelpers.ResolveClashTest(clashData, testId);
                        if (!ClashGroupingKeyReader.IsDisposed(resolved))
                        {
                            using (ClashTest replacement = BuildDeduplicatedReplacement(resolved, reader, progress, out int removed))
                            {
                                if (replacement != null)
                                {
                                    int index = clashData.RootTests().IndexOf(resolved);
                                    string testName = resolved.DisplayName;
                                    if (index < 0)
                                    {
                                        throw new InvalidOperationException($"Не удалось найти проверку коллизий «{testName}».");
                                    }

                                    if (batchTransaction == null && !document.IsActiveTransaction)
                                    {
                                        batchTransaction = document.BeginTransaction("Удаление дублей воздуховодов под изоляцией");
                                    }

                                    clashData.ReplaceRootTestWithCopy(index, replacement);
                                    totalRemoved += removed;
                                    LogManager.Info(
                                        nameof(ClashDuctInsulationDeduplicatorHelper),
                                        $"Removed {removed} inner duct duplicate(s) from '{testName}'.");
                                }
                            }
                        }
                    }
                    catch (Exception ex) when (progress == null)
                    {
                        LogManager.Error(nameof(ClashDuctInsulationDeduplicatorHelper), $"Failed to deduplicate clash test '{testId}'.", ex);
                        throw;
                    }

                    if (progress != null && (progress.IsCanceled || !progress.Update((double)(i + 1) / testIds.Count)))
                    {
                        wasCanceled = true;
                        break;
                    }
                }
            }
            finally
            {
                if (batchTransaction != null)
                {
                    try
                    {
                        batchTransaction.Commit();
                    }
                    finally
                    {
                        batchTransaction.Dispose();
                    }
                }
            }

            return totalRemoved;
        }

        private static ClashTest BuildDeduplicatedReplacement(
            ClashTest test,
            SnapshotReader reader,
            Progress progress,
            out int removedCount)
        {
            removedCount = 0;
            List<ClashResult> results = ClashDetectHelpers.EnumerateClashResults(test)
                .Where(item => !ClashGroupingKeyReader.IsDisposed(item))
                .ToList();
            if (results.Count < 2)
            {
                return null;
            }

            HashSet<int> duplicates = FindDuplicateIndices(results, reader, progress);
            if ((progress != null && progress.IsCanceled) || duplicates.Count == 0)
            {
                return null;
            }

            ClashTest replacement = (ClashTest)test.CreateCopyWithoutChildren();
            try
            {
                int flatIndex = 0;
                SavedItemCollection targetChildren = replacement.Children;
                foreach (SavedItem child in test.Children)
                {
                    if (ClashGroupingKeyReader.IsDisposed(child))
                    {
                        continue;
                    }

                    if (child is GroupItem group)
                    {
                        List<ClashResult> kept = new List<ClashResult>();
                        CollectGroupKeptResults(group, duplicates, ref flatIndex, kept);
                        if (kept.Count == 0)
                        {
                            continue;
                        }

                        GroupItem groupCopy = group.CreateCopyWithoutChildren();
                        bool attached = false;
                        try
                        {
                            foreach (ClashResult item in kept)
                            {
                                ClashGroupingHelpers.AddChild(groupCopy.Children, item.CreateCopy());
                            }

                            targetChildren.Add(groupCopy);
                            attached = true;
                        }
                        finally
                        {
                            if (!attached)
                            {
                                groupCopy.Dispose();
                            }
                        }
                    }
                    else if (child is ClashResult clashResult)
                    {
                        if (!duplicates.Contains(flatIndex++))
                        {
                            ClashGroupingHelpers.AddChild(targetChildren, clashResult.CreateCopy());
                        }
                    }
                }

                removedCount = duplicates.Count;
                return replacement;
            }
            catch
            {
                replacement.Dispose();
                throw;
            }
        }

        private static void CollectGroupKeptResults(
            GroupItem group,
            HashSet<int> duplicates,
            ref int flatIndex,
            List<ClashResult> kept)
        {
            foreach (SavedItem child in group.Children)
            {
                if (ClashGroupingKeyReader.IsDisposed(child))
                {
                    continue;
                }

                if (child is GroupItem nestedGroup)
                {
                    CollectGroupKeptResults(nestedGroup, duplicates, ref flatIndex, kept);
                }
                else if (child is ClashResult clashResult && !duplicates.Contains(flatIndex++))
                {
                    kept.Add(clashResult);
                }
            }
        }

        private static HashSet<int> FindDuplicateIndices(List<ClashResult> results, SnapshotReader reader, Progress progress)
        {
            List<ClashPairSnapshot> pairs = new List<ClashPairSnapshot>(results.Count);

            for (int i = 0; i < results.Count; i++)
            {
                if ((i & 31) == 31 && progress != null && progress.IsCanceled)
                {
                    return new HashSet<int>();
                }

                ClashResult result = results[i];
                ModelItem item1 = result.Item1;
                if (ClashGroupingKeyReader.IsDisposed(item1)) item1 = result.CompositeItem1;
                ModelItem item2 = result.Item2;
                if (ClashGroupingKeyReader.IsDisposed(item2)) item2 = result.CompositeItem2;

                pairs.Add(new ClashPairSnapshot
                {
                    SideA = reader.GetSnapshot(item1),
                    SideB = reader.GetSnapshot(item2),
                    IsResolved = result.Status == ClashResultStatus.Resolved
                });
            }

            return DuctInsulationDeduplicator.FindDuplicateIndices(pairs);
        }

        // Shared by all tests of one run: the same elements clash in several tests.
        internal sealed class SnapshotReader
        {
            private readonly double toMm;
            private readonly Dictionary<ModelItem, ClashElementSnapshot> snapshots = new Dictionary<ModelItem, ClashElementSnapshot>();
            private readonly Dictionary<ModelItem, int> nodeOrdinals = new Dictionary<ModelItem, int>();

            public SnapshotReader(Document document)
            {
                toMm = UnitConversion.ScaleFactor(document.Units, Units.Millimeters);
            }

            public ClashElementSnapshot GetSnapshot(ModelItem start)
            {
                if (ClashGroupingKeyReader.IsDisposed(start))
                {
                    return null;
                }

                // Kept for the clashing item and for its element, so a repeated item climbs the tree only once.
                if (!snapshots.TryGetValue(start, out ClashElementSnapshot snapshot))
                {
                    ModelItem element = ClashGroupingKeyReader.FindElement(start, out _);
                    if (!snapshots.TryGetValue(element, out snapshot))
                    {
                        snapshot = ReadSnapshot(start, element);
                        snapshots[element] = snapshot;
                    }

                    snapshots[start] = snapshot;
                }

                return snapshot;
            }

            private ClashElementSnapshot ReadSnapshot(ModelItem start, ModelItem element)
            {
                string sourceFile = ClashGroupingKeyReader.FindSourceFile(start, preferFileName: true);
                string id = ClashGroupingKeyReader.FindIdentity(start);
                string elementKey;

                if (!string.IsNullOrEmpty(sourceFile) && !string.IsNullOrEmpty(id))
                {
                    elementKey = sourceFile + "|" + id;
                }
                else
                {
                    if (!nodeOrdinals.TryGetValue(element, out int ordinal))
                    {
                        ordinal = nodeOrdinals.Count + 1;
                        nodeOrdinals.Add(element, ordinal);
                    }

                    elementKey = "node:" + ordinal;
                }

                // Every PropertyCategories read goes to Navisworks, so one serves the role and both system names.
                DuctLayerRole role;
                string systemName;
                string systemAbbreviation;
                using (PropertyCategoryCollection categories = ClashGroupingKeyReader.IsDisposed(element) ? null : element.PropertyCategories)
                using (PropertyCategory category = categories?.FindCategoryByName(NavisSearchHelper.ElementCategoryName))
                {
                    role = ClassifyElement(element, category);
                    systemName = role != DuctLayerRole.None ? FindFirstDisplayProperty(category, SystemNameProperties) : null;
                    systemAbbreviation = role != DuctLayerRole.None ? FindFirstDisplayProperty(category, SystemAbbreviationProperties) : null;
                }

                Bounds3D bounds = Bounds3D.Unknown;
                if (role != DuctLayerRole.None)
                {
                    bounds = ClashDetectHelpers.ExtractModelBounds(element, toMm);
                    if (bounds.Kind != Bounds3DKind.Valid && !ReferenceEquals(element, start))
                    {
                        bounds = ClashDetectHelpers.ExtractModelBounds(start, toMm);
                    }
                }

                return new ClashElementSnapshot
                {
                    ElementKey = elementKey,
                    SourceFile = sourceFile,
                    Role = role,
                    SystemName = systemName,
                    SystemAbbreviation = systemAbbreviation,
                    Bounds = bounds
                };
            }
        }

        private static DuctLayerRole ClassifyElement(ModelItem element, PropertyCategory category)
        {
            if (ClashGroupingKeyReader.IsDisposed(element))
            {
                return DuctLayerRole.None;
            }

            string displayStr = null;
            string namedDisplay = null;
            string namedInternal = null;

            try
            {
                using (DataPropertyCollection properties = category?.Properties)
                using (DataProperty categoryProp = properties?.FindPropertyByName(RevitCategoryProperty))
                using (VariantData val = categoryProp?.Value)
                {
                    if (val != null && !val.IsDisposed)
                    {
                        if (val.IsNamedConstant)
                        {
                            NamedConstant nc = val.ToNamedConstant();
                            namedDisplay = nc?.DisplayName;
                            namedInternal = nc?.Name;
                        }
                        else if (val.IsDisplayString)
                        {
                            displayStr = val.ToDisplayString();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LogManager.Debug(nameof(ClashDuctInsulationDeduplicatorHelper), $"Failed to read category property: {ex.Message}");
            }

            return DuctInsulationDeduplicator.ClassifyCategory(
                displayStr,
                namedDisplay,
                namedInternal,
                element.ClassDisplayName,
                element.ClassName);
        }

        private static string FindFirstDisplayProperty(PropertyCategory category, string[] displayNames)
        {
            if (category == null)
            {
                return null;
            }

            using (DataPropertyCollection properties = category.Properties)
            {
                foreach (string propertyName in displayNames)
                {
                    string value = ClashGroupingKeyReader.ReadValue(properties.FindPropertyByDisplayName(propertyName));
                    if (value != null)
                    {
                        return value;
                    }
                }
            }

            return null;
        }
    }
}
