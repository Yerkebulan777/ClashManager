using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using Autodesk.Navisworks.Api.Interop;
using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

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
        private static readonly Regex QuotedValuePattern = new Regex("(?<q>[\"'])(?<v>[^\"'<>]+)\\k<q>", RegexOptions.Compiled);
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
        /// Each report is rendered into its own %TEMP% folder and then moved to the target; images go to
        /// a separate folder for the format and test.
        /// A failing test never stops the others: its error is added to <paramref name="errors"/>.
        /// </summary>
        internal static void ExportReports(
            Document doc,
            ClashExportFormat format,
            DocumentReportTarget target,
            IReadOnlyList<ClashReportTest> tests,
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
                return;
            }

            if (!LcClClashReport.IsInitialised())
            {
                LcClClashReport.Initialise();
            }

            if (!ClashCurrentIssue.IsInitialised())
            {
                ClashCurrentIssue.Initialise();
            }

            Dictionary<Guid, ClashTest> clashTestsById = clashData.Tests.OfType<ClashTest>()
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
            bool isHtml = format == ClashExportFormat.Html;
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

            try
            {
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
                string reportDirectory = isHtml ? target.HtmlDirectoryPath : target.XmlDirectoryPath;
                ExportPass(doc, format, reportDirectory, target.ImagesDirectoryPath, tests, clashTestsById, savedFiles, errors);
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

        private static void ExportPass(
            Document doc,
            ClashExportFormat format,
            string targetDirectory,
            string imagesDirectory,
            IReadOnlyList<ClashReportTest> tests,
            IReadOnlyDictionary<Guid, ClashTest> clashTestsById,
            List<string> savedFiles,
            List<string> errors)
        {
            string formatName = format.ToString();
            string extension = "." + formatName.ToLowerInvariant();
            string formatImagesFolder = formatName.ToUpperInvariant();
            string formatImagesDirectory = Path.Combine(imagesDirectory, formatImagesFolder);
            string imageLinkPrefix = "../" + Path.GetFileName(imagesDirectory) + "/" + formatImagesFolder + "/";
            HashSet<string> usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ClashReportTest test in tests)
            {
                string stem = ClashReportFileWriter.SanitizeFileName(test.Name, usedNames);
                try
                {
                    if (!clashTestsById.TryGetValue(test.TestId, out ClashTest clashTest))
                    {
                        throw new InvalidOperationException("тест не найден в документе.");
                    }

                    ClashCurrentIssue.CurrentTest = clashTest;
                    if (!LcClClashReport.CanWriteReport(doc.State))
                    {
                        throw new InvalidOperationException("Navisworks не готов к экспорту отчёта о коллизиях.");
                    }

                    string targetFile = Path.Combine(targetDirectory, stem + extension);
                    ExportSingleReport(doc, extension, targetFile, Path.Combine(formatImagesDirectory, stem), imageLinkPrefix + stem + "/");
                    savedFiles.Add(targetFile);
                    LogManager.Info(nameof(NavisworksNativeReportExporter), $"Exported {format} clash report to '{targetFile}'.");
                }
                catch (Exception ex)
                {
                    LogManager.Error(nameof(NavisworksNativeReportExporter), $"Failed to export {format} clash report for test '{test.Name}'.", ex);
                    errors.Add($"{format} «{test.Name}»: {ex.Message}");
                }
            }
        }

        private static void ExportSingleReport(Document doc, string extension, string targetFile, string testImagesDirectory, string linkPrefix)
        {
            string workDirectory = Path.Combine(Path.GetTempPath(), "ClashManager", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workDirectory);
            try
            {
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

                List<string> files = Directory.EnumerateFiles(workDirectory, "*", SearchOption.AllDirectories).ToList();
                string reportFile = files.FirstOrDefault(path =>
                        string.Equals(Path.GetDirectoryName(path), workDirectory, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException($"Navisworks не создал {extension}-отчёт.");
                files.Remove(reportFile);

                if (files.Count == 0)
                {
                    MoveOverwrite(reportFile, targetFile);
                }
                else
                {
                    WriteRelinkedReport(reportFile, targetFile, workDirectory, files, testImagesDirectory, linkPrefix);
                }
            }
            finally
            {
                TryRestore(() => Directory.Delete(workDirectory, true), "report temp folder");
            }
        }

        /// <summary>
        /// Moves rendered images into the per-test folder and writes the report to
        /// <paramref name="targetFile"/> with every quoted reference to them (relative or absolute,
        /// either slash style) rewritten in one pass, keeping the report's original encoding.
        /// </summary>
        private static void WriteRelinkedReport(string reportFile, string targetFile, string workDirectory, IReadOnlyList<string> assets, string testImagesDirectory, string linkPrefix)
        {
            Dictionary<string, string> links = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Directory.CreateDirectory(testImagesDirectory);
            foreach (string asset in assets)
            {
                string fileName = Path.GetFileName(asset);
                string target = Path.Combine(testImagesDirectory, fileName);
                File.Delete(target);
                File.Move(asset, target);

                string relative = asset.Substring(workDirectory.Length).TrimStart('\\', '/');
                string newLink = ClashReportFileWriter.EscapeRelativeReportLink(linkPrefix + fileName);
                foreach (string oldLink in new[] { asset, relative })
                {
                    links[oldLink] = newLink;
                    links[oldLink.Replace('\\', '/')] = newLink;
                }
            }

            byte[] bytes = File.ReadAllBytes(reportFile);
            Encoding encoding = DetectEncoding(bytes, out int preambleLength);
            string text = encoding.GetString(bytes, preambleLength, bytes.Length - preambleLength);
            text = QuotedValuePattern.Replace(
                text,
                match => links.TryGetValue(match.Groups["v"].Value.Trim(), out string newLink)
                    ? match.Groups["q"].Value + newLink + match.Groups["q"].Value
                    : match.Value);

            ClashReportFileWriter.EnsureDirectory(targetFile);
            File.WriteAllText(targetFile, text, encoding);
        }

        private static Encoding DetectEncoding(byte[] bytes, out int preambleLength)
        {
            foreach (Encoding withBom in new Encoding[] { new UTF8Encoding(true), new UnicodeEncoding(false, true), new UnicodeEncoding(true, true) })
            {
                byte[] preamble = withBom.GetPreamble();
                if (bytes.Length >= preamble.Length && bytes.Take(preamble.Length).SequenceEqual(preamble))
                {
                    preambleLength = preamble.Length;
                    return withBom;
                }
            }

            preambleLength = 0;
            try
            {
                _ = new UTF8Encoding(false, true).GetCharCount(bytes);
                return new UTF8Encoding(false);
            }
            catch (DecoderFallbackException)
            {
                return Encoding.Default;
            }
        }

        private static void MoveOverwrite(string source, string target)
        {
            ClashReportFileWriter.EnsureDirectory(target);
            File.Delete(target);
            File.Move(source, target);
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
