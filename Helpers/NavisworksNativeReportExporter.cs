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
        private static readonly Encoding Utf8WithBom = new UTF8Encoding(true);
        private static readonly Encoding UnicodeLittleEndianWithBom = new UnicodeEncoding(false, true);
        private static readonly Encoding UnicodeBigEndianWithBom = new UnicodeEncoding(true, true);
        private static readonly (Encoding Encoding, byte[] Preamble)[] EncodingsWithPreamble =
        {
            (Utf8WithBom, Utf8WithBom.GetPreamble()),
            (UnicodeLittleEndianWithBom, UnicodeLittleEndianWithBom.GetPreamble()),
            (UnicodeBigEndianWithBom, UnicodeBigEndianWithBom.GetPreamble())
        };
        private static readonly Encoding Utf8WithoutBom = new UTF8Encoding(false);
        private static readonly Encoding Utf8WithoutBomStrict = new UTF8Encoding(false, true);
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
        /// Writes one tabular HTML and one XML report per test via the "Current test" driver.
        /// Each report is rendered into its own %TEMP% folder and then moved to the target; images go to
        /// the shared imagesDirectory\&lt;test&gt; folder that both formats link to.
        /// A failing test never stops the others: its error is added to <paramref name="errors"/>.
        /// </summary>
        internal static void ExportSeparateHtmlAndXml(
            Document doc,
            string htmlDirectory,
            string xmlDirectory,
            string imagesDirectory,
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

            if (!LcClClashReport.CanWriteReport(doc.State))
            {
                throw new InvalidOperationException("Navisworks не готов к экспорту отчёта о коллизиях.");
            }

            if (!ClashCurrentIssue.IsInitialised())
            {
                ClashCurrentIssue.Initialise();
            }

            Dictionary<string, ClashTest> clashTestsByName = new Dictionary<string, ClashTest>(StringComparer.Ordinal);
            foreach (ClashTest clashTest in clashData.Tests.OfType<ClashTest>())
            {
                string name = clashTest.DisplayName ?? string.Empty;
                if (!clashTest.IsDisposed && !clashTestsByName.ContainsKey(name))
                {
                    clashTestsByName.Add(name, clashTest);
                }
            }

            int driverIndex = FindNamedIndex(
                LcClClashReport.NumReportDrivers(),
                LcClClashReport.GetReportDriverInternalName,
                LcClClashReport.GetReportDriverName,
                CurrentTestDriverInternalNames,
                name => name.IndexOf("current", StringComparison.OrdinalIgnoreCase) >= 0
                    || name.IndexOf("текущ", StringComparison.OrdinalIgnoreCase) >= 0,
                "В Navisworks не найден режим отчёта «Текущий тест».",
                out string driverDescription);
            int htmlFormatterIndex = FindFormatter(
                TabularHtmlFormatterInternalNames,
                name => name.IndexOf("html", StringComparison.OrdinalIgnoreCase) >= 0
                    && (name.IndexOf("tabular", StringComparison.OrdinalIgnoreCase) >= 0
                        || name.IndexOf("таблич", StringComparison.OrdinalIgnoreCase) >= 0),
                "В Navisworks не найден форматтер «HTML (Табличное представление)».",
                out string htmlFormatterDescription);
            int xmlFormatterIndex = FindFormatter(
                XmlFormatterInternalNames,
                name => string.Equals(name.Trim(), "XML", StringComparison.OrdinalIgnoreCase),
                "В Navisworks не найден форматтер «XML».",
                out string xmlFormatterDescription);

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

                LogManager.Info(
                    nameof(NavisworksNativeReportExporter),
                    $"Writing {tests.Count} native clash report(s) per format via %TEMP% (driver: {driverDescription}, html: {htmlFormatterDescription}, xml: {xmlFormatterDescription}).");

                // HTML keeps the user's report fields; XML is written afterwards with every field enabled.
                // Images are re-rendered for every exported test, so stale ones (removed or now-empty tests) go first.
                if (Directory.Exists(imagesDirectory))
                {
                    Directory.Delete(imagesDirectory, true);
                }

                LcClClashReport.SetCurrentReportFormatter(htmlFormatterIndex);
                ExportPass(doc, ClashExportFormat.Html, htmlDirectory, imagesDirectory, tests, clashTestsByName, savedFiles, errors);

                originalReportFields = CaptureAndEnableAll(
                    LcClClashReport.NumReportFields(),
                    LcClClashReport.GetReportField,
                    field => field.GetEnabled(),
                    (field, enabled) => field.SetEnabled(enabled));
                LcClClashReport.SetCurrentReportFormatter(xmlFormatterIndex);
                ExportPass(doc, ClashExportFormat.Xml, xmlDirectory, imagesDirectory, tests, clashTestsByName, savedFiles, errors);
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
            IReadOnlyDictionary<string, ClashTest> clashTestsByName,
            List<string> savedFiles,
            List<string> errors)
        {
            string extension;
            switch (format)
            {
                case ClashExportFormat.Html:
                    extension = ".html";
                    break;
                case ClashExportFormat.Xml:
                    extension = ".xml";
                    break;
                default:
                    extension = "." + format.ToString().ToLowerInvariant();
                    break;
            }

            HashSet<string> usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ClashReportTest test in tests)
            {
                // Same sanitize sequence in both passes, so the HTML and XML of a test share one image folder.
                string stem = ClashReportFileWriter.SanitizeFileName(test.Name, usedNames);
                try
                {
                    if (!clashTestsByName.TryGetValue(test.Name, out ClashTest clashTest))
                    {
                        throw new InvalidOperationException("тест не найден в документе.");
                    }

                    ClashCurrentIssue.CurrentTest = clashTest;
                    string savedFile = ExportSingleReport(doc, extension, targetDirectory, imagesDirectory, stem);
                    savedFiles.Add(savedFile);
                    LogManager.Info(nameof(NavisworksNativeReportExporter), $"Exported {format} clash report to '{savedFile}'.");
                }
                catch (Exception ex)
                {
                    LogManager.Error(nameof(NavisworksNativeReportExporter), $"Failed to export {format} clash report for test '{test.Name}'.", ex);
                    errors.Add($"{format} «{test.Name}»: {ex.Message}");
                }
            }
        }

        private static string ExportSingleReport(Document doc, string extension, string targetDirectory, string imagesDirectory, string stem)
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

                string targetFile = Path.Combine(targetDirectory, stem + extension);
                if (files.Count == 0)
                {
                    MoveOverwrite(reportFile, targetFile);
                }
                else
                {
                    // Report dirs and the images dir are siblings, so links are "../<Images>/<test>/<file>".
                    string linkPrefix = "../" + Path.GetFileName(imagesDirectory) + "/" + stem + "/";
                    WriteRelinkedReport(reportFile, targetFile, workDirectory, files, Path.Combine(imagesDirectory, stem), linkPrefix);
                }

                return targetFile;
            }
            finally
            {
                TryRestore(() => Directory.Delete(workDirectory, true), "report temp folder");
            }
        }

        /// <summary>
        /// Moves rendered images into the shared per-test folder and writes the report to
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
                foreach (string oldLink in new[] { asset, relative })
                {
                    links[oldLink] = linkPrefix + fileName;
                    links[oldLink.Replace('\\', '/')] = linkPrefix + fileName;
                }
            }

            byte[] bytes = File.ReadAllBytes(reportFile);
            Encoding encoding = DetectEncoding(bytes, out int preambleLength);
            string text = encoding.GetString(bytes, preambleLength, bytes.Length - preambleLength);
            text = QuotedValuePattern.Replace(
                text,
                match => links.TryGetValue(match.Groups["v"].Value, out string newLink)
                    ? match.Groups["q"].Value + newLink + match.Groups["q"].Value
                    : match.Value);

            ClashReportFileWriter.EnsureDirectory(targetFile);
            File.WriteAllText(targetFile, text, encoding);
        }

        private static Encoding DetectEncoding(byte[] bytes, out int preambleLength)
        {
            foreach ((Encoding encoding, byte[] preamble) in EncodingsWithPreamble)
            {
                if (bytes.Length < preamble.Length)
                {
                    continue;
                }

                bool matches = true;
                for (int i = 0; i < preamble.Length; i++)
                {
                    if (bytes[i] != preamble[i])
                    {
                        matches = false;
                        break;
                    }
                }

                if (matches)
                {
                    preambleLength = preamble.Length;
                    return encoding;
                }
            }

            preambleLength = 0;
            try
            {
                _ = Utf8WithoutBomStrict.GetCharCount(bytes);
                return Utf8WithoutBom;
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
