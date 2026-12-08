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
            Document document,
            List<ClashResult> results,
            out int removedCount,
            Progress progress = null)
        {
            removedCount = 0;
            if (document == null || document.IsDisposed || results == null || results.Count < 2)
            {
                return results;
            }

            HashSet<int> duplicates = FindDuplicateIndices(document, results, progress);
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
            return DeduplicateBatch(document, clashData, tests, progress, out wasCanceled);
        }

        public static int DeduplicateAllTests(Document document)
        {
            DocumentClashTests clashData = (document == null || document.IsDisposed) ? null : document.GetClash()?.TestsData;
            if (clashData == null)
            {
                return 0;
            }

            List<ClashTest> tests = clashData.Tests.OfType<ClashTest>()
                .Where(test => !ClashGroupingKeyReader.IsDisposed(test))
                .ToList();

            int totalRemoved = DeduplicateBatch(document, clashData, tests, null, out _);
            if (totalRemoved > 0)
            {
                LogManager.Info(
                    nameof(ClashDuctInsulationDeduplicatorHelper),
                    $"Removed {totalRemoved} inner duct duplicate(s) across {tests.Count} clash test(s).");
            }

            return totalRemoved;
        }

        private static int DeduplicateBatch(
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
                            using (ClashTest replacement = BuildDeduplicatedReplacement(document, resolved, progress, out int removed))
                            {
                                if (replacement != null)
                                {
                                    int index = clashData.Tests.IndexOf(resolved);
                                    string testName = resolved.DisplayName;
                                    if (index < 0)
                                    {
                                        throw new InvalidOperationException($"Не удалось найти проверку коллизий «{testName}».");
                                    }

                                    if (batchTransaction == null && !document.IsActiveTransaction)
                                    {
                                        batchTransaction = document.BeginTransaction("Удаление дублей воздуховодов под изоляцией");
                                    }

                                    clashData.TestsReplaceWithCopy(index, replacement);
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
            Document document,
            ClashTest test,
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

            HashSet<int> duplicates = FindDuplicateIndices(document, results, progress);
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

        private static HashSet<int> FindDuplicateIndices(Document document, List<ClashResult> results, Progress progress = null)
        {
            double toMm = UnitConversion.ScaleFactor(document.Units, Units.Millimeters);
            SnapshotReader reader = new SnapshotReader(toMm);
            List<ClashPairSnapshot> pairs = new List<ClashPairSnapshot>(results.Count);

            for (int i = 0; i < results.Count; i++)
            {
                if ((i & 31) == 31 && progress != null && progress.IsCanceled)
                {
                    return new HashSet<int>();
                }

                ClashResult result = results[i];
                ModelItem item1 = !ClashGroupingKeyReader.IsDisposed(result.Item1) ? result.Item1 : result.CompositeItem1;
                ModelItem item2 = !ClashGroupingKeyReader.IsDisposed(result.Item2) ? result.Item2 : result.CompositeItem2;

                pairs.Add(new ClashPairSnapshot
                {
                    SideA = reader.GetSnapshot(item1),
                    SideB = reader.GetSnapshot(item2),
                    IsResolved = result.Status == ClashResultStatus.Resolved
                });
            }

            return DuctInsulationDeduplicator.FindDuplicateIndices(pairs);
        }

        private sealed class SnapshotReader
        {
            private readonly double toMm;
            private readonly Dictionary<ModelItem, ClashElementSnapshot> elementCache = new Dictionary<ModelItem, ClashElementSnapshot>();
            private readonly Dictionary<ModelItem, int> nodeOrdinals = new Dictionary<ModelItem, int>();

            public SnapshotReader(double toMm)
            {
                this.toMm = toMm;
            }

            public ClashElementSnapshot GetSnapshot(ModelItem start)
            {
                if (ClashGroupingKeyReader.IsDisposed(start))
                {
                    return null;
                }

                ModelItem element = ClashGroupingKeyReader.FindElement(start, out _);
                if (elementCache.TryGetValue(element, out ClashElementSnapshot cached))
                {
                    return cached;
                }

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

                DuctLayerRole role = ClassifyElement(element);
                string systemName = role != DuctLayerRole.None ? FindFirstDisplayProperty(element, SystemNameProperties) : null;
                string systemAbbreviation = role != DuctLayerRole.None ? FindFirstDisplayProperty(element, SystemAbbreviationProperties) : null;
                Bounds3D bounds = Bounds3D.Unknown;
                if (role != DuctLayerRole.None)
                {
                    bounds = ClashDetectHelpers.ExtractModelBounds(element, toMm);
                    if (bounds.Kind != Bounds3DKind.Valid && !ReferenceEquals(element, start))
                    {
                        bounds = ClashDetectHelpers.ExtractModelBounds(start, toMm);
                    }
                }

                ClashElementSnapshot snapshot = new ClashElementSnapshot
                {
                    ElementKey = elementKey,
                    SourceFile = sourceFile,
                    Role = role,
                    SystemName = systemName,
                    SystemAbbreviation = systemAbbreviation,
                    Bounds = bounds
                };

                elementCache[element] = snapshot;
                return snapshot;
            }
        }

        private static DuctLayerRole ClassifyElement(ModelItem element)
        {
            if (ClashGroupingKeyReader.IsDisposed(element))
            {
                return DuctLayerRole.None;
            }

            PropertyCategory category = element.PropertyCategories?.FindCategoryByName(NavisSearchHelper.ElementCategoryName);
            DataProperty categoryProp = category?.Properties.FindPropertyByName(RevitCategoryProperty);

            string displayStr = null;
            string namedDisplay = null;
            string namedInternal = null;

            try
            {
                VariantData val = categoryProp?.Value;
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

        private static string FindFirstDisplayProperty(ModelItem element, string[] displayNames)
        {
            PropertyCategory category = !ClashGroupingKeyReader.IsDisposed(element)
                ? element.PropertyCategories?.FindCategoryByName(NavisSearchHelper.ElementCategoryName)
                : null;
            if (category == null)
            {
                return null;
            }

            foreach (string propertyName in displayNames)
            {
                string value = ClashGroupingKeyReader.ReadValue(category.Properties.FindPropertyByDisplayName(propertyName));
                if (value != null)
                {
                    return value;
                }
            }

            return null;
        }
    }
}
