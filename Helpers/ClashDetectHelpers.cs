using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using GroupItem = Autodesk.Navisworks.Api.GroupItem;
using Model = Autodesk.Navisworks.Api.Model;
using NavisApplication = Autodesk.Navisworks.Api.Application;


namespace ClashManager.Helpers
{
    internal sealed class ClashRebuildResult
    {
        public bool HasEnoughModels { get; set; }
        public bool AllUpToDate { get; set; }
        public bool WasCanceled { get; set; }
        public int AddedCount { get; set; }
        public int UpdatedCount { get; set; }
        public int RenamedCount { get; set; }
        public int RerunCount { get; set; }
        public int ExecutedCount { get; set; }
        public int PendingRunCount { get; set; }
        public int SkippedUpToDateCount { get; set; }
        public int SkippedNonOverlappingTests { get; set; }
        public int PrunedTargetPairs { get; set; }
        public int RemovedCount { get; set; }
        public TimeSpan Elapsed { get; set; }
    }

    internal static class ClashDetectHelpers
    {
        private const double CriticalToleranceMm = 50;
        private const double StandardToleranceMm = 100;


        public static List<string> GetNavisModels(Document document, string projectPath)
        {
            List<string> fileNames = new List<string>();
            if (!Directory.Exists(projectPath))
            {
                return fileNames;
            }

            HashSet<string> loadedPaths = new HashSet<string>(
                document.Models.Select(model => PathHelper.GetUNCPath(model.FileName)),
                StringComparer.OrdinalIgnoreCase);

            List<(string Path, string Name)> pendingFiles = new List<(string Path, string Name)>();
            foreach (FileInfo file in ProjectStructureHelper.GetInfoList(projectPath, "NWC", "*.nwc"))
            {
                string path = PathHelper.GetUNCPath(file.FullName);
                if (loadedPaths.Add(path))
                {
                    pendingFiles.Add((path, file.Name));
                }
                else
                {
                    LogManager.Info(nameof(ClashDetectHelpers), $"Skipped already loaded model file: '{file.Name}' ({path})");
                }
            }

            if (pendingFiles.Count == 0)
            {
                return fileNames;
            }

            if (document.TryAppendFiles(pendingFiles.Select(file => file.Path)))
            {
                fileNames.AddRange(pendingFiles.Select(file => file.Name));
            }
            else
            {
                LogManager.Warn(nameof(ClashDetectHelpers), $"TryAppendFiles reported partial or failed append for {pendingFiles.Count} files.");
                HashSet<string> afterPaths = new HashSet<string>(
                    document.Models.Select(model => PathHelper.GetUNCPath(model.FileName)),
                    StringComparer.OrdinalIgnoreCase);
                List<string> failedNames = new List<string>();
                foreach (var pending in pendingFiles)
                {
                    if (afterPaths.Contains(pending.Path))
                    {
                        fileNames.Add(pending.Name);
                    }
                    else
                    {
                        failedNames.Add(pending.Name);
                    }
                }

                if (failedNames.Count > 0)
                {
                    LogManager.Warn(nameof(ClashDetectHelpers), $"Failed to append model file(s): {string.Join(", ", failedNames)}");
                }
            }

            string loadedList = fileNames.Count > 0 ? string.Join(", ", fileNames) : "(none)";
            LogManager.Info(nameof(ClashDetectHelpers), $"Loaded {fileNames.Count} of {pendingFiles.Count} model(s) from '{projectPath}': {loadedList}");
            return fileNames;
        }


        public static List<ItemFileModel> GetModelItemCollection(Document doc)
        {
            List<ItemFileModel> output = new List<ItemFileModel>();

            foreach (Model model in doc.Models)
            {
                ModelItem rootItem = model.RootItem;
                if (rootItem == null || !rootItem.HasModel)
                {
                    continue;
                }

                string modelPath = PathHelper.GetUNCPath(model.FileName);
                string modelFileName = Path.GetFileName(modelPath);
                if (!string.IsNullOrEmpty(model.SourceFileName)
                    && !string.Equals(model.FileName, model.SourceFileName, StringComparison.OrdinalIgnoreCase))
                {
                    string sourcePath = PathHelper.GetUNCPath(model.SourceFileName);
                    if (!string.Equals(modelPath, sourcePath, StringComparison.OrdinalIgnoreCase)
                        && File.Exists(modelPath) && File.Exists(sourcePath)
                        && File.GetLastWriteTimeUtc(modelPath) < File.GetLastWriteTimeUtc(sourcePath))
                    {
                        LogManager.Debug(nameof(ClashDetectHelpers), $"Skipped outdated model file: '{modelFileName}'");
                        continue;
                    }
                }

                Discipline discipline = ProjectStructureHelper.GetModelDiscipline(modelPath);
                LogManager.Info(nameof(ClashDetectHelpers), $"Model file: '{modelFileName}' (Discipline: {discipline})");
                ModelItem firstDescendant = rootItem.Descendants.First;
                if (firstDescendant != null && !firstDescendant.IsLayer && !firstDescendant.IsCollection)
                {
                    int initialCount = output.Count;
                    int childIndex = 0;
                    foreach (ModelItem item in rootItem.Children)
                    {
                        if (item.IsLayer)
                        {
                            output.Add(CreateItemModel(item, model.Guid, childIndex, discipline));
                        }

                        childIndex++;
                    }

                    if (output.Count > initialCount)
                    {
                        continue;
                    }
                }

                if (firstDescendant != null || rootItem.HasGeometry)
                {
                    output.Add(CreateItemModel(rootItem, model.Guid, -1, discipline));
                }
            }

            return output;
        }


        private static ItemFileModel CreateItemModel(ModelItem item, Guid modelId, int childIndex, Discipline discipline)
        {
            return new ItemFileModel(item, modelId, childIndex)
            {
                ProjectDiscipline = discipline,
                IsEnabled = discipline != Discipline.Undefined
            };
        }


        public static List<ClashTestModel> GetClashTestModelCollection(Document document)
        {
            DocumentClashTests clashData = document.GetClash()?.TestsData;
            if (clashData == null)
            {
                return new List<ClashTestModel>();
            }

            double toMillimeters = UnitConversion.ScaleFactor(document.Units, Units.Millimeters);
            return clashData.Tests.OfType<ClashTest>()
                .Select(test => new ClashTestModel(test, toMillimeters))
                .ToList();
        }


        public static ClashRebuildResult RebuildClashTests(
            Document document,
            DocumentClashTests clashData,
            List<ItemFileModel> models,
            bool skipComplete,
            Guid? templateTestId)
        {
            List<ItemFileModel> enabledModels = models
                .Where(model => model.IsEnabled && model.ProjectDiscipline != Discipline.Undefined
                    && model.GetModelItem() != null && !model.GetModelItem().IsDisposed)
                .ToList();

            if (enabledModels.Count < 2)
            {
                return new ClashRebuildResult();
            }

            ClashTest templateTest = null;
            if (templateTestId.HasValue && templateTestId.Value != Guid.Empty)
            {
                ClashTest resolvedTemplate = ResolveClashTest(clashData, templateTestId.Value);
                if (resolvedTemplate == null)
                {
                    throw new InvalidOperationException("Выбранный шаблон проверки не найден в документе.");
                }

                templateTest = resolvedTemplate;
            }

            Stopwatch stopwatch = Stopwatch.StartNew();
            bool usesCustomTemplate = templateTest != null;
            double millimetersToDocument = UnitConversion.ScaleFactor(Units.Millimeters, document.Units);

            ClashTest baseTemplate = usesCustomTemplate
                ? (ClashTest)templateTest.CreateCopyWithoutChildren()
                : new ClashTest
                {
                    TestType = ClashTestType.Hard,
                    SimulationType = SimulationType.None,
                    SimulationStep = 0,
                    MergeComposites = true
                };

            Progress progress = null;
            try
            {
                progress = NavisApplication.BeginProgress("Проверка коллизий", "Подготовка проверок...");
                bool wasCanceled = !progress.Update(0.0);

                Dictionary<ItemFileModel, string> modelLabels = null;
                List<PlannedModelGroup<ItemFileModel>> planGroups = null;
                if (!wasCanceled)
                {
                    planGroups = PrepareClashPlan(
                        enabledModels,
                        baseTemplate,
                        usesCustomTemplate,
                        millimetersToDocument,
                        progress,
                        out modelLabels,
                        out wasCanceled);
                }

                if (wasCanceled || planGroups == null)
                {
                    stopwatch.Stop();
                    LogManager.Info(nameof(ClashDetectHelpers), $"Clash check canceled during preparation ({stopwatch.Elapsed.TotalSeconds:F2}s).");
                    return new ClashRebuildResult
                    {
                        HasEnoughModels = true,
                        WasCanceled = true,
                        Elapsed = stopwatch.Elapsed
                    };
                }

                ClashRebuildResult result = new ClashRebuildResult { HasEnoughModels = true };
                int totalPlanned = 0;

                document.StartDisableUndo();
                try
                {
                    List<PlannedTestSpec> activeSpecs = BuildActiveSpecsAndObsoleteIds(
                        clashData,
                        planGroups,
                        modelLabels,
                        baseTemplate,
                        usesCustomTemplate,
                        millimetersToDocument,
                        templateTest?.Guid,
                        out Dictionary<string, ClashTest> existingByKey,
                        out HashSet<Guid> obsoleteIds,
                        result);
                    totalPlanned = activeSpecs.Count;

                    List<(Guid Guid, string DisplayName, int Weight)> testsToRun = SyncPlannedTests(
                        document,
                        clashData,
                        activeSpecs,
                        existingByKey,
                        obsoleteIds,
                        baseTemplate,
                        usesCustomTemplate,
                        skipComplete,
                        progress,
                        result,
                        out wasCanceled);

                    result.PendingRunCount = testsToRun.Count;

                    if (!wasCanceled)
                    {
                        result.ExecutedCount = ExecuteScheduledTests(
                            document,
                            clashData,
                            testsToRun,
                            progress,
                            out wasCanceled);
                    }
                }
                finally
                {
                    document.EndDisableUndo();
                }

                stopwatch.Stop();
                result.WasCanceled = wasCanceled;
                result.Elapsed = stopwatch.Elapsed;
                result.AllUpToDate = !wasCanceled
                    && result.AddedCount == 0
                    && result.UpdatedCount == 0
                    && result.RenamedCount == 0
                    && result.RerunCount == 0
                    && result.RemovedCount == 0
                    && result.SkippedUpToDateCount > 0;

                LogManager.Info(
                    nameof(ClashDetectHelpers),
                    $"Synced {totalPlanned} clash test(s) from {enabledModels.Count} enabled model(s) in {stopwatch.Elapsed.TotalSeconds:F2}s: " +
                    $"{result.ExecutedCount}/{result.PendingRunCount} executed ({result.AddedCount} added, {result.UpdatedCount} updated, {result.RenamedCount} renamed, {result.RerunCount} rerun), " +
                    $"{result.SkippedUpToDateCount} skipped up-to-date, {result.SkippedNonOverlappingTests} skipped non-overlapping, " +
                    $"{result.PrunedTargetPairs} target pair(s) pruned, {result.RemovedCount} removed" +
                    (wasCanceled ? " [CANCELED]." : "."));

                return result;
            }
            finally
            {
                if (progress != null)
                {
                    NavisApplication.EndProgress();
                }

                baseTemplate.Dispose();
            }
        }


        private static List<PlannedModelGroup<ItemFileModel>> PrepareClashPlan(
            List<ItemFileModel> enabledModels,
            ClashTest baseTemplate,
            bool usesCustomTemplate,
            double millimetersToDocument,
            Progress progress,
            out Dictionary<ItemFileModel, string> modelLabels,
            out bool wasCanceled)
        {
            modelLabels = null;
            wasCanceled = false;

            progress.BeginSubOperation(0.05, "Анализ геометрии и планирование проверок...");
            bool prepCompleted = false;
            try
            {
                Dictionary<ItemFileModel, Bounds3D> modelBounds = new Dictionary<ItemFileModel, Bounds3D>(enabledModels.Count);
                for (int i = 0; i < enabledModels.Count; i++)
                {
                    if (progress.IsCanceled)
                    {
                        wasCanceled = true;
                        return null;
                    }

                    ItemFileModel model = enabledModels[i];
                    modelBounds[model] = ExtractModelBounds(model.GetModelItem());

                    if ((i & 7) == 7 || i == enabledModels.Count - 1)
                    {
                        if (!progress.Update((double)(i + 1) / enabledModels.Count))
                        {
                            wasCanceled = true;
                            return null;
                        }
                    }
                }

                modelLabels = BuildUniqueModelLabels(enabledModels);
                bool hasSimulation = baseTemplate.SimulationType != SimulationType.None;
                bool hasSelfIntersect = baseTemplate.SelectionA.SelfIntersect || baseTemplate.SelectionB.SelfIntersect;
                ClashSpatialTestKind spatialKind = MapSpatialTestKind(baseTemplate.TestType);

                List<PlannedModelGroup<ItemFileModel>> planGroups = ClashTestOptimizationHelper.PlanModelGroups(
                    enabledModels,
                    model => model.ProjectDiscipline,
                    model => modelBounds[model],
                    (source, targetDiscipline) =>
                    {
                        double tolerance = GetPlannedTolerance(
                            baseTemplate,
                            usesCustomTemplate,
                            source.ProjectDiscipline,
                            targetDiscipline,
                            millimetersToDocument);
                        return ClashTestOptimizationHelper.GetSpatialPruningRule(
                            spatialKind,
                            tolerance,
                            hasSimulation,
                            hasSelfIntersect);
                    });

                prepCompleted = true;
                return planGroups;
            }
            finally
            {
                progress.EndSubOperation(prepCompleted);
            }
        }


        private static List<PlannedTestSpec> BuildActiveSpecsAndObsoleteIds(
            DocumentClashTests clashData,
            List<PlannedModelGroup<ItemFileModel>> planGroups,
            Dictionary<ItemFileModel, string> modelLabels,
            ClashTest baseTemplate,
            bool usesCustomTemplate,
            double millimetersToDocument,
            Guid? protectedTemplateId,
            out Dictionary<string, ClashTest> existingByKey,
            out HashSet<Guid> obsoleteIds,
            ClashRebuildResult result)
        {
            SavedItemCollection existingTests = clashData.Tests;
            existingByKey = new Dictionary<string, ClashTest>(StringComparer.Ordinal);
            Dictionary<string, bool> existingIsLegacy = new Dictionary<string, bool>(StringComparer.Ordinal);
            obsoleteIds = new HashSet<Guid>();

            for (int i = 0; i < existingTests.Count; i++)
            {
                if (!(existingTests[i] is ClashTest existing)
                    || !ClashTestOptimizationHelper.TryExtractManagedTestKey(existing.DisplayName, out string existingKey, out bool isLegacy))
                {
                    continue;
                }

                if (!existingByKey.TryGetValue(existingKey, out ClashTest currentExisting))
                {
                    existingByKey.Add(existingKey, existing);
                    existingIsLegacy[existingKey] = isLegacy;
                }
                else if (existingIsLegacy[existingKey] && !isLegacy)
                {
                    if (!protectedTemplateId.HasValue || currentExisting.Guid != protectedTemplateId.Value)
                    {
                        obsoleteIds.Add(currentExisting.Guid);
                    }

                    existingByKey[existingKey] = existing;
                    existingIsLegacy[existingKey] = false;
                }
                else if (!protectedTemplateId.HasValue || existing.Guid != protectedTemplateId.Value)
                {
                    obsoleteIds.Add(existing.Guid);
                }
            }

            List<PlannedTestSpec> activeSpecs = new List<PlannedTestSpec>(planGroups.Count);
            HashSet<string> activeKeys = new HashSet<string>(StringComparer.Ordinal);

            for (int i = 0; i < planGroups.Count; i++)
            {
                PlannedModelGroup<ItemFileModel> group = planGroups[i];
                string key = $"{modelLabels[group.Source]} vs {group.TargetDiscipline}";

                IReadOnlyList<ItemFileModel> selectedTargets;
                if (group.HasOverlappingTargets)
                {
                    selectedTargets = group.Targets;
                    result.PrunedTargetPairs += group.PrunedTargetCount;
                }
                else if (existingByKey.TryGetValue(key, out ClashTest existingTest)
                    && CountClashResults(existingTest) > 0)
                {
                    selectedTargets = group.AllTargets;
                }
                else
                {
                    result.SkippedNonOverlappingTests++;
                    result.PrunedTargetPairs += group.PrunedTargetCount;
                    continue;
                }

                double tolerance = GetPlannedTolerance(
                    baseTemplate,
                    usesCustomTemplate,
                    group.Source.ProjectDiscipline,
                    group.TargetDiscipline,
                    millimetersToDocument);

                List<ModelItem> selectionBItems = new List<ModelItem>(selectedTargets.Count);
                for (int t = 0; t < selectedTargets.Count; t++)
                {
                    selectionBItems.Add(selectedTargets[t].GetModelItem());
                }

                activeKeys.Add(key);
                activeSpecs.Add(new PlannedTestSpec
                {
                    Key = key,
                    SelectionAItem = group.Source.GetModelItem(),
                    SelectionBItems = selectionBItems,
                    Tolerance = tolerance
                });
            }

            foreach (KeyValuePair<string, ClashTest> pair in existingByKey)
            {
                if (!activeKeys.Contains(pair.Key)
                    && (!protectedTemplateId.HasValue || pair.Value.Guid != protectedTemplateId.Value))
                {
                    obsoleteIds.Add(pair.Value.Guid);
                }
            }

            return activeSpecs;
        }


        private static List<(Guid Guid, string DisplayName, int Weight)> SyncPlannedTests(
            Document document,
            DocumentClashTests clashData,
            List<PlannedTestSpec> activeSpecs,
            Dictionary<string, ClashTest> existingByKey,
            HashSet<Guid> obsoleteIds,
            ClashTest baseTemplate,
            bool usesCustomTemplate,
            bool skipComplete,
            Progress progress,
            ClashRebuildResult result,
            out bool wasCanceled)
        {
            List<(Guid Guid, string DisplayName, int Weight)> testsToRun = new List<(Guid Guid, string DisplayName, int Weight)>();
            List<Guid> addedIds = new List<Guid>();
            wasCanceled = progress.IsCanceled;

            if (wasCanceled)
            {
                return testsToRun;
            }

            progress.BeginSubOperation(0.05, "Синхронизация списка проверок...");
            bool syncCompleted = false;
            try
            {
                using (Transaction syncTransaction = document.IsActiveTransaction ? null : document.BeginTransaction("Синхронизация проверок коллизий"))
                {
                    try
                    {
                        for (int s = 0; s < activeSpecs.Count; s++)
                        {
                            if (progress.IsCanceled)
                            {
                                wasCanceled = true;
                                break;
                            }

                            PlannedTestSpec spec = activeSpecs[s];
                            if (existingByKey.TryGetValue(spec.Key, out ClashTest existingTest))
                            {
                                if (!string.Equals(existingTest.DisplayName, spec.DisplayName, StringComparison.Ordinal))
                                {
                                    clashData.TestsEditDisplayName(existingTest, spec.DisplayName);
                                    existingTest = ResolveClashTest(clashData, existingTest.Guid) ?? existingTest;
                                    result.RenamedCount++;
                                }

                                if (!MatchesPlannedSettings(existingTest, baseTemplate, usesCustomTemplate, spec))
                                {
                                    using (ClashTest nativeCopy = CreateNativePlannedTest(baseTemplate, usesCustomTemplate, spec))
                                    {
                                        ClashTest updated = UpdateExistingTest(clashData, existingTest, nativeCopy);
                                        testsToRun.Add((updated.Guid, spec.DisplayName, spec.Weight));
                                        result.UpdatedCount++;
                                    }
                                }
                                else if (skipComplete && existingTest.Status == ClashTestStatus.Complete)
                                {
                                    result.SkippedUpToDateCount++;
                                }
                                else
                                {
                                    testsToRun.Add((existingTest.Guid, spec.DisplayName, spec.Weight));
                                    result.RerunCount++;
                                }
                            }
                            else
                            {
                                using (ClashTest nativeCopy = CreateNativePlannedTest(baseTemplate, usesCustomTemplate, spec))
                                {
                                    int addedIndex = clashData.Tests.Count;
                                    clashData.TestsAddCopy(nativeCopy);
                                    ClashTest addedTest = (ClashTest)clashData.Tests[addedIndex];
                                    addedIds.Add(addedTest.Guid);
                                    testsToRun.Add((addedTest.Guid, spec.DisplayName, spec.Weight));
                                    result.AddedCount++;
                                }
                            }

                            if ((s & 7) == 7 || s == activeSpecs.Count - 1)
                            {
                                if (!progress.Update((double)(s + 1) / activeSpecs.Count))
                                {
                                    wasCanceled = true;
                                    break;
                                }
                            }
                        }

                        if (!wasCanceled && obsoleteIds.Count > 0)
                        {
                            SavedItemCollection currentTests = clashData.Tests;
                            for (int i = currentTests.Count - 1; i >= 0; i--)
                            {
                                if (currentTests[i] is ClashTest test && obsoleteIds.Contains(test.Guid))
                                {
                                    string removedName = test.DisplayName;
                                    clashData.TestsRemoveAt(i);
                                    result.RemovedCount++;
                                    LogManager.Info(nameof(ClashDetectHelpers), $"Removed obsolete clash test '{removedName}'.");
                                }
                            }
                        }

                        if (!wasCanceled)
                        {
                            syncCompleted = true;
                        }
                    }
                    catch
                    {
                        for (int i = addedIds.Count - 1; i >= 0; i--)
                        {
                            int rollbackIndex = clashData.Tests.IndexOfGuid(addedIds[i]);
                            if (rollbackIndex >= 0)
                            {
                                clashData.TestsRemoveAt(rollbackIndex);
                            }
                        }

                        throw;
                    }
                    finally
                    {
                        syncTransaction?.Commit();
                    }
                }
            }
            finally
            {
                progress.EndSubOperation(syncCompleted);
            }

            return testsToRun;
        }


        private static int ExecuteScheduledTests(
            Document document,
            DocumentClashTests clashData,
            List<(Guid Guid, string DisplayName, int Weight)> testsToRun,
            Progress progress,
            out bool wasCanceled)
        {
            wasCanceled = progress.IsCanceled;
            if (wasCanceled)
            {
                return 0;
            }

            if (testsToRun.Count == 0)
            {
                progress.Update(1.0);
                return 0;
            }

            int executedCount = 0;
            long remainingWeight = 0;
            for (int i = 0; i < testsToRun.Count; i++)
            {
                remainingWeight += testsToRun[i].Weight;
            }

            for (int i = 0; i < testsToRun.Count; i++)
            {
                if (progress.IsCanceled)
                {
                    wasCanceled = true;
                    break;
                }

                (Guid Guid, string DisplayName, int Weight) item = testsToRun[i];
                double fractionOfRemaining = (double)item.Weight / remainingWeight;
                progress.BeginSubOperation(fractionOfRemaining, $"Проверка {i + 1} из {testsToRun.Count}: {item.DisplayName}");
                bool subCompleted = false;
                try
                {
                    if (!progress.Update(0.0))
                    {
                        wasCanceled = true;
                        break;
                    }

                    ClashTest currentTest = ResolveClashTest(clashData, item.Guid);
                    if (currentTest == null)
                    {
                        throw new InvalidOperationException($"Не удалось найти проверку коллизий «{item.DisplayName}».");
                    }

                    using (Transaction runTransaction = document.IsActiveTransaction ? null : document.BeginTransaction(item.DisplayName))
                    {
                        try
                        {
                            clashData.TestsRunTest(currentTest);
                        }
                        finally
                        {
                            runTransaction?.Commit();
                        }
                    }

                    if (progress.IsCanceled)
                    {
                        wasCanceled = true;
                        break;
                    }

                    ClashTest refreshed = ResolveClashTest(clashData, item.Guid);
                    if (refreshed == null || refreshed.Status != ClashTestStatus.Complete)
                    {
                        throw new InvalidOperationException($"Navisworks не завершил проверку коллизий «{item.DisplayName}».");
                    }

                    executedCount++;
                    subCompleted = true;
                }
                catch (CanceledOperationException)
                {
                    wasCanceled = true;
                    break;
                }
                finally
                {
                    progress.EndSubOperation(subCompleted);
                }

                remainingWeight -= item.Weight;
            }

            if (!wasCanceled)
            {
                progress.Update(1.0);
            }

            return executedCount;
        }


        private sealed class PlannedTestSpec
        {
            public string Key { get; set; }
            public string DisplayName => Key;
            public ModelItem SelectionAItem { get; set; }
            public List<ModelItem> SelectionBItems { get; set; }
            public double Tolerance { get; set; }
            public int Weight => Math.Max(1, SelectionBItems.Count);
        }


        private static Bounds3D ExtractModelBounds(ModelItem item)
        {
            if (item == null || item.IsDisposed)
            {
                return Bounds3D.Unknown;
            }

            try
            {
                using (BoundingBox3D bbox = item.BoundingBox(false))
                {
                    if (bbox == null)
                    {
                        return Bounds3D.Unknown;
                    }

                    if (bbox.IsEmpty)
                    {
                        return Bounds3D.Empty;
                    }

                    using (Point3D min = bbox.Min)
                    using (Point3D max = bbox.Max)
                    {
                        if (min == null || max == null)
                        {
                            return Bounds3D.Unknown;
                        }

                        return Bounds3D.FromMinMax(min.X, min.Y, min.Z, max.X, max.Y, max.Z);
                    }
                }
            }
            catch (Exception ex)
            {
                LogManager.Debug(nameof(ClashDetectHelpers), $"Failed to read bounding box for '{item.DisplayName}': {ex.Message}");
                return Bounds3D.Unknown;
            }
        }


        private static ClashSpatialTestKind MapSpatialTestKind(ClashTestType testType)
        {
            switch (testType)
            {
                case ClashTestType.Hard:
                    return ClashSpatialTestKind.Hard;
                case ClashTestType.HardConservative:
                    return ClashSpatialTestKind.HardConservative;
                case ClashTestType.Clearance:
                    return ClashSpatialTestKind.Clearance;
                case ClashTestType.Duplicate:
                    return ClashSpatialTestKind.Duplicate;
                default:
                    return ClashSpatialTestKind.Custom;
            }
        }


        private static double GetPlannedTolerance(
            ClashTest baseTemplate,
            bool usesCustomTemplate,
            Discipline sourceDiscipline,
            Discipline targetDiscipline,
            double millimetersToDocument)
        {
            if (usesCustomTemplate)
            {
                return baseTemplate.Tolerance;
            }

            double toleranceMm = sourceDiscipline == Discipline.Architecture
                && targetDiscipline == Discipline.Architecture
                ? StandardToleranceMm
                : CriticalToleranceMm;
            return toleranceMm * millimetersToDocument;
        }


        private static ClashTest ResolveClashTest(DocumentClashTests clashData, Guid testId)
        {
            if (clashData == null || testId == Guid.Empty)
            {
                return null;
            }

            ClashTest resolved = clashData.ResolveGuid(testId) as ClashTest;
            if (resolved != null && !resolved.IsDisposed)
            {
                return resolved;
            }

            int index = clashData.Tests.IndexOfGuid(testId);
            if (index >= 0 && clashData.Tests[index] is ClashTest fallback && !fallback.IsDisposed)
            {
                return fallback;
            }

            return null;
        }


        private static Dictionary<ItemFileModel, string> BuildUniqueModelLabels(IReadOnlyList<ItemFileModel> models)
        {
            Dictionary<string, int> nameCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (ItemFileModel model in models)
            {
                string name = model.DisplayName ?? string.Empty;
                nameCounts[name] = nameCounts.TryGetValue(name, out int count) ? count + 1 : 1;
            }

            Dictionary<ItemFileModel, string> labels = new Dictionary<ItemFileModel, string>(models.Count);
            HashSet<string> usedLabels = new HashSet<string>(StringComparer.Ordinal);
            foreach (ItemFileModel model in models)
            {
                string baseName = model.DisplayName ?? string.Empty;
                string candidate = baseName;
                if (nameCounts[baseName] > 1)
                {
                    string filePath = model.GetModelItem()?.Model?.FileName;
                    if (!string.IsNullOrEmpty(filePath))
                    {
                        string qualifier = model.Key.LayerIndex >= 0
                            ? Path.GetFileNameWithoutExtension(filePath)
                            : Path.GetFileName(Path.GetDirectoryName(filePath));
                        if (!string.IsNullOrEmpty(qualifier) && !string.Equals(qualifier, baseName, StringComparison.OrdinalIgnoreCase))
                        {
                            candidate = $"{qualifier}/{baseName}";
                        }
                    }

                    if (usedLabels.Contains(candidate))
                    {
                        int suffix = 2;
                        while (usedLabels.Contains($"{candidate} #{suffix}"))
                        {
                            suffix++;
                        }

                        candidate = $"{candidate} #{suffix}";
                    }
                }

                usedLabels.Add(candidate);
                labels[model] = candidate;
            }

            return labels;
        }


        private static ClashTest CreateNativePlannedTest(
            ClashTest baseTemplate,
            bool usesCustomTemplate,
            PlannedTestSpec spec)
        {
            ClashTest test = (ClashTest)baseTemplate.CreateCopyWithoutChildren();
            try
            {
                test.Guid = Guid.Empty;
                test.DisplayName = spec.DisplayName;
                test.Status = ClashTestStatus.New;

                if (!usesCustomTemplate)
                {
                    test.Tolerance = spec.Tolerance;
                }

                test.SelectionA.Selection.Clear();
                test.SelectionA.Selection.CopyFrom(new[] { spec.SelectionAItem });
                test.SelectionB.Selection.Clear();
                test.SelectionB.Selection.CopyFrom(spec.SelectionBItems);
                return test;
            }
            catch
            {
                test.Dispose();
                throw;
            }
        }


        private static bool MatchesPlannedSettings(
            ClashTest existing,
            ClashTest baseTemplate,
            bool usesCustomTemplate,
            PlannedTestSpec spec)
        {
            if (existing.TestType != baseTemplate.TestType
                || !string.Equals(existing.CustomTestName, baseTemplate.CustomTestName, StringComparison.Ordinal)
                || !(Math.Abs(existing.Tolerance - spec.Tolerance) <= 1e-9)
                || existing.MergeComposites != baseTemplate.MergeComposites
                || existing.SimulationType != baseTemplate.SimulationType
                || !(Math.Abs(existing.SimulationStep - baseTemplate.SimulationStep) <= 1e-9)
                || existing.Priority != baseTemplate.Priority
                || existing.SelectionA.PrimitiveTypes != baseTemplate.SelectionA.PrimitiveTypes
                || existing.SelectionA.SelfIntersect != baseTemplate.SelectionA.SelfIntersect
                || existing.SelectionB.PrimitiveTypes != baseTemplate.SelectionB.PrimitiveTypes
                || existing.SelectionB.SelfIntersect != baseTemplate.SelectionB.SelfIntersect)
            {
                return false;
            }

            bool ignoreRulesMatch = usesCustomTemplate
                ? existing.IgnoreRules.ValueEquals(baseTemplate.IgnoreRules)
                : existing.IgnoreRules.Count == 0;
            if (!ignoreRulesMatch)
            {
                return false;
            }

            return MatchesExplicitSelection(existing.SelectionA.Selection, spec.SelectionAItem)
                && MatchesExplicitSelection(existing.SelectionB.Selection, spec.SelectionBItems);
        }


        private static bool MatchesExplicitSelection(Selection selection, ModelItem expectedItem)
        {
            if (selection == null || selection.HasSelectionSources || !selection.HasExplicitSelection)
            {
                return false;
            }

            ModelItemCollection explicitItems = selection.ExplicitSelection;
            return explicitItems != null && explicitItems.Count == 1 && Equals(explicitItems[0], expectedItem);
        }


        private static bool MatchesExplicitSelection(Selection selection, IReadOnlyList<ModelItem> expectedItems)
        {
            if (selection == null || selection.HasSelectionSources || !selection.HasExplicitSelection)
            {
                return false;
            }

            ModelItemCollection explicitItems = selection.ExplicitSelection;
            if (explicitItems == null || explicitItems.Count != expectedItems.Count)
            {
                return false;
            }

            HashSet<ModelItem> expectedSet = new HashSet<ModelItem>(expectedItems);
            return expectedSet.Count == explicitItems.Count && expectedSet.SetEquals(explicitItems.Cast<ModelItem>());
        }


        private static ClashTest UpdateExistingTest(DocumentClashTests clashData, ClashTest existing, ClashTest plannedTest)
        {
            Guid existingId = existing.Guid;
            plannedTest.Status = existing.Status == ClashTestStatus.New ? ClashTestStatus.New : ClashTestStatus.Old;

            // TestsEditTestFromCopy returns early after enabling MergeComposites from false -> true.
            bool needsSecondPass = !existing.MergeComposites && plannedTest.MergeComposites;
            clashData.TestsEditTestFromCopy(existing, plannedTest);
            ClashTest refreshed = ResolveClashTest(clashData, existingId);
            if (refreshed == null)
            {
                throw new InvalidOperationException("Не удалось найти обновлённую проверку коллизий.");
            }

            if (!needsSecondPass)
            {
                return refreshed;
            }

            clashData.TestsEditTestFromCopy(refreshed, plannedTest);
            refreshed = ResolveClashTest(clashData, existingId);
            if (refreshed == null)
            {
                throw new InvalidOperationException("Не удалось найти обновлённую проверку коллизий.");
            }

            return refreshed;
        }


        internal static int CountClashResults(GroupItem group)
        {
            if (group == null || group.IsDisposed)
            {
                return 0;
            }

            SavedItemCollection children = group.Children;
            if (children == null || children.Count == 0)
            {
                return 0;
            }

            int count = 0;
            foreach (SavedItem child in children)
            {
                if (child is ClashResultGroup clashGroup)
                {
                    count += clashGroup.Children?.Count ?? 0;
                }
                else if (child is GroupItem nestedGroup)
                {
                    count += CountClashResults(nestedGroup);
                }
                else if (child is ClashResult)
                {
                    count++;
                }
            }

            return count;
        }


        internal static IEnumerable<ClashResult> EnumerateClashResults(GroupItem group)
        {
            foreach (SavedItem child in group.Children)
            {
                if (child is GroupItem groupItem)
                {
                    foreach (ClashResult result in EnumerateClashResults(groupItem))
                    {
                        yield return result;
                    }
                }
                else if (child is ClashResult clash)
                {
                    yield return clash;
                }
            }
        }


        public static void SaveAssemblyAsNwf(string projectPath, List<string> fileNames)
        {
            if (!ProjectStructureHelper.TryGetProjectContentRoot(projectPath, out string projectRoot))
            {
                return;
            }

            string saveFileName = $"{FileNameHelper.GetCommonName(fileNames)}_00_M3.nwf";
            string saveDirectory = Path.Combine(projectRoot, "X_BIM");
            string targetFilePath = Path.Combine(saveDirectory, saveFileName);

            IWin32Window owner = NavisApplication.Gui.MainWindow;
            try
            {
                Directory.CreateDirectory(saveDirectory);

                Document activeDocument = NavisApplication.ActiveDocument;
                if (activeDocument == null)
                {
                    throw new InvalidOperationException("Нет активного документа Navisworks для сохранения.");
                }

                activeDocument.SaveFile(targetFilePath);
                LogManager.Info(nameof(ClashDetectHelpers), $"Saved Navisworks assembly to '{targetFilePath}'.");
            }
            catch (Exception ex)
            {
                LogManager.Error(nameof(ClashDetectHelpers), $"Failed to save Navisworks file '{targetFilePath}'.", ex);
                _ = MessageBox.Show(owner, $"Error: {ex.Message}\n{ex.InnerException}");
            }
        }
    }
}
