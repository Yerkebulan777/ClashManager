using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using NavisApplication = Autodesk.Navisworks.Api.Application;

namespace ClashManager.Helpers
{
    // The clash check of one project without the pane or interactive prompts.
    internal static class BackgroundClashRun
    {
        // Run in this order; each one replaces all tests of the document, as the pane does.
        private static readonly string[] TemplateNames = { "Высокая_критичность", "Средняя_критичность" };

        public static BackgroundResult Run(string projectPath, string[] modelNames = null)
        {
            projectPath = PathHelper.GetUNCPath(projectPath);
            if (!ProjectStructureHelper.TryGetProjectContentRoot(projectPath, out string projectRoot))
            {
                throw new InvalidOperationException(
                    $"В папке проекта нет подпапки {ProjectStructureHelper.RequiredProjectFolderName}: {projectPath}");
            }

            List<string> modelPaths = ProjectStructureHelper.GetInfoList(projectPath, "NWC", "*.nwc").Select(file => file.FullName).ToList();
            if (modelPaths.Count == 0)
            {
                throw new InvalidOperationException("В проекте не найдены модели NWC.");
            }

            HashSet<string> selectedPaths = new HashSet<string>(SelectModels(modelPaths, modelNames), StringComparer.OrdinalIgnoreCase);
            string nwfPath = ClashDetectHelpers.GetAssemblyNwfPath(projectRoot, modelPaths);
            if (!IsWritable(nwfPath))
            {
                throw new InvalidOperationException($"Файл NWF занят или доступен только для чтения: {nwfPath}");
            }

            List<string> templates = SelectTemplates(ClashTemplateImporter.GetTemplateFiles());
            LogManager.Info(nameof(BackgroundClashRun),
                $"Prepared background clash run: project='{projectPath}', nwf='{nwfPath}', models={selectedPaths.Count}/{modelPaths.Count}, templates=[{string.Join(", ", templates.Select(Path.GetFileNameWithoutExtension))}].");
            return RunTemplates(projectPath, modelPaths, selectedPaths, nwfPath, templates);
        }


        internal static List<string> SelectTemplates(IReadOnlyList<string> files)
        {
            return TemplateNames
                .Select(name => files.FirstOrDefault(file =>
                        Path.GetFileName(file).IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
                    ?? throw new FileNotFoundException($"Не найден XML-шаблон «{name}» в папке {ClashTemplateImporter.TemplatesDirectory}"))
                .ToList();
        }


        internal static IReadOnlyList<string> SelectModels(IReadOnlyList<string> modelPaths, string[] names)
        {
            if (names == null)
            {
                return modelPaths;
            }

            ILookup<string, string> pathsByName = modelPaths.ToLookup(Path.GetFileNameWithoutExtension, StringComparer.OrdinalIgnoreCase);
            List<string> missing = names.Where(name => !pathsByName.Contains(name)).ToList();
            if (names.Length == 0 || missing.Count > 0)
            {
                throw new InvalidOperationException(names.Length == 0
                    ? "Не выбрано ни одной модели."
                    : "Нет файлов NWC для выбранных моделей: " + string.Join(", ", missing));
            }

            return names.Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(name => pathsByName[name]).ToList();
        }


        private static bool IsWritable(string path)
        {
            try
            {
                // Waits a little, so a brief lock (antivirus, sync client) does not refuse the run.
                return FileWriteHelper.ProcessWithRetry(
                    new[] { path }, item => !FileWriteHelper.IsLocked(item), _ => true, TimeSpan.FromSeconds(1)).Count == 0;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }


        // Kept apart so that the checks above need no Navisworks.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static BackgroundResult RunTemplates(
            string projectPath, List<string> modelPaths, HashSet<string> selectedPaths, string nwfPath, List<string> templates)
        {
            LogManager.Info(nameof(BackgroundClashRun),
                $"Starting template execution: hasGui={NavisApplication.Gui != null}, nwfExists={File.Exists(nwfPath)}.");

            // Native HTML reports render images and crash in Navisworks started with -NoGui.
            if (NavisApplication.Gui == null)
            {
                throw new InvalidOperationException("Для выгрузки HTML запустите Navisworks без параметра -NoGui.");
            }

            // Navisworks does not lock an open NWF, so a colleague's save shows only in the file time.
            DateTime knownWriteTime = File.GetLastWriteTimeUtc(nwfPath);
            Document document = NavisApplication.ActiveDocument;
            // The old NWF is not opened: a new one is built from the NWC files and takes its place.
            ClashDetectHelpers.GetNavisModels(document, projectPath, out _, out List<string> failedNames, selectedPaths);
            if (failedNames.Count > 0 || document.Models.Count == 0)
            {
                // Navisworks stops at the first file it cannot read, so the names after it are not to blame.
                throw new InvalidOperationException("Не удалось загрузить модель NWC: " + (failedNames.FirstOrDefault() ?? "файлы не найдены"));
            }

            List<string> outdatedNames = ClashDetectHelpers.GetOutdatedModelNames(document);
            LogManager.Info(nameof(BackgroundClashRun),
                $"Models ready: loaded={document.Models.Count}/{modelPaths.Count}, outdated={outdatedNames.Count}.");

            List<ItemFileModel> models = ClashDetectHelpers.GetModelItemCollection(document);
            DocumentClashTests clashData = document.GetClash().TestsData;
            List<string> excelReports = new List<string>();
            List<string> summary = new List<string> { $"Моделей: {document.Models.Count} из {modelPaths.Count}" };
            List<string> warnings = new List<string>();
            List<string> savedFiles = new List<string>();
            List<string> exportErrors = new List<string>();
            if (outdatedNames.Count > 0)
            {
                warnings.Add("NWC старше исходного файла: " + string.Join(", ", outdatedNames));
            }

            int templateIndex = 0;
            foreach (string template in templates)
            {
                templateIndex++;
                string name = Path.GetFileNameWithoutExtension(template);
                LogManager.Info(nameof(BackgroundClashRun), $"Template [{templateIndex}/{templates.Count}] '{name}': running clash checks.");
                ClashRebuildResult run = ClashTemplateImporter.ImportAndRun(document, clashData, template, models, groupResults: true);
                if (!run.CanExport(clashData.RootTests().Count) || run.WasProcessingCanceled)
                {
                    throw new InvalidOperationException($"Выполнены не все проверки шаблона «{name}».");
                }

                if (File.GetLastWriteTimeUtc(nwfPath) != knownWriteTime)
                {
                    throw new InvalidOperationException("Файл NWF изменён другим пользователем во время проверки.");
                }

                ClashDetectHelpers.SaveAssemblyAsNwf(projectPath, modelPaths, path => true);
                knownWriteTime = File.GetLastWriteTimeUtc(nwfPath);

                LogManager.Info(nameof(BackgroundClashRun),
                    $"Template [{templateIndex}/{templates.Count}] '{name}': starting report export (docPath='{ExportHelpers.GetDocumentFilePath(document)}', tests={clashData.RootTests().Count}, removedDuplicates={run.RemovedDuplicateCount}).");
                ClashReportBatchExportResult export = ExportHelpers.ExportNextToDocument(
                    document, ClashExportFormat.Html, name, run.RemovedDuplicateCount, Array.Empty<string>());
                if (!export.IsSuccess)
                {
                    LogManager.Warn(nameof(BackgroundClashRun),
                        $"Template [{templateIndex}/{templates.Count}] '{name}': report export failed (saved={export.SavedFiles.Count}, errors={export.Errors.Count}, canceled={export.CancelNotice != null}): {string.Join(" | ", export.Errors)}");
                    if (export.CancelNotice != null)
                    {
                        throw new InvalidOperationException("NWF сохранён. " + ClashStatusFormatter.ExportCanceledMessage(export));
                    }

                    // Templates are picked in TemplateNames order; the short name keeps the reason readable in the bot.
                    exportErrors.Add($"{TemplateNames[templateIndex - 1]}: {ClashStatusFormatter.ExportFailureMessage(export)}");
                }

                savedFiles.AddRange(export.SavedFiles);

                // The bot sends Excel attachments; HTML reports and their images are available in the project folder.
                List<string> templateExcelReports = export.SavedFiles.Where(path =>
                    string.Equals(Path.GetExtension(path), ExcelClashReportExporter.DefaultExtension, StringComparison.OrdinalIgnoreCase)).ToList();
                excelReports.AddRange(templateExcelReports);
                LogManager.Info(nameof(BackgroundClashRun),
                    $"Template [{templateIndex}/{templates.Count}] '{name}': report export completed (saved={export.SavedFiles.Count}, excel={templateExcelReports.Count}, dir='{export.TargetDirectory}').");
                summary.Add($"{name}: проверок {run.ExecutedCount}, коллизий {clashData.RootTests().OfType<ClashTest>().Sum(ClashDetectHelpers.CountClashResults)}");
                string emptyWarning = ClashStatusFormatter.EmptySelectionWarning(export.EmptyTestNames);
                if (emptyWarning != null)
                {
                    warnings.Add($"{name}. {emptyWarning}");
                }
            }

            BackgroundResult done = new BackgroundResult
            {
                Status = BackgroundResult.DoneStatus,
                WarningMessage = warnings.Count > 0 ? string.Join("\n", warnings) : null,
                OutputFiles = string.Join("\n", excelReports),
                SummaryMessage = string.Join("\n", summary)
            };
            return Finish(done, savedFiles, exportErrors);
        }


        // Runs after all templates, so one busy report does not leave the others unchecked.
        internal static BackgroundResult Finish(BackgroundResult done, List<string> savedFiles, List<string> errors)
        {
            if (errors.Count == 0)
            {
                return done;
            }

            ClashReportBatchExportResult export = new ClashReportBatchExportResult(string.Empty, savedFiles, errors);
            if (savedFiles.Count == 0)
            {
                throw new InvalidOperationException("NWF сохранён. " + ClashStatusFormatter.ExportFailureMessage(export));
            }

            // Done, so the bot still sends the reports that were saved. The errors go first: the bot shows the start.
            done.WarningMessage = string.Join("\n", new[] { ClashStatusFormatter.ExportPartialMessage(export), done.WarningMessage }
                .Where(text => text != null));
            return done;
        }
    }
}
