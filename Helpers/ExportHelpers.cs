using Autodesk.Navisworks.Api;
using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace ClashManager.Helpers
{
    public sealed class ClashReportBatchExportResult
    {
        public ClashReportBatchExportResult(
            string targetDirectory,
            IReadOnlyList<string> savedFiles,
            IReadOnlyList<string> errors,
            int removedDuplicateCount = 0,
            string cancelNotice = null,
            IReadOnlyList<string> emptyTestNames = null)
        {
            EmptyTestNames = emptyTestNames ?? Array.Empty<string>();
            TargetDirectory = targetDirectory ?? string.Empty;
            SavedFiles = savedFiles ?? Array.Empty<string>();
            Errors = errors ?? Array.Empty<string>();
            RemovedDuplicateCount = removedDuplicateCount;
            CancelNotice = cancelNotice;
        }

        public string TargetDirectory { get; }
        public IReadOnlyList<string> SavedFiles { get; }
        public IReadOnlyList<string> Errors { get; }
        public int RemovedDuplicateCount { get; }
        // Set when the user cancelled the export; a cancel is not an error.
        public string CancelNotice { get; }
        // Reported tests with an empty side: their zero clashes mean nothing was checked.
        public IReadOnlyList<string> EmptyTestNames { get; }
        internal IReadOnlyList<ClashReportTest> EmptyTests { get; set; } = Array.Empty<ClashReportTest>();
        public bool IsSuccess => CancelNotice == null && Errors.Count == 0 && SavedFiles.Count > 0;
    }


    // Where the reports of one document go, in a per-template subfolder next to its .nwf file.
    public sealed class DocumentReportTarget
    {
        public DocumentReportTarget(string directoryPath, string title)
        {
            DirectoryPath = directoryPath;
            ExcelFilePath = Path.Combine(directoryPath, $"{title} Total ClashData{ExcelClashReportExporter.DefaultExtension}");
            HtmlDirectoryPath = Path.Combine(directoryPath, "HTML");
            XmlDirectoryPath = Path.Combine(directoryPath, "XML");
        }

        public string DirectoryPath { get; }
        public string ExcelFilePath { get; }
        public string HtmlDirectoryPath { get; }
        public string XmlDirectoryPath { get; }
    }

    public static class ExportHelpers
    {
        private static readonly char[] PathSeparators = { '\\', '/' };

        internal static int LastPathSeparator(string path) => path.LastIndexOfAny(PathSeparators);

        public const string DefaultTemplateFolderName = "По умолчанию";
        private static readonly ExcelClashReportExporter ExcelExporter = new ExcelClashReportExporter();

        public static string GetTemplateFolderName(string templateName)
        {
            // "ClashDetectiveSettings_Высокая_критичность_Navisworks_28062022" → "Высокая критичность".
            string shortName = string.Join(" ", (templateName ?? string.Empty)
                .Split(new[] { '_', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(word => !IsNoiseWord(word)));
            return ClashReportFileWriter.SanitizeFileName(
                shortName.Length > 0 ? shortName : templateName, null, DefaultTemplateFolderName);
        }

        // Numbers, dates and "(1)" go too: templates that differ only by them share a folder, and the newer export replaces it.
        private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();


        private static bool IsNoiseWord(string word)
        {
            return word.Equals("ClashDetectiveSettings", StringComparison.OrdinalIgnoreCase)
                || word.Equals("Navisworks", StringComparison.OrdinalIgnoreCase)
                || !ContainsLetter(word);
        }


        // Avoid LINQ CharEnumerator boxing when scanning template folder tokens.
        private static bool ContainsLetter(string text)
        {
            foreach (char ch in text)
            {
                if (char.IsLetter(ch))
                {
                    return true;
                }
            }

            return false;
        }

        internal static string GetDocumentFilePath(Document doc)
        {
            if (doc == null || doc.IsDisposed)
            {
                return string.Empty;
            }

            return !string.IsNullOrWhiteSpace(doc.CurrentFileName)
                ? doc.CurrentFileName
                : (doc.FileName ?? string.Empty);
        }

        // The reports go next to the saved .nwf inside a per-template subfolder: the path must be a fully qualified
        // file path (drive or UNC) that names no existing directory, with no second colon and no wildcard.
        public static bool TryResolveDocumentReportTarget(
            string documentFilePath,
            out DocumentReportTarget target,
            out string error)
        {
            return TryResolveDocumentReportTarget(documentFilePath, null, out target, out error);
        }

        public static bool TryResolveDocumentReportTarget(
            string documentFilePath,
            string templateName,
            out DocumentReportTarget target,
            out string error)
        {
            target = null;
            error = "Сначала сохраните файл Navisworks (.nwf), чтобы сохранить отчёты рядом с ним.";

            if (string.IsNullOrWhiteSpace(documentFilePath))
            {
                return false;
            }

            string trimmed = documentFilePath.Trim();
            bool isDrivePath = trimmed.Length >= 3
                && char.IsLetter(trimmed[0])
                && trimmed[1] == ':'
                && (trimmed[2] == '\\' || trimmed[2] == '/');
            bool isUncPath = trimmed.StartsWith(@"\\", StringComparison.Ordinal)
                || trimmed.StartsWith("//", StringComparison.Ordinal);

            int lastSeparator = LastPathSeparator(trimmed);
            string lastSegment = lastSeparator >= 0 ? trimmed.Substring(lastSeparator + 1) : trimmed;

            if ((!isDrivePath && !isUncPath)
                || (isDrivePath ? trimmed.IndexOf(':', 2) : trimmed.IndexOf(':')) >= 0
                || trimmed.EndsWith("\\", StringComparison.Ordinal)
                || trimmed.EndsWith("/", StringComparison.Ordinal)
                || lastSegment == "." || lastSegment == "..")
            {
                return false;
            }

            try
            {
                string fullPath = Path.GetFullPath(trimmed);
                string directory = Path.GetDirectoryName(fullPath);
                string fileName = Path.GetFileName(fullPath);

                // An existing directory names no document file; as before, only drive paths are checked.
                if (string.IsNullOrEmpty(directory)
                    || string.IsNullOrWhiteSpace(fileName)
                    || fileName.IndexOfAny(InvalidFileNameChars) >= 0
                    || fullPath.IndexOf('*') >= 0
                    || fullPath.IndexOf('?') >= 0
                    || (isDrivePath && Directory.Exists(fullPath)))
                {
                    return false;
                }

                string title = Path.GetFileNameWithoutExtension(fullPath);
                string templateFolderName = GetTemplateFolderName(templateName);
                if (string.Equals(Path.GetExtension(fullPath), ".nwf", StringComparison.OrdinalIgnoreCase)
                    && (templateFolderName.Equals("Высокая критичность", StringComparison.OrdinalIgnoreCase)
                        || templateFolderName.Equals("Средняя критичность", StringComparison.OrdinalIgnoreCase)))
                {
                    if (string.IsNullOrWhiteSpace(title))
                    {
                        return false;
                    }

                    templateFolderName = FileNameHelper.GetReportFolderName(title, templateFolderName,
                        sibling => File.Exists(FileWriteHelper.ToIoPath(Path.Combine(directory, sibling))));
                }

                string reportDirectory = Path.Combine(directory, templateFolderName);
                target = new DocumentReportTarget(reportDirectory, string.IsNullOrWhiteSpace(title) ? "ClashManager" : title);
                error = null;
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return false;
            }
        }

        internal static ClashReportBatchExportResult ExportNextToDocument(
            Document doc,
            ClashExportFormat format,
            string templateName,
            int removedDuplicates,
            ICollection<string> excludedTestNames)
        {
            if (doc == null || doc.IsDisposed)
            {
                LogManager.Warn(nameof(ExportHelpers), "Report export aborted: no active Navisworks document.");
                return new ClashReportBatchExportResult(string.Empty, Array.Empty<string>(), new[] { "Нет активного документа Navisworks." });
            }

            Stopwatch exportTimer = Stopwatch.StartNew();
            string documentPath = string.Empty;
            string targetDirectory = string.Empty;
            List<string> savedFiles = new List<string>();
            List<string> errors = new List<string>();
            string cancelNotice = null;
            IReadOnlyList<ClashReportTest> emptyTests = Array.Empty<ClashReportTest>();
            try
            {
                documentPath = GetDocumentFilePath(doc);
                if (!TryResolveDocumentReportTarget(documentPath, templateName, out DocumentReportTarget target, out string error))
                {
                    LogManager.Warn(nameof(ExportHelpers), $"Report export aborted: invalid document target for docPath='{documentPath}', template='{templateName ?? string.Empty}'.");
                    return new ClashReportBatchExportResult(string.Empty, Array.Empty<string>(), new[] { error });
                }

                targetDirectory = target.DirectoryPath;
                LogManager.Info(nameof(ExportHelpers),
                    $"Starting report export: format={format}, template='{templateName ?? DefaultTemplateFolderName}', docPath='{documentPath}', targetDir='{targetDirectory}', excluded={excludedTestNames?.Count ?? 0}.");
                Stopwatch buildTimer = Stopwatch.StartNew();
                IReadOnlyList<ClashReportTest> allTests = ClashReportBuilder.Build(doc);
                IReadOnlyList<ClashReportTest> tests = SelectReportTests(allTests, excludedTestNames);
                LogManager.Info(nameof(ExportHelpers), $"Built clash report data for {allTests.Count} test(s) in {buildTimer.ElapsedMilliseconds} ms.");

                // The rebuild can leave only unchecked names; an empty report must not replace the previous one.
                if (tests.Count == 0 && allTests.Count > 0)
                {
                    LogManager.Warn(nameof(ExportHelpers), $"Report export aborted: all {allTests.Count} test(s) are excluded from the report.");
                    errors.Add("Все созданные проверки сняты с отчёта. Прежние отчёты не изменены.");
                    return new ClashReportBatchExportResult(targetDirectory, savedFiles, errors, removedDuplicates);
                }

                emptyTests = tests.Where(test => test.HasEmptySelection).ToList();
                if (emptyTests.Count > 0)
                {
                    LogManager.Warn(nameof(ExportHelpers), $"Test(s) with an empty selection: {string.Join(", ", emptyTests.Select(test => test.Name))}");
                }

                IReadOnlyList<string> failedCleanup = DirectoryCleanupHelper.ClearDirectory(targetDirectory, FileWriteHelper.BusyFileTimeout);
                List<string> attemptedNativeFiles = new List<string>();

                // Excel first: it is fast and complete, so a slow or failing native HTML/XML pass never costs the user the summary.
                bool isExcelBusy = !TryExportExcelReport(tests, target, savedFiles, errors);
                if (isExcelBusy)
                {
                    LogManager.Warn(nameof(ExportHelpers), $"Excel report '{target.ExcelFilePath}' is busy; deferring retry until after native export.");
                }

                try
                {
                    if (format != ClashExportFormat.ExcelOnly)
                    {
                        List<ClashReportTest> testsWithClashes = tests.Where(test => test != null && test.TotalCount > 0).ToList();
                        if (testsWithClashes.Count == 0)
                        {
                            LogManager.Info(nameof(ExportHelpers), $"Skipping {format} report export: 0 of {tests.Count} test(s) have clashes.");
                        }
                        else
                        {
                            Dictionary<ClashReportTest, string> fileStems = ClashReportFileWriter.AssignFileStems(allTests);
                            string nativeDirectory = format == ClashExportFormat.Html ? target.HtmlDirectoryPath : target.XmlDirectoryPath;
                            string extension = "." + format.ToString().ToLowerInvariant();
                            attemptedNativeFiles.AddRange(testsWithClashes.Select(test => Path.Combine(nativeDirectory, fileStems[test] + extension)));
                            LogManager.Info(nameof(ExportHelpers), $"Starting {format} report export for {testsWithClashes.Count} of {tests.Count} test(s) into '{nativeDirectory}'.");
                            cancelNotice = NavisworksNativeReportExporter.ExportReports(doc, format, target, testsWithClashes, fileStems, savedFiles, errors);
                        }
                    }
                }
                finally
                {
                    if (isExcelBusy)
                    {
                        // After a cancel the user is not kept waiting: one last attempt only.
                        RetryExcelReport(tests, target, savedFiles, errors, cancelNotice == null ? FileWriteHelper.BusyFileTimeout : TimeSpan.Zero);
                    }
                }

                ReportUnresolvedCleanupFailures(
                    targetDirectory,
                    target.ExcelFilePath,
                    attemptedNativeFiles,
                    cancelNotice != null,
                    failedCleanup,
                    savedFiles,
                    errors);
            }
            catch (Exception ex)
            {
                LogManager.Error(nameof(ExportHelpers), $"Failed to export clash reports for '{documentPath}'.", ex);
                errors.Add(ex.Message);
            }

            if (errors.Count > 0)
            {
                LogManager.Warn(nameof(ExportHelpers),
                    $"Finished report export with errors in {exportTimer.ElapsedMilliseconds} ms: format={format}, saved={savedFiles.Count}, errors={errors.Count}, canceled={cancelNotice != null}, targetDir='{targetDirectory}'.");
            }
            else
            {
                LogManager.Info(nameof(ExportHelpers),
                    $"Finished report export in {exportTimer.ElapsedMilliseconds} ms: format={format}, saved={savedFiles.Count}, canceled={cancelNotice != null}, targetDir='{targetDirectory}'.");
            }

            return new ClashReportBatchExportResult(targetDirectory, savedFiles, errors, removedDuplicates, cancelNotice,
                emptyTests.Select(test => test.Name).ToList())
            {
                EmptyTests = emptyTests
            };
        }

        internal static void ReportUnresolvedCleanupFailures(
            string targetDirectory,
            string excelFilePath,
            IReadOnlyCollection<string> attemptedNativeFiles,
            bool wasCanceled,
            IReadOnlyList<string> failedCleanup,
            IReadOnlyCollection<string> savedFiles,
            List<string> errors)
        {
            if (failedCleanup == null || failedCleanup.Count == 0)
            {
                return;
            }

            HashSet<string> savedSet = new HashSet<string>(savedFiles.Select(FileWriteHelper.NormalizePath), StringComparer.OrdinalIgnoreCase);
            HashSet<string> resolvedOrReported = new HashSet<string>(savedSet, StringComparer.OrdinalIgnoreCase);
            resolvedOrReported.Add(FileWriteHelper.NormalizePath(excelFilePath));

            List<string> failedNativeAssetPrefixes = new List<string>();
            if (!wasCanceled && attemptedNativeFiles != null)
            {
                foreach (string nativeFile in attemptedNativeFiles)
                {
                    string normalizedNative = FileWriteHelper.NormalizePath(nativeFile);
                    resolvedOrReported.Add(normalizedNative);
                    if (!savedSet.Contains(normalizedNative))
                    {
                        int dotIndex = normalizedNative.LastIndexOf('.');
                        string stemPath = dotIndex > normalizedNative.LastIndexOf('\\')
                            ? normalizedNative.Substring(0, dotIndex)
                            : normalizedNative;
                        failedNativeAssetPrefixes.Add(stemPath + ClashReportFileWriter.AssetsFolderSuffix + "\\");
                    }
                }
            }

            string rootPrefix = FileWriteHelper.NormalizePath(targetDirectory).TrimEnd('\\') + "\\";
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<string> unresolved = new List<string>();
            foreach (string path in failedCleanup)
            {
                string normalized = FileWriteHelper.NormalizePath(path);
                if (resolvedOrReported.Contains(normalized)
                    || failedNativeAssetPrefixes.Any(prefix => normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                string ioPath = FileWriteHelper.ToIoPath(normalized, forceExtended: true);
                if (!File.Exists(ioPath) && !Directory.Exists(ioPath))
                {
                    continue;
                }

                string display = normalized.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)
                    ? normalized.Substring(rootPrefix.Length)
                    : Path.GetFileName(normalized);
                if (seen.Add(display))
                {
                    unresolved.Add(display);
                }
            }

            if (unresolved.Count > 0)
            {
                const int maxPreview = 5;
                string preview = unresolved.Count <= maxPreview
                    ? string.Join(", ", unresolved)
                    : string.Join(", ", unresolved.Take(maxPreview)) + $" и ещё {unresolved.Count - maxPreview}";
                LogManager.Warn(nameof(ExportHelpers), $"Unresolved cleanup failures in '{targetDirectory}': {preview}");
                errors.Add($"Не удалось удалить прежние файлы из папки отчёта: {preview}. Закройте их и повторите экспорт.");
            }
        }

        public static IReadOnlyList<ClashReportTest> SelectReportTests(
            IReadOnlyList<ClashReportTest> tests,
            ICollection<string> excludedTestNames)
        {
            return tests.Where(test => !excludedTestNames.Contains(test.Name)).ToList();
        }

        internal static void RetryExcelReport(
            IReadOnlyList<ClashReportTest> tests,
            DocumentReportTarget target,
            List<string> savedFiles,
            List<string> errors,
            TimeSpan timeout)
        {
            if (FileWriteHelper.ProcessWithRetry(
                    new[] { target }, item => TryExportExcelReport(tests, item, savedFiles, errors, skipIfOpen: true), _ => true, timeout).Count > 0)
            {
                LogManager.Warn(nameof(ExportHelpers), $"Skipped Excel clash report '{target.ExcelFilePath}': existing file is in use.");
                errors.Add($"Excel «{Path.GetFileName(target.ExcelFilePath)}»: файл открыт в другой программе, оставлен старый отчёт. Закройте его и повторите экспорт.");
            }
        }

        // False when the existing file is busy; any other failure is final and goes to the errors.
        // The first attempt goes straight to the write: some programs hold the file open but allow replacing it.
        // Retries set skipIfOpen, so the workbook is not rebuilt on every check.
        internal static bool TryExportExcelReport(
            IReadOnlyList<ClashReportTest> tests,
            DocumentReportTarget target,
            List<string> savedFiles,
            List<string> errors,
            bool skipIfOpen = false)
        {
            string filePath = target.ExcelFilePath;
            try
            {
                if (skipIfOpen && FileWriteHelper.IsLocked(filePath))
                {
                    return false;
                }

                Stopwatch excelTimer = Stopwatch.StartNew();
                ExcelExporter.Export(tests, filePath);
                savedFiles.Add(filePath);
                LogManager.Info(nameof(ExportHelpers), $"Exported Excel clash report to '{filePath}' in {excelTimer.ElapsedMilliseconds} ms.");
            }
            catch (IOException ex) when (FileWriteHelper.IsSharingViolation(ex))
            {
                return false;
            }
            catch (Exception ex)
            {
                LogManager.Error(nameof(ExportHelpers), $"Failed to export Excel clash report to '{filePath}'.", ex);
                errors.Add($"Excel: {ex.Message}");
            }

            return true;
        }
    }
}
