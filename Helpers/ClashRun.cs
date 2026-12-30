using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace ClashManager.Helpers
{
    // A run keeps one copy of the template and the saved selection through export.
    internal sealed class ClashRunSelection
    {
        public string Path { get; }
        public XElement Root { get; }
        public List<string> Names { get; }
        public HashSet<string> Included { get; }


        // Without an XML template the run plans its tests from the model disciplines.
        public bool IsDisciplinePlan => Root == null;


        // saved: the marks just written, so they are not read back from disk.
        public ClashRunSelection(string path, XElement root, List<string> names, HashSet<string> saved = null)
        {
            Path = path;
            Root = root;
            Names = names;
            Included = saved ?? ClashTestSelection.Read(path);
            Included.IntersectWith(names);
        }


        public static ClashRunSelection LoadTemplate(string path)
        {
            XElement root = XElement.Load(path);
            var names = ClashExchangeXml.ReadTemplateTests(root)
                .Select(test => (string)test.Attribute("name")).ToList();
            return new ClashRunSelection(path, root, names);
        }
    }


    // Both entry points supply a document and the same saved report options.
    internal sealed class ClashRun
    {
        private readonly Document document;
        private readonly List<ItemFileModel> models;
        private readonly string documentPath;
        private readonly ClashRunOptions options;
        private DateTime? expectedWriteTime;


        public ClashRun(Document document, List<ItemFileModel> models, string documentPath,
            ClashRunOptions options, DateTime? expectedWriteTime = null)
        {
            this.document = document;
            this.models = models;
            this.documentPath = documentPath;
            this.options = options;
            this.expectedWriteTime = expectedWriteTime;
        }


        // Save only completed checks. A user may explicitly accept interrupted result processing.
        // With onSaveError a failed NWF save is reported and the report is still written; without it the run stops.
        // onChecksDone runs before the report is written, so the caller can already show the counts.
        public (ClashRebuildResult Update, ClashReportBatchExportResult Report) Execute(
            ClashRunSelection selection, Func<bool> confirmPartial = null, Action<Exception> onSaveError = null,
            Action<ClashRebuildResult> onChecksDone = null)
        {
            string name = Path.GetFileNameWithoutExtension(selection.Path);
            if (selection.Included.Count == 0)
            {
                throw new InvalidOperationException(ClashExchangeXml.NothingSelectedMessage);
            }

            if (!ExportHelpers.TryResolveDocumentReportTarget(documentPath, name, out DocumentReportTarget target, out string error))
            {
                throw new InvalidOperationException(error);
            }

            var timer = Stopwatch.StartNew();
            LogManager.Info(nameof(ClashRun), $"Starting checks: template='{name}', selected={selection.Included.Count}/{selection.Names.Count}, "
                + $"format={options.Format}, groupResults={options.GroupResults}.");
            DocumentClashTests data = document.GetClash()?.TestsData
                ?? throw new InvalidOperationException("Проверки коллизий недоступны.");
            ClashRebuildResult update = selection.IsDisciplinePlan
                ? ClashDetectHelpers.RebuildClashTests(document, data, models, options.GroupResults, selection.Included)
                : ClashTemplateImporter.ImportAndRun(document, data, selection.Path, selection.Root, models,
                    options.GroupResults, selection.Included);

            if (update.WasCanceled || (update.WasProcessingCanceled && confirmPartial?.Invoke() != true))
            {
                LogManager.Warn(nameof(ClashRun), $"Run stopped: template='{name}', executed={update.ExecutedCount}, elapsedMs={timer.ElapsedMilliseconds}.");
                return (update, null);
            }

            if (!update.HasEnoughModels)
            {
                throw new InvalidOperationException("Включите хотя бы две модели и назначьте им дисциплины.");
            }

            int? expectedCount = selection.IsDisciplinePlan ? data.RootTests().Count : (int?)null;
            if (!update.CanExport(expectedCount) || update.ExecutedCount != selection.Included.Count)
            {
                throw new InvalidOperationException("Выполнены не все запланированные проверки. Отчёт не создан.");
            }

            if (document.IsDisposed || document.IsClear || !ReferenceEquals(document, Application.ActiveDocument))
            {
                throw new InvalidOperationException("Активный документ изменился во время проверки.");
            }

            if (expectedWriteTime.HasValue && File.GetLastWriteTimeUtc(documentPath) != expectedWriteTime.Value)
            {
                throw new InvalidOperationException("Файл NWF изменён другим пользователем во время проверки.");
            }

            string extension = Path.GetExtension(documentPath);
            if (string.Equals(extension, ".nwf", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".nwd", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(documentPath));
                    document.SaveFile(documentPath);
                    expectedWriteTime = File.GetLastWriteTimeUtc(documentPath);
                    LogManager.Info(nameof(ClashRun), $"Saved document: path='{documentPath}', elapsedMs={timer.ElapsedMilliseconds}.");
                }
                catch (Exception ex) when (onSaveError != null)
                {
                    onSaveError(ex);
                }
            }

            onChecksDone?.Invoke(update);
            var report = ExportHelpers.ExportNextToDocument(document, target, options.Format,
                update.RemovedDuplicateCount, update.ExecutedTestIds);
            return (update, report);
        }
    }
}
