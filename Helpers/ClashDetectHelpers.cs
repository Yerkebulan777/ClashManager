using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using GroupItem = Autodesk.Navisworks.Api.GroupItem;
using Model = Autodesk.Navisworks.Api.Model;
using NavisApplication = Autodesk.Navisworks.Api.Application;


namespace ClashManager.Helpers
{
    internal sealed class ClashRebuildResult
    {
        public bool HasEnoughModels { get; set; }
        public bool WasCanceled { get; set; }
        public bool WasProcessingCanceled { get; set; }
        public int AddedCount { get; set; }
        public int UpdatedCount { get; set; }
        public int RenamedCount { get; set; }
        public int RerunCount { get; set; }
        public IReadOnlyList<Guid> ExecutedTestIds { get; set; } = Array.Empty<Guid>();
        public int ExecutedCount => ExecutedTestIds.Count;
        public int PendingRunCount { get; set; }
        public bool CanExport(int currentTestCount) =>
            HasEnoughModels && !WasCanceled && PendingRunCount > 0
            && ExecutedCount == PendingRunCount && ExecutedCount == currentTestCount;

        public int SkippedUpToDateCount { get; set; }
        public int SkippedNonOverlappingTests { get; set; }
        public int PrunedTargetPairs { get; set; }
        public int RemovedCount { get; set; }
        public int RemovedDuplicateCount { get; set; }
        public TimeSpan Elapsed { get; set; }
    }

    internal static class ClashDetectHelpers
    {
        private const double RunFractionBeforeResultProcessing = 0.9;

        public static List<string> GetNavisModels(Document document, string projectPath, out List<string> failedNames,
            ICollection<string> onlyPaths = null)
        {
            failedNames = new List<string>();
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
                if (onlyPaths != null && !onlyPaths.Contains(file.FullName))
                {
                    continue;
                }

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
                if (IsOutdated(model))
                {
                    LogManager.Warn(nameof(ClashDetectHelpers), $"Skipped outdated model file: '{modelFileName}'");
                    continue;
                }

                Discipline discipline = ProjectStructureHelper.ResolveModelDiscipline(modelPath, modelFileName);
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
                            output.Add(CreateItemModel(item, model.Guid, childIndex, modelPath, discipline));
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
                    output.Add(CreateItemModel(rootItem, model.Guid, -1, modelPath, discipline));
                }
            }

            return output;
        }


        /// <summary>Names of the models that <see cref="GetModelItemCollection"/> leaves out of the checks.</summary>
        public static List<string> GetOutdatedModelNames(Document doc)
        {
            return doc.Models
                .Where(model => model.RootItem != null && model.RootItem.HasModel && IsOutdated(model))
                .Select(model => Path.GetFileName(model.FileName))
                .ToList();
        }


        private static bool IsOutdated(Model model)
        {
            return !string.IsNullOrEmpty(model.SourceFileName)
                && IsOlderThanSource(PathHelper.GetUNCPath(model.FileName), PathHelper.GetUNCPath(model.SourceFileName));
        }


        internal static bool IsOlderThanSource(string modelPath, string sourcePath)
        {
            return !string.Equals(modelPath, sourcePath, StringComparison.OrdinalIgnoreCase)
                && File.Exists(modelPath) && File.Exists(sourcePath)
                && File.GetLastWriteTimeUtc(modelPath) < File.GetLastWriteTimeUtc(sourcePath);
        }


        private static ItemFileModel CreateItemModel(ModelItem item, Guid modelId, int childIndex, string modelPath, Discipline discipline)
        {
            return new ItemFileModel(item, modelId, childIndex, modelPath)
            {
                ProjectDiscipline = discipline,
                IsEnabled = discipline != Discipline.Undefined
            };
        }


        public static List<ClashTestModel> GetClashTestModelCollection(Document document, ISet<string> excludedFromReport)
        {
            DocumentClashTests clashData = document.GetClash()?.TestsData;
            if (clashData == null)
            {
                return new List<ClashTestModel>();
            }

            return clashData.RootTests().OfType<ClashTest>()
                .Select(test => new ClashTestModel(test, excludedFromReport))
                .ToList();
        }


        public static ClashRebuildResult RebuildClashTests(
            Document document,
            DocumentClashTests clashData,
            List<ItemFileModel> models,
            bool skipComplete,
            bool groupResults = true,
            bool clearExistingTests = false)
        {
            List<ItemFileModel> enabledModels = GetCheckableModels(models);
            if (enabledModels.Count < 2)
            {
                return new ClashRebuildResult();
            }

            Stopwatch stopwatch = Stopwatch.StartNew();
            double millimetersToDocument = UnitConversion.ScaleFactor(Units.Millimeters, document.Units);

            ClashTest baseTemplate = CreateBaseTemplate();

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
                    // Plan before deleting: an empty plan must not cost the user the existing tests.
                    ClashSyncPlan<ClashTest, PlannedTestSpec> plan = PlanClashTestSync(
                        clearExistingTests ? new List<ClashTest>() : clashData.RootTests().OfType<ClashTest>().ToList(),
                        planGroups,
                        modelLabels,
                        millimetersToDocument,
                        baseTemplate,
                        skipComplete);
                    totalPlanned = plan.Operations.Count;
                    result.SkippedNonOverlappingTests = plan.SkippedNonOverlappingTests;
                    result.PrunedTargetPairs = plan.PrunedTargetPairs;

                    if (clearExistingTests && totalPlanned > 0 && !progress.IsCanceled)
                    {
                        result.RemovedCount += ClearAllClashTests(document, clashData);
                    }

                    List<(Guid Guid, string DisplayName, int Weight)> testsToRun = ApplyClashTestSyncPlan(
                        document,
                        clashData,
                        plan,
                        baseTemplate,
                        progress,
                        result,
                        out wasCanceled);

                    result.PendingRunCount = testsToRun.Count;

                    if (!wasCanceled)
                    {
                        result.ExecutedTestIds = ExecuteScheduledTests(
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

                result.WasCanceled = wasCanceled;
                ProcessExecutedResults(document, clashData, models, progress, result, groupResults);
                wasCanceled = result.WasCanceled;
                stopwatch.Stop();
                result.Elapsed = stopwatch.Elapsed;

                string duplicatesLog = result.RemovedDuplicateCount > 0
                    ? $", {result.RemovedDuplicateCount} inner duct duplicate(s) removed"
                    : string.Empty;
                LogManager.Info(
                    nameof(ClashDetectHelpers),
                    $"Synced {totalPlanned} clash test(s) from {enabledModels.Count} enabled model(s) in {stopwatch.Elapsed.TotalSeconds:F2}s: " +
                    $"{result.ExecutedCount}/{result.PendingRunCount} executed ({result.AddedCount} added, {result.UpdatedCount} updated, {result.RenamedCount} renamed, {result.RerunCount} rerun), " +
                    $"{result.SkippedUpToDateCount} skipped up-to-date, {result.SkippedNonOverlappingTests} skipped non-overlapping, " +
                    $"{result.PrunedTargetPairs} target pair(s) pruned, {result.RemovedCount} removed{duplicatesLog}" +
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


        // Names the built-in rebuild would give its tests, without touching the document.
        public static List<string> GetPlannedTestNames(Document document, List<ItemFileModel> models)
        {
            List<ItemFileModel> enabledModels = GetCheckableModels(models);
            if (enabledModels.Count < 2)
            {
                return new List<string>();
            }

            double millimetersToDocument = UnitConversion.ScaleFactor(Units.Millimeters, document.Units);
            Progress progress = NavisApplication.BeginProgress("Проверка коллизий", "Подготовка списка проверок...");
            try
            {
                using (ClashTest baseTemplate = CreateBaseTemplate())
                {
                    List<PlannedModelGroup<ItemFileModel>> planGroups = PrepareClashPlan(enabledModels, baseTemplate,
                        millimetersToDocument, progress, out Dictionary<ItemFileModel, string> modelLabels, out bool wasCanceled);
                    if (wasCanceled || planGroups == null)
                    {
                        return null;
                    }

                    return PlanClashTestSync(new List<ClashTest>(), planGroups, modelLabels, millimetersToDocument, baseTemplate, false)
                        .Operations.Select(operation => operation.Spec.DisplayName)
                        .ToList();
                }
            }
            finally
            {
                NavisApplication.EndProgress();
            }
        }


        private static List<ItemFileModel> GetCheckableModels(List<ItemFileModel> models)
        {
            return models
                .Where(model => model.IsEnabled && model.ProjectDiscipline != Discipline.Undefined
                    && model.GetModelItem() != null && !model.GetModelItem().IsDisposed)
                .ToList();
        }


        private static ClashTest CreateBaseTemplate()
        {
            return new ClashTest
            {
                TestType = ClashTestType.Hard,
                SimulationType = SimulationType.None,
                SimulationStep = 0,
                MergeComposites = true
            };
        }


        internal static int ClearAllClashTests(Document document, DocumentClashTests clashData)
        {
            if (document == null || document.IsDisposed || clashData == null)
            {
                return 0;
            }

            int removedCount = 0;
            using (Transaction transaction = document.IsActiveTransaction ? null : document.BeginTransaction("Удаление текущих проверок"))
            {
                try
                {
                    for (int i = clashData.RootTests().Count - 1; i >= 0; i--)
                    {
                        SavedItemCollection currentTests = clashData.RootTests();
                        if (i < currentTests.Count && currentTests[i] is ClashTest)
                        {
                            int countBefore = currentTests.Count;
                            clashData.RemoveRootTestAt(i);
                            if (clashData.RootTests().Count < countBefore)
                            {
                                removedCount++;
                            }
                        }
                    }
                }
                finally
                {
                    transaction?.Commit();
                }
            }

            if (removedCount > 0)
            {
                LogManager.Info(nameof(ClashDetectHelpers), $"Cleared {removedCount} existing clash test(s) before running clash update.");
            }

            return removedCount;
        }


        /// <summary>Runs only the root-level clash tests with the given names (e.g. just imported from an XML template).</summary>
        public static ClashRebuildResult RunTestsByName(
            Document document,
            DocumentClashTests clashData,
            ICollection<string> names,
            IReadOnlyList<ItemFileModel> models,
            bool groupResults = true)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            HashSet<string> nameSet = new HashSet<string>(names, StringComparer.Ordinal);
            List<(Guid Guid, string DisplayName, int Weight)> testsToRun = clashData.RootTests().OfType<ClashTest>()
                .Where(test => nameSet.Remove(test.DisplayName))
                .Select(test => (test.Guid, test.DisplayName, 1))
                .ToList();

            if (nameSet.Count > 0 || testsToRun.Count != clashData.RootTests().Count)
            {
                throw new InvalidOperationException("Состав проверок в документе не совпадает с XML-шаблоном.");
            }

            ClashRebuildResult result = new ClashRebuildResult { HasEnoughModels = true, PendingRunCount = testsToRun.Count };
            if (testsToRun.Count > 0)
            {
                Progress progress = null;
                try
                {
                    progress = NavisApplication.BeginProgress("Проверка коллизий", "Запуск проверок шаблона...");
                    document.StartDisableUndo();
                    try
                    {
                        result.ExecutedTestIds = ExecuteScheduledTests(
                            document, clashData, testsToRun, progress, out bool wasCanceled);
                        result.WasCanceled = wasCanceled;
                    }
                    finally
                    {
                        document.EndDisableUndo();
                    }

                    ProcessExecutedResults(document, clashData, models, progress, result, groupResults);
                }
                finally
                {
                    if (progress != null)
                    {
                        NavisApplication.EndProgress();
                    }
                }
            }

            result.Elapsed = stopwatch.Elapsed;
            string duplicatesLog = result.RemovedDuplicateCount > 0
                ? $", {result.RemovedDuplicateCount} inner duct duplicate(s) removed"
                : string.Empty;
            LogManager.Info(nameof(ClashDetectHelpers), $"Ran {result.ExecutedCount}/{result.PendingRunCount} template clash test(s) in {result.Elapsed.TotalSeconds:F2}s{duplicatesLog}" + (result.WasCanceled ? " [CANCELED]." : "."));
            return result;
        }


        private static List<PlannedModelGroup<ItemFileModel>> PrepareClashPlan(
            List<ItemFileModel> enabledModels,
            ClashTest baseTemplate,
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
                        double tolerance = ClashSyncRules.GetPlannedTolerance(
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


        private static ClashSyncPlan<ClashTest, PlannedTestSpec> PlanClashTestSync(
            List<ClashTest> existingTests,
            List<PlannedModelGroup<ItemFileModel>> planGroups,
            Dictionary<ItemFileModel, string> modelLabels,
            double millimetersToDocument,
            ClashTest baseTemplate,
            bool skipComplete)
        {
            List<PlannedClashGroup<PlannedTestSpec>> groups = new List<PlannedClashGroup<PlannedTestSpec>>(planGroups.Count);
            for (int i = 0; i < planGroups.Count; i++)
            {
                PlannedModelGroup<ItemFileModel> group = planGroups[i];
                string key = ClashTestOptimizationHelper.GetManagedTestName(modelLabels[group.Source], group.TargetDiscipline);
                groups.Add(new PlannedClashGroup<PlannedTestSpec>
                {
                    Key = key,
                    HasOverlappingTargets = group.HasOverlappingTargets,
                    PrunedTargetCount = group.PrunedTargetCount,
                    OverlappingSpec = CreatePlannedSpec(key, group, group.Targets, millimetersToDocument),
                    AllTargetsSpec = CreatePlannedSpec(key, group, group.AllTargets, millimetersToDocument)
                });
            }

            ClashSyncPlanner<ClashTest, PlannedTestSpec> planner = new ClashSyncPlanner<ClashTest, PlannedTestSpec>(
                existingTests,
                test => test.DisplayName,
                test => EnumerateClashResults(test).Any(),
                test => test.Status == ClashTestStatus.Complete,
                (test, spec) => MatchesPlannedSettings(test, baseTemplate, spec));
            return planner.Plan(groups, skipComplete);
        }


        private static PlannedTestSpec CreatePlannedSpec(
            string key,
            PlannedModelGroup<ItemFileModel> group,
            IReadOnlyList<ItemFileModel> targets,
            double millimetersToDocument)
        {
            List<ModelItem> selectionBItems = new List<ModelItem>(targets.Count);
            for (int t = 0; t < targets.Count; t++)
            {
                selectionBItems.Add(targets[t].GetModelItem());
            }

            return new PlannedTestSpec
            {
                Key = key,
                SelectionAItem = group.Source.GetModelItem(),
                SelectionBItems = selectionBItems,
                Tolerance = ClashSyncRules.GetPlannedTolerance(
                    group.Source.ProjectDiscipline,
                    group.TargetDiscipline,
                    millimetersToDocument)
            };
        }


        private static List<(Guid Guid, string DisplayName, int Weight)> ApplyClashTestSyncPlan(
            Document document,
            DocumentClashTests clashData,
            ClashSyncPlan<ClashTest, PlannedTestSpec> plan,
            ClashTest baseTemplate,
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
                        int operationCount = plan.Operations.Count;
                        for (int s = 0; s < operationCount; s++)
                        {
                            if (progress.IsCanceled)
                            {
                                wasCanceled = true;
                                break;
                            }

                            ClashSyncOperation<ClashTest, PlannedTestSpec> operation = plan.Operations[s];
                            PlannedTestSpec spec = operation.Spec;
                            if (operation.Action == ClashSyncAction.Add)
                            {
                                using (ClashTest nativeCopy = CreateNativePlannedTest(baseTemplate, spec))
                                {
                                    int addedIndex = clashData.RootTests().Count;
                                    clashData.AddRootTestCopy(nativeCopy);
                                    ClashTest addedTest = (ClashTest)clashData.RootTests()[addedIndex];
                                    addedIds.Add(addedTest.Guid);
                                    testsToRun.Add((addedTest.Guid, spec.DisplayName, spec.Weight));
                                    result.AddedCount++;
                                }
                            }
                            else
                            {
                                ClashTest existingTest = operation.ExistingTest;
                                if (operation.NeedsRename)
                                {
                                    clashData.TestsEditDisplayName(existingTest, spec.DisplayName);
                                    existingTest = ResolveClashTest(clashData, existingTest.Guid) ?? existingTest;
                                    result.RenamedCount++;
                                }

                                if (operation.Action == ClashSyncAction.Update)
                                {
                                    using (ClashTest nativeCopy = CreateNativePlannedTest(baseTemplate, spec))
                                    {
                                        ClashTest updated = UpdateExistingTest(clashData, existingTest, nativeCopy);
                                        testsToRun.Add((updated.Guid, spec.DisplayName, spec.Weight));
                                        result.UpdatedCount++;
                                    }
                                }
                                else if (operation.Action == ClashSyncAction.SkipUpToDate)
                                {
                                    result.SkippedUpToDateCount++;
                                }
                                else
                                {
                                    testsToRun.Add((existingTest.Guid, spec.DisplayName, spec.Weight));
                                    result.RerunCount++;
                                }
                            }

                            if ((s & 7) == 7 || s == operationCount - 1)
                            {
                                if (!progress.Update((double)(s + 1) / operationCount))
                                {
                                    wasCanceled = true;
                                    break;
                                }
                            }
                        }

                        if (!wasCanceled && plan.ObsoleteTests.Count > 0)
                        {
                            HashSet<Guid> obsoleteIds = new HashSet<Guid>(plan.ObsoleteTests.Select(test => test.Guid));
                            SavedItemCollection currentTests = clashData.RootTests();
                            for (int i = currentTests.Count - 1; i >= 0; i--)
                            {
                                if (currentTests[i] is ClashTest test && obsoleteIds.Contains(test.Guid))
                                {
                                    string removedName = test.DisplayName;
                                    clashData.RemoveRootTestAt(i);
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
                            int rollbackIndex = clashData.RootTests().IndexOfGuid(addedIds[i]);
                            if (rollbackIndex >= 0)
                            {
                                clashData.RemoveRootTestAt(rollbackIndex);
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


        private static IReadOnlyList<Guid> ExecuteScheduledTests(
            Document document,
            DocumentClashTests clashData,
            List<(Guid Guid, string DisplayName, int Weight)> testsToRun,
            Progress progress,
            out bool wasCanceled)
        {
            bool completed = false;
            double fraction = testsToRun.Count > 0 ? RunFractionBeforeResultProcessing : 1.0;
            progress.BeginSubOperation(fraction, "Выполнение проверок...");
            try
            {
                IReadOnlyList<Guid> executedTests = RunScheduledTests(document, clashData, testsToRun, progress, out wasCanceled);
                completed = !wasCanceled;
                return executedTests;
            }
            finally
            {
                progress.EndSubOperation(completed);
            }
        }


        private static void ProcessExecutedResults(
            Document document,
            DocumentClashTests clashData,
            IReadOnlyList<ItemFileModel> models,
            Progress progress,
            ClashRebuildResult result,
            bool groupResults)
        {
            if (result.WasCanceled || result.ExecutedCount == 0 || document.IsDisposed
                || !ReferenceEquals(document, NavisApplication.ActiveDocument))
            {
                return;
            }

            List<ClashTest> tests = result.ExecutedTestIds
                .Select(id => ResolveClashTest(clashData, id))
                .ToList();
            if (tests.Contains(null))
            {
                throw new InvalidOperationException("Не удалось найти все выполненные проверки для обработки результатов.");
            }

            if (progress.IsCanceled)
            {
                result.WasProcessingCanceled = true;
                return;
            }

            bool completed = false;
            progress.BeginSubOperation(1.0, groupResults ? "Обработка результатов..." : "Удаление дублей изоляции...");
            try
            {
                if (groupResults)
                {
                    ClashGroupingResult groupingResult = ClashGroupingHelpers.Group(
                        document, clashData, tests, models, progress);
                    result.WasProcessingCanceled = groupingResult.WasCanceled;
                    result.RemovedDuplicateCount = groupingResult.RemovedDuplicateCount;
                }
                else
                {
                    result.RemovedDuplicateCount = ClashDuctInsulationDeduplicatorHelper.DeduplicateTests(
                        document, clashData, tests, progress, out bool canceled);
                    result.WasProcessingCanceled = canceled;
                }

                completed = !result.WasProcessingCanceled;
            }
            finally
            {
                progress.EndSubOperation(completed);
            }
        }


        // Runs clash checks with temporary visibility (show all except exclusions) and restores the prior view afterward.
        internal static TResult RunWithTemporaryVisibility<TResult>(
            int hiddenBeforeCount,
            int exclusionCount,
            Action resetAllHidden,
            Action hideExclusions,
            Action restoreVisibility,
            Func<TResult> run)
        {
            bool visibilityChanged = false;
            try
            {
                if (hiddenBeforeCount > 0)
                {
                    visibilityChanged = true;
                    resetAllHidden();
                }

                if (exclusionCount > 0)
                {
                    visibilityChanged = true;
                    hideExclusions();
                }

                return run();
            }
            finally
            {
                if (visibilityChanged)
                {
                    restoreVisibility();
                }
            }
        }


        private static IReadOnlyList<Guid> RunScheduledTests(
            Document document,
            DocumentClashTests clashData,
            List<(Guid Guid, string DisplayName, int Weight)> testsToRun,
            Progress progress,
            out bool wasCanceled)
        {
            wasCanceled = progress.IsCanceled;
            if (wasCanceled)
            {
                return Array.Empty<Guid>();
            }

            if (testsToRun.Count == 0)
            {
                wasCanceled = !progress.Update(1.0);
                return Array.Empty<Guid>();
            }

            // Snapshot current visibility and exclusions in native collections so the document returns to its exact prior state.
            var timer = Stopwatch.StartNew();
            string stage = "find hidden";
            LogManager.Info(nameof(ClashDetectHelpers), $"Starting clash checks: tests={testsToRun.Count}, models={document.Models.Count}.");
            try
            {
                using (var hiddenBefore = NavisSearchHelper.FindHiddenCollection(document))
                {
                    stage = "find exclusions";
                    using (var exclusions = NavisSearchHelper.FindExclusions(document))
                    {
                        int count = exclusions?.Count ?? 0;
                        bool canceled = false;
                        IReadOnlyList<Guid> executed = RunWithTemporaryVisibility(
                            hiddenBefore.Count,
                            count,
                            () =>
                            {
                                stage = "show hidden items";
                                document.Models.ResetAllHidden();
                                LogManager.Info(nameof(ClashDetectHelpers),
                                    $"Temporarily showed hidden items for clash checks: items={hiddenBefore.Count}.");
                            },
                            () =>
                            {
                                stage = "hide exclusions";
                                document.Models.SetHidden(exclusions, true);
                                LogManager.Info(nameof(ClashDetectHelpers), $"Hidden for clash checks: items={count}.");
                            },
                            () =>
                            {
                                if (!document.IsDisposed)
                                {
                                    string previousStage = stage;
                                    stage = "restore visibility";
                                    NavisSearchHelper.RestoreVisibility(document, hiddenBefore);
                                    stage = previousStage;
                                }
                            },
                            () =>
                            {
                                stage = "run tests";
                                var runExecuted = ExecuteTests(document, clashData, testsToRun, progress, out canceled);
                                LogManager.Info(nameof(ClashDetectHelpers),
                                    $"Checks executed={runExecuted.Count}/{testsToRun.Count}, canceled={canceled}, elapsedMs={timer.ElapsedMilliseconds}.");
                                return runExecuted;
                            });
                        wasCanceled = canceled;
                        return executed;
                    }
                }
            }
            catch (Exception ex)
            {
                LogManager.Warn(nameof(ClashDetectHelpers), $"Stopped at '{stage}': {ex.GetType().Name}, elapsedMs={timer.ElapsedMilliseconds}.");
                throw;
            }
        }

        private static IReadOnlyList<Guid> ExecuteTests(Document document, DocumentClashTests clashData,
            List<(Guid Guid, string DisplayName, int Weight)> testsToRun, Progress progress, out bool wasCanceled)
        {
            wasCanceled = false;
            List<Guid> executedTestIds = new List<Guid>(testsToRun.Count);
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
                        clashData.TestsRunTest(currentTest);
                        runTransaction?.Commit();
                    }

                    ClashTest refreshed = ResolveClashTest(clashData, item.Guid);
                    if (refreshed == null || refreshed.Status != ClashTestStatus.Complete)
                    {
                        if (progress.IsCanceled)
                        {
                            wasCanceled = true;
                            break;
                        }

                        throw new InvalidOperationException($"Navisworks не завершил проверку коллизий «{item.DisplayName}».");
                    }

                    executedTestIds.Add(item.Guid);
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
                // Все проверки уже выполнены: поздняя отмена не должна отбрасывать готовый запуск.
                progress.Update(1.0);
            }

            return executedTestIds;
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


        internal static Bounds3D ExtractModelBounds(ModelItem item, double scale = 1.0)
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

                        return Bounds3D.FromMinMax(
                            min.X * scale,
                            min.Y * scale,
                            min.Z * scale,
                            max.X * scale,
                            max.Y * scale,
                            max.Z * scale);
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


        internal static ClashTest ResolveClashTest(DocumentClashTests clashData, Guid testId)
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

            int index = clashData.RootTests().IndexOfGuid(testId);
            if (index >= 0 && clashData.RootTests()[index] is ClashTest fallback && !fallback.IsDisposed)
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
            PlannedTestSpec spec)
        {
            ClashTest test = (ClashTest)baseTemplate.CreateCopyWithoutChildren();
            try
            {
                test.Guid = Guid.Empty;
                test.DisplayName = spec.DisplayName;
                test.Status = ClashTestStatus.New;
                test.Tolerance = spec.Tolerance;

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

            if (existing.IgnoreRules.Count != 0)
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
            return expectedSet.Count == explicitItems.Count && expectedSet.SetEquals(explicitItems);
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


        internal static string GetAssemblyNwfPath(string projectRoot, List<string> modelPaths)
        {
            return Path.Combine(projectRoot, "X_BIM", FileNameHelper.GetAssemblyFileName(modelPaths));
        }


        public static void SaveAssemblyAsNwf(string projectPath, Func<string, bool> confirmOverwrite)
        {
            if (!ProjectStructureHelper.TryGetProjectContentRoot(projectPath, out string projectRoot))
            {
                return;
            }

            Document activeDocument = NavisApplication.ActiveDocument;
            if (activeDocument == null)
            {
                throw new InvalidOperationException("Нет активного документа Navisworks для сохранения.");
            }

            List<string> loadedModelPaths = activeDocument.Models
                .Select(model => model.FileName)
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(PathHelper.GetUNCPath)
                .ToList();
            if (loadedModelPaths.Count == 0)
            {
                throw new InvalidOperationException("В активном документе Navisworks нет загруженных моделей.");
            }

            string targetFilePath = GetAssemblyNwfPath(projectRoot, loadedModelPaths);
            Directory.CreateDirectory(Path.GetDirectoryName(targetFilePath));

            // Re-saving the file that is already open loses nothing; any other existing file may hold tests and statuses.
            bool isOpenFile = string.Equals(PathHelper.GetUNCPath(ExportHelpers.GetDocumentFilePath(activeDocument)),
                PathHelper.GetUNCPath(targetFilePath), StringComparison.OrdinalIgnoreCase);
            if (!isOpenFile && File.Exists(targetFilePath) && !confirmOverwrite(targetFilePath))
            {
                LogManager.Info(nameof(ClashDetectHelpers), $"Kept existing '{targetFilePath}', assembly not saved.");
                return;
            }

            activeDocument.SaveFile(targetFilePath);
            LogManager.Info(nameof(ClashDetectHelpers), $"Saved Navisworks assembly to '{targetFilePath}'.");
        }
    }
}
