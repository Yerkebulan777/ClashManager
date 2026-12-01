using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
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
        private const string GeneratedFolderName = "[ClashManager] Автоматические проверки";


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
                : EnumerateTests(clashData.Value.TestsRoot.Children)
                    .Select(test => new ClashTestModel(test, document.Units)).ToList();
        }


        private static IEnumerable<ClashTest> EnumerateTests(IEnumerable<SavedItem> items)
        {
            foreach (SavedItem item in items)
            {
                if (item is ClashTest test)
                {
                    yield return test;
                }
                else if (item is FolderItem folder)
                {
                    foreach (ClashTest child in EnumerateTests(folder.Children))
                    {
                        yield return child;
                    }
                }
            }
        }


        public static bool RebuildClashTests(Document document, DocumentClashTests clashData, List<ItemFileModel> models)
        {
            List<ItemFileModel> enabledModels = models
                .Where(model => model.IsEnabled && model.ProjectDiscipline != Discipline.Undefined
                    && model.GetModelItem() != null && !model.GetModelItem().IsDisposed)
                .ToList();

            if (enabledModels.Count < 2)
            {
                return false;
            }

            double millimetersToDocument = UnitConversion.ScaleFactor(Units.Millimeters, document.Units);
            using (ClashTestFolder plannedTests = new ClashTestFolder { DisplayName = GeneratedFolderName })
            {
                foreach (var (model, targets) in EnumerateTestSelections(enabledModels))
                {
                    using (ModelItemCollection selectA = new ModelItemCollection())
                    using (ModelItemCollection selectB = new ModelItemCollection())
                    using (ClashTest test = new ClashTest())
                    {
                        selectA.Add(model.GetModelItem());
                        selectB.AddRange(targets.Select(target => target.GetModelItem()));
                        test.DisplayName = $"{model.DisplayName} vs {targets.Key}";
                        test.TestType = ClashTestType.Hard;
                        test.SimulationType = SimulationType.None;
                        test.SimulationStep = 0;
                        test.MergeComposites = true;
                        test.SelectionA.Selection.CopyFrom(selectA);
                        test.SelectionB.Selection.CopyFrom(selectB);
                        double toleranceMm = model.ProjectDiscipline == Discipline.Architecture
                            && targets.Key == Discipline.Architecture ? StandardToleranceMm : CriticalToleranceMm;
                        test.Tolerance = toleranceMm * millimetersToDocument;
                        plannedTests.Children.Add(test.CreateCopy());
                    }
                }

                ReplaceGeneratedTests(clashData, plannedTests);
                LogManager.Info(nameof(ClashDetectHelpers), $"Rebuilt {plannedTests.Children.Count} clash test(s) from {enabledModels.Count} enabled model(s).");
            }

            return true;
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


        private static void ReplaceGeneratedTests(DocumentClashTests clashData, ClashTestFolder plannedTests)
        {
            SavedItemCollection tests = clashData.Value.TestsRoot.Children;
            ClashTestFolder previous = tests.OfType<ClashTestFolder>()
                .SingleOrDefault(folder => folder.DisplayName == GeneratedFolderName);
            Guid? previousId = previous?.Guid;

            int stagedIndex = tests.Count;
            clashData.TestsAddCopy(clashData.Value.TestsRoot, plannedTests);
            Guid stagedId = clashData.Value.TestsRoot.Children[stagedIndex].Guid;

            try
            {
                for (int i = 0; i < plannedTests.Children.Count; i++)
                {
                    tests = clashData.Value.TestsRoot.Children;
                    ClashTestFolder staged = (ClashTestFolder)tests[tests.IndexOfGuid(stagedId)];
                    clashData.TestsRunTest((ClashTest)staged.Children[i]);

                    tests = clashData.Value.TestsRoot.Children;
                    staged = (ClashTestFolder)tests[tests.IndexOfGuid(stagedId)];
                    if (((ClashTest)staged.Children[i]).Status != ClashTestStatus.Complete)
                    {
                        throw new InvalidOperationException("Navisworks не завершил проверку коллизий.");
                    }
                }

                if (previousId.HasValue)
                {
                    int previousIndex = clashData.Value.TestsRoot.Children.IndexOfGuid(previousId.Value);
                    if (previousIndex >= 0)
                    {
                        clashData.TestsRemoveAt(clashData.Value.TestsRoot, previousIndex);
                    }
                }
            }
            catch
            {
                int rollbackIndex = clashData.Value.TestsRoot.Children.IndexOfGuid(stagedId);
                if (rollbackIndex >= 0)
                {
                    clashData.TestsRemoveAt(clashData.Value.TestsRoot, rollbackIndex);
                }

                throw;
            }
        }

        public static List<ClashResultModel> GetClashResults(Document doc, string caption = "Information")
        {
            DocumentClash documentClash = doc.GetClash();

            List<ClashResultModel> output = new List<ClashResultModel>();

            DocumentClashTests clashTestData = documentClash.TestsData;

            IWin32Window owner = NavisApplication.Gui.MainWindow;

            foreach (ClashTest test in EnumerateTests(clashTestData.Value.TestsRoot.Children))
            {
                string message = $"Add ( {test.DisplayName} ) firstDescendant to collection";

                DialogResult res = MessageBox.Show(owner, message, caption, MessageBoxButtons.OKCancel, MessageBoxIcon.Information);

                if (res.Equals(DialogResult.OK))
                {
                    output.AddRange(EnumerateClashResults(test).Select(result => new ClashResultModel(result)));
                }
                else
                {
                    break;
                }
            }

            return output;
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


        public static void PrintProperties(object obj)
        {
            Type objType = obj.GetType();

            StringBuilder builder = new StringBuilder();

            _ = builder.AppendLine($"Свойства объекта: {objType.Name}");

            foreach (PropertyInfo prop in objType.GetProperties())
            {
                _ = builder.AppendLine($"{prop.Name} => {prop.GetValue(obj)}");
            }
        }


    }
}
