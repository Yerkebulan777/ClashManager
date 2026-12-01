using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using Autodesk.Navisworks.Api.Interop;
using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ClashManager.Helpers
{
    /// <summary>
    /// Isolates Navisworks Clash interop report calls so offline unit tests never trigger JIT loading of Autodesk.Navisworks.Clash.dll.
    /// </summary>
    internal static class NavisworksNativeReportExporter
    {
        private delegate void NameGetter(int index, out string name);

        private static readonly string[] AllSeparateDriverInternalNames = { "Clash_ReportDriver_AllSeparate" };
        private static readonly string[] TabularHtmlFormatterInternalNames =
        {
            "lcodpclash_report_html_tabular",
            "Clash_ReportFormat_HTMLTabular",
            "lcclash_report_html_tabular"
        };
        private static readonly string[] XmlFormatterInternalNames =
        {
            "lcclash_report_xml",
            "Clash_ReportFormat_XML",
            "lcodpclash_report_xml",
            "xml"
        };

        private sealed class HeadlessClashGuiProxy : LcClClashGUIProxy
        {
            private readonly string _targetDirectory;
            private readonly string _defaultExtension;
            private readonly List<string> _errors = new List<string>();

            public HeadlessClashGuiProxy(string targetDirectory, string defaultExtension)
            {
                _targetDirectory = targetDirectory;
                _defaultExtension = defaultExtension;
            }

            public IReadOnlyList<string> Errors => _errors;

            public override bool PromptForFolder(string title, string startFolder, out string out_folder)
            {
                out_folder = _targetDirectory;
                return true;
            }

            public override bool PromptForFilename(string extension, string suggestedName, string filter, out string out_filename)
            {
                string ext = string.IsNullOrWhiteSpace(extension)
                    ? _defaultExtension
                    : (extension.StartsWith(".", StringComparison.Ordinal) ? extension : "." + extension);
                out_filename = Path.Combine(_targetDirectory, ClashReportFileWriter.SanitizeFileName(suggestedName, null, "ClashReport") + ext);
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

        internal static IReadOnlyList<string> ExportSeparateTabularHtml(
            Document doc,
            string targetDirectory,
            IReadOnlyList<ClashReportTest> tests)
        {
            return ExportSeparateCore(
                doc,
                targetDirectory,
                tests,
                ".html",
                TabularHtmlFormatterInternalNames,
                name => name.IndexOf("html", StringComparison.OrdinalIgnoreCase) >= 0
                    && (name.IndexOf("tabular", StringComparison.OrdinalIgnoreCase) >= 0
                        || name.IndexOf("таблич", StringComparison.OrdinalIgnoreCase) >= 0),
                "В Navisworks не найден форматтер «HTML (Табличное представление)».",
                enableAllReportFields: false);
        }

        internal static IReadOnlyList<string> ExportSeparateXml(
            Document doc,
            string targetDirectory,
            IReadOnlyList<ClashReportTest> tests)
        {
            return ExportSeparateCore(
                doc,
                targetDirectory,
                tests,
                ".xml",
                XmlFormatterInternalNames,
                name => string.Equals(name.Trim(), "XML", StringComparison.OrdinalIgnoreCase),
                "В Navisworks не найден форматтер «XML».",
                enableAllReportFields: true);
        }

        private static IReadOnlyList<string> ExportSeparateCore(
            Document doc,
            string targetDirectory,
            IReadOnlyList<ClashReportTest> tests,
            string fileExtension,
            string[] formatterInternalNames,
            Func<string, bool> formatterDisplayFallback,
            string formatterNotFoundMessage,
            bool enableAllReportFields)
        {
            if (doc == null || doc.IsDisposed)
            {
                throw new ArgumentException("Нет активного документа Navisworks.", nameof(doc));
            }

            if (string.IsNullOrWhiteSpace(targetDirectory))
            {
                throw new ArgumentException("Папка для отчётов не задана.", nameof(targetDirectory));
            }

            doc.GetClash();
            if (!LcClClashReport.IsInitialised())
            {
                LcClClashReport.Initialise();
            }

            if (!LcClClashReport.CanWriteReport(doc.State))
            {
                throw new InvalidOperationException("Navisworks не готов к экспорту отчёта о коллизиях.");
            }

            Directory.CreateDirectory(targetDirectory);

            Dictionary<string, (DateTime LastWriteTimeUtc, long Length)> beforeSnapshots = CaptureFileSnapshots(targetDirectory, "*" + fileExtension);

            int originalDriver = LcClClashReport.GetCurrentReportDriver();
            int originalFormatter = LcClClashReport.GetCurrentReportFormatter();
            bool originalFilterMode = LcClClashReport.GetCurrentFilterMode();
            int originalGroupMode = LcClClashReport.GetCurrentGroupMode();
            List<bool> originalStatusFlags = null;
            List<bool> originalReportFields = null;

            try
            {
                int driverIndex = FindNamedIndex(
                    LcClClashReport.NumReportDrivers(),
                    LcClClashReport.GetReportDriverInternalName,
                    LcClClashReport.GetReportDriverName,
                    AllSeparateDriverInternalNames,
                    name => name.IndexOf("separate", StringComparison.OrdinalIgnoreCase) >= 0
                        || name.IndexOf("разд", StringComparison.OrdinalIgnoreCase) >= 0,
                    "В Navisworks не найден режим отчёта «Все тесты (раздельно)».",
                    out string driverDescription);
                LcClClashReport.SetCurrentReportDriver(driverIndex);

                int formatterIndex = FindNamedIndex(
                    LcClClashReport.NumReportFormatters(),
                    LcClClashReport.GetReportFormatterInternalName,
                    LcClClashReport.GetReportFormatterName,
                    formatterInternalNames,
                    formatterDisplayFallback,
                    formatterNotFoundMessage,
                    out string formatterDescription);
                LcClClashReport.SetCurrentReportFormatter(formatterIndex);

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

                if (enableAllReportFields)
                {
                    originalReportFields = CaptureAndEnableAll(
                        LcClClashReport.NumReportFields(),
                        LcClClashReport.GetReportField,
                        field => field.GetEnabled(),
                        (field, enabled) => field.SetEnabled(enabled));
                }

                LogManager.Info(
                    nameof(NavisworksNativeReportExporter),
                    $"Writing native Navisworks {fileExtension} reports to '{targetDirectory}' (driver: {driverDescription}, formatter: {formatterDescription}, allFields: {enableAllReportFields}).");

                using (HeadlessClashGuiProxy guiProxy = new HeadlessClashGuiProxy(targetDirectory, fileExtension))
                {
                    bool written = LcClClashReport.WriteReport(doc.State, guiProxy, null, string.Empty);
                    if (!written || guiProxy.Errors.Count > 0)
                    {
                        string details = guiProxy.Errors.Count > 0
                            ? string.Join("; ", guiProxy.Errors)
                            : $"Navisworks вернул false при записи {fileExtension}-отчёта.";
                        throw new InvalidOperationException(details);
                    }
                }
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

                TryRestore(() => LcClClashReport.SetCurrentGroupMode(originalGroupMode), "group mode");
                TryRestore(() => LcClClashReport.SetCurrentFilterMode(originalFilterMode), "filter mode");
                TryRestore(() => LcClClashReport.SetCurrentReportFormatter(originalFormatter), "formatter");
                TryRestore(() => LcClClashReport.SetCurrentReportDriver(originalDriver), "driver");
            }

            IReadOnlyList<string> savedFiles = CollectGeneratedFiles(targetDirectory, fileExtension, beforeSnapshots, tests);
            if (tests != null && tests.Count > 0 && savedFiles.Count == 0)
            {
                throw new InvalidOperationException($"Navisworks не создал ни одного {fileExtension}-отчёта в папке '{targetDirectory}'.");
            }

            LogManager.Info(
                nameof(NavisworksNativeReportExporter),
                $"Generated {savedFiles.Count} native {fileExtension} clash report file(s) in '{targetDirectory}'.");
            return savedFiles;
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

        private static Dictionary<string, (DateTime LastWriteTimeUtc, long Length)> CaptureFileSnapshots(string targetDirectory, string searchPattern)
        {
            Dictionary<string, (DateTime LastWriteTimeUtc, long Length)> snapshots =
                new Dictionary<string, (DateTime LastWriteTimeUtc, long Length)>(StringComparer.OrdinalIgnoreCase);

            foreach (string filePath in Directory.EnumerateFiles(targetDirectory, searchPattern, SearchOption.TopDirectoryOnly))
            {
                FileInfo info = new FileInfo(filePath);
                snapshots[filePath] = (info.LastWriteTimeUtc, info.Length);
            }

            return snapshots;
        }

        private static IReadOnlyList<string> CollectGeneratedFiles(
            string targetDirectory,
            string fileExtension,
            IReadOnlyDictionary<string, (DateTime LastWriteTimeUtc, long Length)> beforeSnapshots,
            IReadOnlyList<ClashReportTest> tests)
        {
            List<string> updatedFiles = Directory
                .EnumerateFiles(targetDirectory, "*" + fileExtension, SearchOption.TopDirectoryOnly)
                .Where(path =>
                {
                    FileInfo info = new FileInfo(path);
                    return !beforeSnapshots.TryGetValue(path, out (DateTime LastWriteTimeUtc, long Length) previous)
                        || info.LastWriteTimeUtc > previous.LastWriteTimeUtc
                        || info.Length != previous.Length;
                })
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (updatedFiles.Count > 0 || tests == null || tests.Count == 0)
            {
                return updatedFiles;
            }

            HashSet<string> usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<string> expectedExisting = new List<string>();
            foreach (ClashReportTest test in tests)
            {
                string safeStem = ClashReportFileWriter.SanitizeFileName(test?.Name, usedNames);
                string candidate = Path.Combine(targetDirectory, safeStem + fileExtension);
                if (File.Exists(candidate))
                {
                    expectedExisting.Add(candidate);
                }
            }

            return expectedExisting
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }
}
