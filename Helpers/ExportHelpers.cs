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
            string cancelNotice = null)
        {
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
        public bool IsSuccess => CancelNotice == null && Errors.Count == 0 && SavedFiles.Count > 0;
    }


    // Where the reports of one document go, in a per-template subfolder next to its .nwf file.
    public sealed class DocumentReportTarget
    {
        public DocumentReportTarget(string directoryPath, string title)
        {
            DirectoryPath = directoryPath;
            ExcelFilePath = Path.Combine(directoryPath, $"{title} Total ClashData{ExcelClashReportExporter.DefaultExtension}");
            HtmlDirectoryPath = Path.Combine(directoryPath, $"{title} HTML Reports");
            XmlDirectoryPath = Path.Combine(directoryPath, $"{title} XML Reports");
        }

        public string DirectoryPath { get; }
        public string ExcelFilePath { get; }
        public string HtmlDirectoryPath { get; }
        public string XmlDirectoryPath { get; }
    }

    public static class ExportHelpers
    {
        public const string DefaultTemplateFolderName = "По умолчанию";
        private static readonly ExcelClashReportExporter ExcelExporter = new ExcelClashReportExporter();

        public static string GetTemplateFolderName(string templateName)
        {
            return ClashReportFileWriter.SanitizeFileName(templateName, null, DefaultTemplateFolderName);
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

            int lastSeparator = trimmed.LastIndexOfAny(new[] { '\\', '/' });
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
                    || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                    || fullPath.IndexOf('*') >= 0
                    || fullPath.IndexOf('?') >= 0
                    || (isDrivePath && Directory.Exists(fullPath)))
                {
                    return false;
                }

                string title = Path.GetFileNameWithoutExtension(fullPath);
                string templateFolderName = GetTemplateFolderName(templateName);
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
                return new ClashReportBatchExportResult(string.Empty, Array.Empty<string>(), new[] { "Нет активного документа Navisworks." });
            }

            string documentPath = string.Empty;
            string targetDirectory = string.Empty;
            List<string> savedFiles = new List<string>();
            List<string> errors = new List<string>();
            string cancelNotice = null;
            try
            {
                documentPath = GetDocumentFilePath(doc);
                if (!TryResolveDocumentReportTarget(documentPath, templateName, out DocumentReportTarget target, out string error))
                {
                    return new ClashReportBatchExportResult(string.Empty, Array.Empty<string>(), new[] { error });
                }

                targetDirectory = target.DirectoryPath;
                Stopwatch buildTimer = Stopwatch.StartNew();
                IReadOnlyList<ClashReportTest> allTests = ClashReportBuilder.Build(doc);
                IReadOnlyList<ClashReportTest> tests = SelectReportTests(allTests, excludedTestNames);
                LogManager.Info(nameof(ExportHelpers), $"Built clash report data for {allTests.Count} test(s) in {buildTimer.ElapsedMilliseconds} ms.");

                // The rebuild can leave only unchecked names; an empty report must not replace the previous one.
                if (tests.Count == 0 && allTests.Count > 0)
                {
                    errors.Add("Все созданные проверки сняты с отчёта. Прежние отчёты не изменены.");
                    return new ClashReportBatchExportResult(targetDirectory, savedFiles, errors, removedDuplicates);
                }

                // Excel first: it is fast and complete, so a slow or failing native HTML/XML pass never costs the user the summary.
                bool isExcelBusy = !TryExportExcelReport(tests, target, savedFiles, errors);
                try
                {
                    if (format != ClashExportFormat.ExcelOnly)
                    {
                        List<ClashReportTest> testsWithClashes = tests.Where(test => test != null && test.TotalCount > 0).ToList();
                        if (testsWithClashes.Count > 0)
                        {
                            cancelNotice = NavisworksNativeReportExporter.ExportReports(doc, format, target, testsWithClashes, ClashReportFileWriter.AssignFileStems(allTests), savedFiles, errors);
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
            }
            catch (Exception ex)
            {
                LogManager.Error(nameof(ExportHelpers), $"Failed to export clash reports for '{documentPath}'.", ex);
                errors.Add(ex.Message);
            }

            return new ClashReportBatchExportResult(targetDirectory, savedFiles, errors, removedDuplicates, cancelNotice);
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
