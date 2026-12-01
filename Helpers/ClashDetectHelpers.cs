using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using GroupItem = Autodesk.Navisworks.Api.GroupItem;
using Model = Autodesk.Navisworks.Api.Model;
using NavisApplication = Autodesk.Navisworks.Api.Application;


namespace ClashManager.Helpers
{
    internal static class ClashDetectHelpers
    {
        private const double CriticalToleranceMm = 50;
        private const double StandardToleranceMm = 100;
        internal const string GeneratedTestPrefix = "[CM] ";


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
            return clashData == null
                ? new List<ClashTestModel>()
                : clashData.Tests.OfType<ClashTest>()
                    .Select(test => new ClashTestModel(test, document.Units)).ToList();
        }


        public static bool RebuildClashTests(
            Document document,
            DocumentClashTests clashData,
            List<ItemFileModel> models,
            bool skipComplete,
            Guid? templateTestId,
            out bool allUpToDate)
        {
            allUpToDate = false;

            List<ItemFileModel> enabledModels = models
                .Where(model => model.IsEnabled && model.ProjectDiscipline != Discipline.Undefined
                    && model.GetModelItem() != null && !model.GetModelItem().IsDisposed)
                .ToList();

            if (enabledModels.Count < 2)
            {
                return false;
            }

            ClashTest templateTest = null;
            if (templateTestId.HasValue && templateTestId.Value != Guid.Empty)
            {
                int templateIndex = clashData.Tests.IndexOfGuid(templateTestId.Value);
                if (templateIndex < 0 || !(clashData.Tests[templateIndex] is ClashTest resolvedTemplate))
                {
                    throw new InvalidOperationException("Выбранный шаблон проверки не найден в документе.");
                }

                templateTest = resolvedTemplate;
            }

            double millimetersToDocument = UnitConversion.ScaleFactor(Units.Millimeters, document.Units);
            Dictionary<ItemFileModel, string> modelLabels = BuildUniqueModelLabels(enabledModels);
            List<(string Key, ClashTest Test)> plannedTests = new List<(string Key, ClashTest Test)>();
            try
            {
                foreach (var (model, targets) in EnumerateTestSelections(enabledModels))
                {
                    string key = $"{modelLabels[model]} vs {targets.Key}";
                    plannedTests.Add((key, CreatePlannedTest(model, targets, key, millimetersToDocument, templateTest)));
                }

                allUpToDate = SyncGeneratedTests(clashData, plannedTests, enabledModels.Count, skipComplete);
            }
            finally
            {
                foreach (var (_, test) in plannedTests)
                {
                    test.Dispose();
                }
            }

            return true;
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


        private static ClashTest CreatePlannedTest(
            ItemFileModel model,
            IGrouping<Discipline, ItemFileModel> targets,
            string key,
            double millimetersToDocument,
            ClashTest templateTest)
        {
            using (ModelItemCollection selectA = new ModelItemCollection())
            using (ModelItemCollection selectB = new ModelItemCollection())
            {
                selectA.Add(model.GetModelItem());
                selectB.AddRange(targets.Select(target => target.GetModelItem()));

                ClashTest test = templateTest != null
                    ? (ClashTest)templateTest.CreateCopyWithoutChildren()
                    : new ClashTest();
                try
                {
                    test.Guid = Guid.Empty;
                    test.DisplayName = $"{GeneratedTestPrefix}{key}";
                    test.Status = ClashTestStatus.New;

                    if (templateTest == null)
                    {
                        test.TestType = ClashTestType.Hard;
                        test.SimulationType = SimulationType.None;
                        test.SimulationStep = 0;
                        test.MergeComposites = true;
                        double toleranceMm = model.ProjectDiscipline == Discipline.Architecture
                            && targets.Key == Discipline.Architecture ? StandardToleranceMm : CriticalToleranceMm;
                        test.Tolerance = toleranceMm * millimetersToDocument;
                    }

                    test.SelectionA.Selection.Clear();
                    test.SelectionA.Selection.CopyFrom(selectA);
                    test.SelectionB.Selection.Clear();
                    test.SelectionB.Selection.CopyFrom(selectB);
                    return test;
                }
                catch
                {
                    test.Dispose();
                    throw;
                }
            }
        }


        private static IEnumerable<(ItemFileModel Model, IGrouping<Discipline, ItemFileModel> Targets)>
            EnumerateTestSelections(IReadOnlyList<ItemFileModel> models)
        {
            for (int index = 0; index < models.Count - 1; index++)
            {
                // Only later rows can be on side B, so every unordered pair is visited once.
                foreach (var targets in models.Skip(index + 1).GroupBy(model => model.ProjectDiscipline).OrderBy(group => group.Key))
                {
                    yield return (models[index], targets);
                }
            }
        }


        private static bool SyncGeneratedTests(
            DocumentClashTests clashData,
            IReadOnlyList<(string Key, ClashTest Test)> plannedTests,
            int enabledModelCount,
            bool skipComplete)
        {
            Dictionary<string, Guid> existingByKey = new Dictionary<string, Guid>(StringComparer.Ordinal);
            List<Guid> obsoleteIds = new List<Guid>();

            foreach (ClashTest existing in clashData.Tests.OfType<ClashTest>())
            {
                if (existing.DisplayName == null || !existing.DisplayName.StartsWith(GeneratedTestPrefix, StringComparison.Ordinal))
                {
                    continue;
                }

                string existingKey = existing.DisplayName.Substring(GeneratedTestPrefix.Length);
                if (!existingByKey.ContainsKey(existingKey))
                {
                    existingByKey.Add(existingKey, existing.Guid);
                }
                else
                {
                    obsoleteIds.Add(existing.Guid);
                }
            }

            int addedCount = 0;
            int updatedCount = 0;
            int rerunCount = 0;
            int skippedCount = 0;
            int removedCount = 0;
            List<Guid> addedIds = new List<Guid>();

            try
            {
                foreach (var (key, plannedTest) in plannedTests)
                {
                    if (existingByKey.TryGetValue(key, out Guid existingId))
                    {
                        existingByKey.Remove(key);
                        int existingIndex = clashData.Tests.IndexOfGuid(existingId);
                        if (existingIndex >= 0 && clashData.Tests[existingIndex] is ClashTest existingTest)
                        {
                            if (!MatchesPlannedSettings(existingTest, plannedTest))
                            {
                                ClashTest updated = UpdateExistingTest(clashData, existingTest, plannedTest);
                                RunAndVerifyTest(clashData, updated);
                                updatedCount++;
                            }
                            else if (skipComplete && existingTest.Status == ClashTestStatus.Complete)
                            {
                                skippedCount++;
                            }
                            else
                            {
                                RunAndVerifyTest(clashData, existingTest);
                                rerunCount++;
                            }

                            continue;
                        }
                    }

                    int addedIndex = clashData.Tests.Count;
                    clashData.TestsAddCopy(plannedTest);

                    ClashTest addedTest = (ClashTest)clashData.Tests[addedIndex];
                    addedIds.Add(addedTest.Guid);
                    RunAndVerifyTest(clashData, addedTest);
                    addedCount++;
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

            obsoleteIds.AddRange(existingByKey.Values);
            foreach (Guid obsoleteId in obsoleteIds)
            {
                int obsoleteIndex = clashData.Tests.IndexOfGuid(obsoleteId);
                if (obsoleteIndex >= 0)
                {
                    clashData.TestsRemoveAt(obsoleteIndex);
                    removedCount++;
                }
            }

            LogManager.Info(
                nameof(ClashDetectHelpers),
                $"Synced {plannedTests.Count} clash test(s) from {enabledModelCount} enabled model(s): " +
                $"{addedCount} added, {updatedCount} updated, {rerunCount} rerun, " +
                $"{skippedCount} skipped, {removedCount} removed.");

            return addedCount == 0 && updatedCount == 0 && rerunCount == 0 && removedCount == 0 && skippedCount > 0;
        }


        private static bool MatchesPlannedSettings(ClashTest existing, ClashTest planned)
        {
            return existing.TestType == planned.TestType
                && string.Equals(existing.CustomTestName, planned.CustomTestName, StringComparison.Ordinal)
                && Math.Abs(existing.Tolerance - planned.Tolerance) <= 1e-9
                && existing.MergeComposites == planned.MergeComposites
                && existing.SimulationType == planned.SimulationType
                && Math.Abs(existing.SimulationStep - planned.SimulationStep) <= 1e-9
                && existing.Priority == planned.Priority
                && existing.IgnoreRules.ValueEquals(planned.IgnoreRules)
                && existing.SelectionA.PrimitiveTypes == planned.SelectionA.PrimitiveTypes
                && existing.SelectionA.SelfIntersect == planned.SelectionA.SelfIntersect
                && existing.SelectionB.PrimitiveTypes == planned.SelectionB.PrimitiveTypes
                && existing.SelectionB.SelfIntersect == planned.SelectionB.SelfIntersect
                && existing.SelectionA.Selection.ValueEquals(planned.SelectionA.Selection)
                && existing.SelectionB.Selection.ValueEquals(planned.SelectionB.Selection);
        }


        private static ClashTest UpdateExistingTest(DocumentClashTests clashData, ClashTest existing, ClashTest plannedTest)
        {
            Guid existingId = existing.Guid;
            plannedTest.Status = existing.Status == ClashTestStatus.New ? ClashTestStatus.New : ClashTestStatus.Old;

            // TestsEditTestFromCopy returns early after enabling MergeComposites from false -> true.
            bool needsSecondPass = !existing.MergeComposites && plannedTest.MergeComposites;
            clashData.TestsEditTestFromCopy(existing, plannedTest);
            int index = clashData.Tests.IndexOfGuid(existingId);
            if (index < 0)
            {
                throw new InvalidOperationException("Не удалось найти обновлённую проверку коллизий.");
            }

            ClashTest refreshed = (ClashTest)clashData.Tests[index];
            if (!needsSecondPass)
            {
                return refreshed;
            }

            clashData.TestsEditTestFromCopy(refreshed, plannedTest);
            index = clashData.Tests.IndexOfGuid(existingId);
            if (index < 0)
            {
                throw new InvalidOperationException("Не удалось найти обновлённую проверку коллизий.");
            }

            return (ClashTest)clashData.Tests[index];
        }


        private static void RunAndVerifyTest(DocumentClashTests clashData, ClashTest test)
        {
            Guid testId = test.Guid;
            clashData.TestsRunTest(test);

            SavedItemCollection tests = clashData.Tests;
            int index = tests.IndexOfGuid(testId);
            if (index < 0 || ((ClashTest)tests[index]).Status != ClashTestStatus.Complete)
            {
                throw new InvalidOperationException("Navisworks не завершил проверку коллизий.");
            }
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
