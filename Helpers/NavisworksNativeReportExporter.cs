using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using Autodesk.Navisworks.Api.Interop;
using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NavisApplication = Autodesk.Navisworks.Api.Application;

namespace ClashManager.Helpers
{
    /// <summary>
    /// Isolates Navisworks Clash interop report calls so offline unit tests never trigger JIT loading of Autodesk.Navisworks.Clash.dll.
    /// </summary>
    internal static class NavisworksNativeReportExporter
    {
        private delegate void NameGetter(int index, out string name);

        private static readonly string[] CurrentTestDriverInternalNames = { "Clash_ReportDriver_CurrentTest" };
        private static readonly string[] TabularHtmlFormatterInternalNames =
        {
            "Clash_ReportFormat_HTMLTabular",
            "lcodpclash_report_html_tabular",
            "lcclash_report_html_tabular"
        };
        private static readonly string[] XmlFormatterInternalNames =
        {
            "Clash_ReportFormat_XML",
            "lcclash_report_xml",
            "lcodpclash_report_xml",
            "xml"
        };

        private sealed class HeadlessClashGuiProxy : LcClClashGUIProxy
        {
            private readonly string _workDirectory;
            private readonly string _extension;
            private readonly List<string> _errors = new List<string>();

            public HeadlessClashGuiProxy(string workDirectory, string extension)
            {
                _workDirectory = workDirectory;
                _extension = extension;
            }

            public IReadOnlyList<string> Errors => _errors;

            public override bool PromptForFolder(string title, string startFolder, out string out_folder)
            {
                out_folder = _workDirectory;
                return true;
            }

            public override bool PromptForFilename(string extension, string suggestedName, string filter, out string out_filename)
            {
                // Short ASCII name in %TEMP%: the native writer never sees long, network or non-ASCII target paths.
                out_filename = Path.Combine(_workDirectory, "report" + _extension);
                return true;
            }

            public override void ReportError(string error)
            {
                if (!string.IsNullOrWhiteSpace(error))
                {
                    _errors.Add(error);
                }
            }
        }

        /// <summary>
        /// Writes one report in the selected format per test via the "Current test" driver.
        /// Each report is rendered into its own %TEMP% folder and then moved to the target; each test's assets
        /// go to a sibling &lt;test&gt;_files folder next to its report file (as in standard Navisworks export).
        /// A failing test never stops the others: its error is added to <paramref name="errors"/>.
        /// Returns the cancel notice when the user cancelled, otherwise null.
        /// </summary>
        internal static string ExportReports(
            Document doc,
            ClashExportFormat format,
            DocumentReportTarget target,
            IReadOnlyList<ClashReportTest> tests,
            IReadOnlyDictionary<ClashReportTest, string> fileStems,
            List<string> savedFiles,
            List<string> errors)
        {
            if (doc == null || doc.IsDisposed)
            {
                throw new ArgumentException("Нет активного документа Navisworks.", nameof(doc));
            }

            DocumentClashTests clashData = doc.GetClash()?.TestsData;
            if (clashData == null)
            {
                LogManager.Warn(nameof(NavisworksNativeReportExporter), $"Skipping {format} export: document clash TestsData is null.");
                return null;
            }

            bool isHtml = format == ClashExportFormat.Html;
            string targetReportDir = isHtml ? target.HtmlDirectoryPath : target.XmlDirectoryPath;
            LogManager.Info(nameof(NavisworksNativeReportExporter),
                $"Initializing native {format} exporter for {tests.Count} test(s) (hasGui={NavisApplication.Gui != null}, targetDir='{targetReportDir}').");

            if (!LcClClashReport.IsInitialised())
            {
                LcClClashReport.Initialise();
            }

            if (!ClashCurrentIssue.IsInitialised())
            {
                ClashCurrentIssue.Initialise();
            }

            if (!LcClClashResultHighlighter.IsInitialised())
            {
                LcClClashResultHighlighter.Initialise();
            }

            Dictionary<Guid, ClashTest> clashTestsById = clashData.RootTests().OfType<ClashTest>()
                .Where(test => !test.IsDisposed)
                .ToDictionary(test => test.Guid);

            int driverIndex = FindNamedIndex(
                LcClClashReport.NumReportDrivers(),
                LcClClashReport.GetReportDriverInternalName,
                LcClClashReport.GetReportDriverName,
                CurrentTestDriverInternalNames,
                name => name.IndexOf("current", StringComparison.OrdinalIgnoreCase) >= 0
                    || name.IndexOf("текущ", StringComparison.OrdinalIgnoreCase) >= 0,
                "В Navisworks не найден режим отчёта «Текущий тест».",
                out string driverDescription);
            string formatterDescription;
            int formatterIndex = isHtml
                ? FindFormatter(
                    TabularHtmlFormatterInternalNames,
                    name => name.IndexOf("html", StringComparison.OrdinalIgnoreCase) >= 0
                        && (name.IndexOf("tabular", StringComparison.OrdinalIgnoreCase) >= 0
                            || name.IndexOf("таблич", StringComparison.OrdinalIgnoreCase) >= 0),
                    "В Navisworks не найден форматтер «HTML (Табличное представление)».",
                    out formatterDescription)
                : FindFormatter(
                    XmlFormatterInternalNames,
                    name => string.Equals(name.Trim(), "XML", StringComparison.OrdinalIgnoreCase),
                    "В Navisworks не найден форматтер «XML».",
                    out formatterDescription);

            int originalDriver = LcClClashReport.GetCurrentReportDriver();
            int originalFormatter = LcClClashReport.GetCurrentReportFormatter();
            bool originalFilterMode = LcClClashReport.GetCurrentFilterMode();
            int originalGroupMode = LcClClashReport.GetCurrentGroupMode();
            ClashTest originalCurrentTest = ClashCurrentIssue.CurrentTest;
            List<bool> originalStatusFlags = null;
            List<bool> originalReportFields = null;
            LcClClashDisplaySettings displaySettings = LcClClashResultHighlighter.GetInstance(doc.State).DisplaySettings;
            bool originalHideOther = displaySettings.HideOther;

            try
            {
                // Each image otherwise draws the whole model see-through, which takes minutes per image on models with rebar.
                displaySettings.HideOther = true;
                LcClClashReport.SetCurrentReportDriver(driverIndex);
                LcClClashReport.SetCurrentFilterMode(false);
                int? everythingGroupModeIndex = FindEverythingGroupModeIndex();
                if (everythingGroupModeIndex.HasValue)
                {
                    LcClClashReport.SetCurrentGroupMode(everythingGroupModeIndex.Value);
                }

                originalStatusFlags = CaptureAndEnableAll(
                    LcClClashReport.NumStatusFlags(),
                    LcClClashReport.GetStatusFlag,
                    flag => flag.GetEnabled(),
                    (flag, enabled) => flag.SetEnabled(enabled));

                // Resolved clashes are history: Excel and the counts skip them too (ClashDetectHelpers.IsOpen).
                // The flags come in the order of ClashResultStatus.
                using (var resolved = LcClClashReport.GetStatusFlag((int)ClashResultStatus.Resolved))
                {
                    resolved.SetEnabled(false);
                }

                if (format == ClashExportFormat.Xml)
                {
                    originalReportFields = CaptureAndEnableAll(
                        LcClClashReport.NumReportFields(),
                        LcClClashReport.GetReportField,
                        field => field.GetEnabled(),
                        (field, enabled) => field.SetEnabled(enabled));
                }

                LogManager.Info(
                    nameof(NavisworksNativeReportExporter),
                    $"Writing {tests.Count} native clash report(s) via %TEMP% (driver: {driverDescription}, {format}: {formatterDescription}).");
                LcClClashReport.SetCurrentReportFormatter(formatterIndex);
                return ExportPass(doc, format, targetReportDir, tests, fileStems, clashTestsById, savedFiles, errors);
            }
            finally
            {
                if (originalReportFields != null)
                {
                    TryRestore(
                        () => RestoreAll(
                            originalReportFields,
                            LcClClashReport.NumReportFields(),
                            LcClClashReport.GetReportField,
                            (field, enabled) => field.SetEnabled(enabled)),
                        "report fields");
                }

                if (originalStatusFlags != null)
                {
                    TryRestore(
                        () => RestoreAll(
                            originalStatusFlags,
                            LcClClashReport.NumStatusFlags(),
                            LcClClashReport.GetStatusFlag,
                            (flag, enabled) => flag.SetEnabled(enabled)),
                        "status flags");
                }

                TryRestore(() => displaySettings.HideOther = originalHideOther, "hide other");
                TryRestore(() => LcClClashReport.SetCurrentGroupMode(originalGroupMode), "group mode");
                TryRestore(() => LcClClashReport.SetCurrentFilterMode(originalFilterMode), "filter mode");
                TryRestore(() => LcClClashReport.SetCurrentReportFormatter(originalFormatter), "formatter");
                TryRestore(() => LcClClashReport.SetCurrentReportDriver(originalDriver), "driver");
                TryRestore(
                    () =>
                    {
                        if (originalCurrentTest != null && !originalCurrentTest.IsDisposed)
                        {
                            ClashCurrentIssue.CurrentTest = originalCurrentTest;
                        }
                        else
                        {
                            ClashCurrentIssue.ClearCurrentTest();
                        }
                    },
                    "current test");
            }
        }

        private static int FindFormatter(string[] internalNames, Func<string, bool> displayFallback, string notFoundMessage, out string description)
        {
            return FindNamedIndex(
                LcClClashReport.NumReportFormatters(),
                LcClClashReport.GetReportFormatterInternalName,
                LcClClashReport.GetReportFormatterName,
                internalNames,
                displayFallback,
                notFoundMessage,
                out description);
        }

        private static string ExportPass(
            Document doc,
            ClashExportFormat format,
            string targetDirectory,
            IReadOnlyList<ClashReportTest> tests,
            IReadOnlyDictionary<ClashReportTest, string> fileStems,
            IReadOnlyDictionary<Guid, ClashTest> clashTestsById,
            List<string> savedFiles,
            List<string> errors)
        {
            string formatName = format.ToString();
            string extension = "." + formatName.ToLowerInvariant();
            int total = tests.Count;
            Dictionary<string, string> sourcePaths = GetSourceRvtPaths(doc);
            // Cancel is honoured between tests only: the native writer cannot be interrupted.
            Progress progress = NavisApplication.BeginProgress("Экспорт отчётов", $"{formatName}: отчётов по тестам — {total}");
            try
            {
                // A busy report is re-queued at the tail: its file may be closed while the others are exported.
                IReadOnlyCollection<ClashReportTest> pending = FileWriteHelper.ProcessWithRetry(
                    tests,
                    TryExport,
                    remaining => progress.Update((double)(total - remaining) / total),
                    FileWriteHelper.BusyFileTimeout);

                if (pending.Count > 0 && progress.IsCanceled)
                {
                    string canceled = $"{format}: экспорт отменён, обработано тестов {total - pending.Count} из {total}.";
                    LogManager.Info(nameof(NavisworksNativeReportExporter), canceled);
                    return canceled;
                }

                foreach (ClashReportTest test in pending)
                {
                    LogManager.Warn(nameof(NavisworksNativeReportExporter), $"Skipped {format} clash report '{GetTargetFile(test)}': existing report or its image is in use.");
                    errors.Add($"{format} «{test.Name}»: отчёт или его картинка открыты в другой программе, отчёт не сохранён. Закройте их и повторите экспорт.");
                }

                return null;
            }
            finally
            {
                NavisApplication.EndProgress();
            }

            string GetTargetFile(ClashReportTest test) => Path.Combine(targetDirectory, fileStems[test] + extension);

            // False when the existing report or one of its images is busy; any other failure is final and goes to the errors.
            bool TryExport(ClashReportTest test)
            {
                try
                {
                    if (!clashTestsById.TryGetValue(test.TestId, out ClashTest clashTest))
                    {
                        throw new InvalidOperationException("тест не найден в документе.");
                    }

                    string targetFile = GetTargetFile(test);
                    // Checked before the expensive export; a read-only report throws here, before its images are touched.
                    if (FileWriteHelper.IsLocked(targetFile))
                    {
                        LogManager.Warn(nameof(NavisworksNativeReportExporter), $"Deferring {format} report for '{test.Name}': target file '{targetFile}' is locked.");
                        return false;
                    }

                    ClashCurrentIssue.CurrentTest = clashTest;
                    if (!LcClClashReport.CanWriteReport(doc.State))
                    {
                        throw new InvalidOperationException("Navisworks не готов к экспорту отчёта о коллизиях.");
                    }

                    string assetsFolderName = fileStems[test] + ClashReportFileWriter.AssetsFolderSuffix;
                    string testImagesDirectory = Path.Combine(targetDirectory, assetsFolderName);
                    LogManager.Info(nameof(NavisworksNativeReportExporter),
                        $"Rendering {format} report '{test.Name}' ({test.TotalCount} clashes) -> '{targetFile}'.");
                    Stopwatch testTimer = Stopwatch.StartNew();
                    (long RenderMs, long CopyMs, int AssetCount) metrics = ExportSingleReport(doc, extension, targetFile, testImagesDirectory, assetsFolderName + "/", sourcePaths);
                    savedFiles.Add(targetFile);
                    LogManager.Info(nameof(NavisworksNativeReportExporter),
                        $"Exported {format} clash report to '{targetFile}' in {testTimer.ElapsedMilliseconds} ms (render {metrics.RenderMs} ms, copy {metrics.CopyMs} ms, assets {metrics.AssetCount}).");
                }
                catch (IOException ex) when (FileWriteHelper.IsSharingViolation(ex))
                {
                    // An image is open, or the report was opened during the render: exported again from the tail.
                    LogManager.Warn(nameof(NavisworksNativeReportExporter), $"Deferring {format} report for '{test.Name}': sharing violation ({ex.Message}).");
                    return false;
                }
                catch (Exception ex)
                {
                    LogManager.Error(nameof(NavisworksNativeReportExporter), $"Failed to export {format} clash report for test '{test.Name}'.", ex);
                    errors.Add($"{format} «{test.Name}»: {ex.Message}");
                }

                return true;
            }
        }

        // Model name in the item paths -> RVT it was exported from (written into the NWC by RevitBIMFusion).
        private static Dictionary<string, string> GetSourceRvtPaths(Document doc)
        {
            var sourcePaths = doc.Models
                .Where(model => model.RootItem != null)
                .Select(model => new
                {
                    Name = model.RootItem.DisplayName,
                    Path = ClashGroupingKeyReader.ReadValue(
                        model.RootItem.PropertyCategories.FindCategoryByName("LcRevitPropertyProject")
                            ?.Properties.FindPropertyByDisplayName("SourceRvtPath"))
                })
                .GroupBy(model => model.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                // Same-named models from different sources cannot be told apart in the report text.
                .Where(group => group.First().Path != null && group.All(model => model.Path == group.First().Path))
                .ToDictionary(group => group.Key, group => group.First().Path, StringComparer.OrdinalIgnoreCase);
            LogManager.Info(nameof(NavisworksNativeReportExporter), $"Source RVT path known for {sourcePaths.Count} of {doc.Models.Count} model(s).");
            return sourcePaths;
        }

        // Returns render time, copy time, and asset count.
        private static (long RenderMs, long CopyMs, int AssetCount) ExportSingleReport(Document doc, string extension, string targetFile, string testImagesDirectory, string linkPrefix, IReadOnlyDictionary<string, string> sourcePaths)
        {
            string workDirectory = Path.Combine(Path.GetTempPath(), "ClashManager", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workDirectory);
            try
            {
                Stopwatch renderTimer = Stopwatch.StartNew();
                using (HeadlessClashGuiProxy guiProxy = new HeadlessClashGuiProxy(workDirectory, extension))
                {
                    bool written = LcClClashReport.WriteReport(doc.State, guiProxy, null, string.Empty);
                    if (!written || guiProxy.Errors.Count > 0)
                    {
                        throw new InvalidOperationException(guiProxy.Errors.Count > 0
                            ? string.Join("; ", guiProxy.Errors)
                            : $"Navisworks вернул false при записи {extension}-отчёта.");
                    }
                }

                long renderMs = renderTimer.ElapsedMilliseconds;
                List<string> files = Directory.EnumerateFiles(workDirectory, "*", SearchOption.AllDirectories).ToList();
                string reportFile = files.FirstOrDefault(path =>
                        string.Equals(Path.GetDirectoryName(path), workDirectory, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException($"Navisworks не создал {extension}-отчёт.");
                files.Remove(reportFile);

                Stopwatch copyTimer = Stopwatch.StartNew();
                ClashReportFileWriter.WriteRelinkedReport(reportFile, targetFile, workDirectory, files, testImagesDirectory, linkPrefix, sourcePaths);

                return (renderMs, copyTimer.ElapsedMilliseconds, files.Count);
            }
            finally
            {
                TryRestore(() => Directory.Delete(workDirectory, true), "report temp folder");
            }
        }

        private static int FindNamedIndex(
            int count,
            NameGetter getInternalName,
            NameGetter getDisplayName,
            string[] exactInternalNames,
            Func<string, bool> displayFallback,
            string notFoundMessage,
            out string description)
        {
            int fallbackIndex = -1;
            string fallbackDescription = null;

            for (int i = 0; i < count; i++)
            {
                getInternalName(i, out string internalName);
                getDisplayName(i, out string displayName);

                if (exactInternalNames.Any(expected => string.Equals(internalName, expected, StringComparison.OrdinalIgnoreCase)))
                {
                    description = $"{internalName} ({displayName})";
                    return i;
                }

                if (fallbackIndex < 0 && !string.IsNullOrEmpty(displayName) && displayFallback(displayName))
                {
                    fallbackIndex = i;
                    fallbackDescription = $"{internalName} ({displayName})";
                }
            }

            if (fallbackIndex >= 0)
            {
                description = fallbackDescription;
                return fallbackIndex;
            }

            throw new InvalidOperationException(notFoundMessage);
        }

        private static int? FindEverythingGroupModeIndex()
        {
            int count = LcClClashReport.NumGroupModes();
            for (int i = 0; i < count; i++)
            {
                LcClClashReport.GetGroupModeName(i, out string modeName);
                if (string.Equals(modeName, "Everything", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(modeName, "Все", StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }

            return null;
        }

        private static List<bool> CaptureAndEnableAll<T>(
            int count,
            Func<int, T> getItem,
            Func<T, bool> getEnabled,
            Action<T, bool> setEnabled) where T : class, IDisposable
        {
            List<bool> states = new List<bool>(count);
            for (int i = 0; i < count; i++)
            {
                using (T item = getItem(i))
                {
                    bool enabled = item != null && getEnabled(item);
                    states.Add(enabled);
                    if (item != null && !enabled)
                    {
                        setEnabled(item, true);
                    }
                }
            }

            return states;
        }

        private static void RestoreAll<T>(
            IReadOnlyList<bool> states,
            int count,
            Func<int, T> getItem,
            Action<T, bool> setEnabled) where T : class, IDisposable
        {
            int limit = Math.Min(states.Count, count);
            for (int i = 0; i < limit; i++)
            {
                using (T item = getItem(i))
                {
                    if (item != null)
                    {
                        setEnabled(item, states[i]);
                    }
                }
            }
        }

        private static void TryRestore(Action action, string label)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                LogManager.Debug(nameof(NavisworksNativeReportExporter), $"Failed to restore {label}: {ex.Message}");
            }
        }
    }
}
