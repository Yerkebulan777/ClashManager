using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using NavisApplication = Autodesk.Navisworks.Api.Application;

namespace ClashManager.Helpers
{
    // The clash check of one project without the pane: no windows, a failure is an exception with a text for the user.
    internal static class BackgroundClashRun
    {
        // Run in this order; each one replaces all tests of the document, as the pane does.
        private static readonly string[] TemplateNames = { "Высокая_критичность", "Средняя_критичность" };

        public static BackgroundResult Run(string projectPath)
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

            string nwfPath = ClashDetectHelpers.GetAssemblyNwfPath(projectRoot, modelPaths);
            if (!IsWritable(nwfPath))
            {
                throw new InvalidOperationException($"Файл NWF занят или доступен только для чтения: {nwfPath}");
            }

            return RunTemplates(projectPath, modelPaths, nwfPath, SelectTemplates(ClashTemplateImporter.GetTemplateFiles()));
        }


        internal static List<string> SelectTemplates(IReadOnlyList<string> files)
        {
            return TemplateNames
                .Select(name => files.FirstOrDefault(file =>
                        Path.GetFileName(file).IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
                    ?? throw new FileNotFoundException($"Не найден XML-шаблон «{name}» в папке {ClashTemplateImporter.TemplatesDirectory}"))
                .ToList();
        }


        private static bool IsWritable(string path)
        {
            try
            {
                return !FileWriteHelper.StaysLocked(path);
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }


        // The same file under two server names (host name and IP) counts as two models for Navisworks.
        internal static string FindModelLoadedTwice(IEnumerable<string> modelPaths)
        {
            const string projectFolder = @"\" + ProjectStructureHelper.RequiredProjectFolderName + @"\";
            string repeated = modelPaths
                .Select(path => (Path: path, Start: path.LastIndexOf(projectFolder, StringComparison.OrdinalIgnoreCase)))
                .Where(model => model.Start >= 0)
                .GroupBy(model => model.Path.Substring(model.Start), StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(group => group.Count() > 1)?.Key;
            return Path.GetFileName(repeated);
        }


        // Navisworks opens an NWF without the models it cannot find and says so only through this event.
        private static bool TryOpen(Document document, string path, List<string> missingNames)
        {
            EventHandler<FileResolvedEventArgs> onResolved = (sender, args) =>
            {
                if (args.ResolvedFileReference == null && !string.IsNullOrEmpty(args.FileReference))
                {
                    missingNames.Add(Path.GetFileName(args.FileReference));
                }
            };
            NavisApplication.FileResolved += onResolved;
            try
            {
                return document.TryOpenFile(path);
            }
            finally
            {
                NavisApplication.FileResolved -= onResolved;
            }
        }


        // Kept apart so that the checks above need no Navisworks.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static BackgroundResult RunTemplates(string projectPath, List<string> modelPaths, string nwfPath, List<string> templates)
        {
            // Navisworks does not lock an open NWF, so a colleague's save shows only in the file time.
            DateTime knownWriteTime = File.GetLastWriteTimeUtc(nwfPath);
            Document document = NavisApplication.ActiveDocument;
            List<string> missingNames = new List<string>();
            if (File.Exists(nwfPath) && !TryOpen(document, nwfPath, missingNames))
            {
                throw new InvalidOperationException($"Не удалось открыть файл NWF: {nwfPath}");
            }

            ClashDetectHelpers.GetNavisModels(document, projectPath, out _, out List<string> failedNames);
            missingNames.AddRange(failedNames);
            if (document.Models.Count == 0)
            {
                throw new InvalidOperationException("Не удалось загрузить ни одной модели NWC.");
            }

            string duplicate = FindModelLoadedTwice(document.Models.Select(model => model.FileName));
            if (duplicate != null)
            {
                throw new InvalidOperationException($"Модель «{duplicate}» загружена дважды: в NWF у неё другой сетевой путь. Пересохраните NWF с путём этого проекта.");
            }

            List<ItemFileModel> models = ClashDetectHelpers.GetModelItemCollection(document);
            DocumentClashTests clashData = document.GetClash().TestsData;
            List<string> reports = new List<string>();
            List<string> summary = new List<string>();
            foreach (string template in templates)
            {
                string name = Path.GetFileNameWithoutExtension(template);
                ClashRebuildResult run = ClashTemplateImporter.ImportAndRun(document, clashData, template, models, groupResults: true);
                if (!run.CanExport(clashData.Tests.Count) || run.WasProcessingCanceled)
                {
                    throw new InvalidOperationException($"Выполнены не все проверки шаблона «{name}».");
                }

                if (File.GetLastWriteTimeUtc(nwfPath) != knownWriteTime)
                {
                    throw new InvalidOperationException("Файл NWF изменён другим пользователем во время проверки.");
                }

                ClashDetectHelpers.SaveAssemblyAsNwf(projectPath, modelPaths, path => true);
                knownWriteTime = File.GetLastWriteTimeUtc(nwfPath);

                ClashReportBatchExportResult export = ExportHelpers.ExportNextToDocument(
                    document, ClashExportFormat.ExcelOnly, name, run.RemovedDuplicateCount, Array.Empty<string>());
                if (!export.IsSuccess)
                {
                    throw new InvalidOperationException("NWF сохранён, но отчёт не создан. " + ClashStatusFormatter.ExportFailureMessage(export));
                }

                reports.AddRange(export.SavedFiles);
                summary.Add($"{name}: проверок {run.ExecutedCount}, коллизий {clashData.Tests.OfType<ClashTest>().Sum(ClashDetectHelpers.CountClashResults)}");
            }

            return new BackgroundResult
            {
                Status = BackgroundResult.DoneStatus,
                WarningMessage = missingNames.Count > 0 ? "Не удалось загрузить: " + string.Join(", ", missingNames.Distinct()) : null,
                OutputFiles = string.Join("\n", reports),
                SummaryMessage = string.Join("\n", summary)
            };
        }
    }
}
