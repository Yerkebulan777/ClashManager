using Autodesk.Navisworks.Api;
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
        // Run high priority checks before medium priority checks.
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

            List<string> selectedModelPaths = SelectModels(modelPaths, modelNames).ToList();
            HashSet<string> selectedPaths = new HashSet<string>(selectedModelPaths, StringComparer.OrdinalIgnoreCase);
            string nwfPath = ClashDetectHelpers.GetAssemblyNwfPath(projectRoot, selectedModelPaths);
            if (!IsWritable(nwfPath))
            {
                throw new InvalidOperationException($"Файл NWF занят или доступен только для чтения: {nwfPath}");
            }

            List<string> templates = SelectTemplates(ClashTemplateStore.GetTemplateFiles());
            LogManager.Info(nameof(BackgroundClashRun),
                $"Prepared background clash run: project='{projectPath}', nwf='{nwfPath}', models={selectedPaths.Count}/{modelPaths.Count}, templates=[{string.Join(", ", templates.Select(Path.GetFileNameWithoutExtension))}].");
            var warnings = new List<string>();
            var selections = ReadSelections(templates, warnings);
            return RunTemplates(projectPath, selectedPaths, nwfPath, selections, warnings);
        }


        // Resolve every selection before creating the NWF and keep the same names through export.
        internal static List<ClashRunSelection> ReadSelections(
            IEnumerable<string> templates, List<string> warnings)
        {
            var selections = new List<ClashRunSelection>();
            foreach (string path in templates)
            {
                var selection = ClashRunSelection.LoadTemplate(path);
                if (selection.Included.Count == 0)
                {
                    LogManager.Warn(nameof(BackgroundClashRun), $"Skipping template without selected tests: path='{path}'.");
                    warnings.Add($"Пропущен шаблон «{Path.GetFileNameWithoutExtension(path)}»: нет выбранных проверок.");
                    continue;
                }

                selections.Add(selection);
            }

            if (selections.Count == 0)
            {
                throw new InvalidOperationException("Отметьте и сохраните проверки хотя бы в одном шаблоне для фонового запуска.");
            }

            return selections;
        }


        internal static List<string> SelectTemplates(IReadOnlyList<string> files)
        {
            return TemplateNames
                .Select(name => files.FirstOrDefault(file =>
                        Path.GetFileName(file).IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
                    ?? throw new FileNotFoundException($"Не найден XML-шаблон «{name}» в папке {ClashTemplateStore.TemplatesDirectory}"))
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

            HashSet<string> selectedNames = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
            return modelPaths.Where(path => selectedNames.Contains(Path.GetFileNameWithoutExtension(path))).ToList();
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
            string projectPath, HashSet<string> selectedPaths, string nwfPath,
            List<ClashRunSelection> templates, List<string> warnings)
        {
            LogManager.Info(nameof(BackgroundClashRun),
                $"Starting template execution: hasGui={NavisApplication.Gui != null}, nwfExists={File.Exists(nwfPath)}.");

            var options = ClashRunOptions.Read();
            // Native reports render images and require the Navisworks GUI.
            if (options.Format != ClashExportFormat.ExcelOnly && NavisApplication.Gui == null)
            {
                throw new InvalidOperationException("Для выгрузки HTML или XML запустите Navisworks без параметра -NoGui.");
            }

            // Navisworks does not lock an open NWF, so a colleague's save shows only in the file time.
            DateTime knownWriteTime = File.GetLastWriteTimeUtc(nwfPath);
            Document document = NavisApplication.ActiveDocument;
            // Retain existing checks and visibility, but never run against models outside the task.
            if (File.Exists(nwfPath))
            {
                if (!document.TryOpenFile(nwfPath))
                {
                    throw new InvalidOperationException($"Не удалось открыть сборку: {nwfPath}");
                }

                var requested = new HashSet<string>(selectedPaths.Select(PathHelper.GetUNCPath), StringComparer.OrdinalIgnoreCase);
                if (document.Models.Any(model => !requested.Contains(PathHelper.GetUNCPath(model.FileName))))
                {
                    throw new InvalidOperationException("В существующей сборке есть модели вне выбранного состава. Проверьте список моделей.");
                }
            }

            ClashDetectHelpers.GetNavisModels(document, projectPath, out List<string> failedNames, selectedPaths);
            if (failedNames.Count > 0 || document.Models.Count == 0)
            {
                // Navisworks stops at the first file it cannot read, so the names after it are not to blame.
                throw new InvalidOperationException("Не удалось загрузить модель NWC: " + (failedNames.FirstOrDefault() ?? "файлы не найдены"));
            }

            // The same as after loading models in the pane, so the saved NWF has the search sets and hidden elements.
            NavisSearchHelper.ApplyPresets(document);

            List<string> outdatedNames = ClashDetectHelpers.GetOutdatedModelNames(document);
            LogManager.Info(nameof(BackgroundClashRun),
                $"Models ready: loaded={document.Models.Count}/{selectedPaths.Count}, outdated={outdatedNames.Count}.");

            List<ItemFileModel> models = ClashDetectHelpers.GetModelItemCollection(document);
            var run = new ClashRun(document, models, nwfPath, options, knownWriteTime);
            List<string> excelReports = new List<string>();
            List<string> summary = new List<string>();
            List<string> savedFiles = new List<string>();
            List<string> exportErrors = new List<string>();
            if (outdatedNames.Count > 0)
            {
                // The bot gets counts only; the names stay in the log.
                LogManager.Warn(nameof(BackgroundClashRun), $"Outdated NWC: {string.Join(", ", outdatedNames)}");
                warnings.Add($"NWC старше исходного файла: {outdatedNames.Count}");
            }

            int templateIndex = 0;
            foreach (var selection in templates)
            {
                string template = selection.Path;
                templateIndex++;
                string name = Path.GetFileNameWithoutExtension(template);
                // The short folder name keeps the bot messages readable.
                string title = ExportHelpers.GetTemplateFolderName(name);
                LogManager.Info(nameof(BackgroundClashRun), $"Template [{templateIndex}/{templates.Count}] '{name}': running clash checks.");
                var (update, export) = run.Execute(selection);
                if (export == null)
                {
                    throw new InvalidOperationException($"Выполнены не все проверки шаблона «{title}».");
                }

                if (!export.IsSuccess)
                {
                    LogManager.Warn(nameof(BackgroundClashRun),
                        $"Template [{templateIndex}/{templates.Count}] '{name}': report export failed (saved={export.SavedFiles.Count}, errors={export.Errors.Count}, canceled={export.CancelNotice != null}): {string.Join(" | ", export.Errors)}");
                    if (export.CancelNotice != null)
                    {
                        throw new InvalidOperationException("NWF сохранён. " + ClashStatusFormatter.ExportCanceledMessage(export));
                    }

                    exportErrors.Add($"{title}: {ClashStatusFormatter.ExportFailureMessage(export)}");
                }

                savedFiles.AddRange(export.SavedFiles);

                // The bot sends only Excel attachments.
                List<string> templateExcelReports = export.SavedFiles.Where(path =>
                    string.Equals(Path.GetExtension(path), ExcelClashReportExporter.DefaultExtension, StringComparison.OrdinalIgnoreCase)).ToList();
                excelReports.AddRange(templateExcelReports);
                LogManager.Info(nameof(BackgroundClashRun),
                    $"Template [{templateIndex}/{templates.Count}] '{name}': report export completed (saved={export.SavedFiles.Count}, excel={templateExcelReports.Count}, dir='{export.TargetDirectory}').");
                summary.Add($"{title}: проверок {update.ExecutedCount}, коллизий {export.TotalClashes}");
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

            if (savedFiles.Count == 0)
            {
                throw new InvalidOperationException("NWF сохранён. " + string.Join(Environment.NewLine, errors));
            }

            // Done, so the bot still sends the reports that were saved. The errors go first: the bot shows the start.
            string partial = ClashStatusFormatter.BackgroundPartialMessage(errors);
            done.WarningMessage = string.Join("\n", new[] { partial, done.WarningMessage }.Where(text => text != null));
            return done;
        }
    }
}
