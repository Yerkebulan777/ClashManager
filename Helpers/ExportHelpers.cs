using Autodesk.Navisworks.Api;
using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ClashManager.Helpers
{
    public sealed class ClashReportBatchExportResult
    {
        public ClashReportBatchExportResult(
            string targetDirectory,
            IReadOnlyList<string> savedFiles,
            IReadOnlyList<string> errors)
        {
            TargetDirectory = targetDirectory ?? string.Empty;
            SavedFiles = savedFiles ?? Array.Empty<string>();
            Errors = errors ?? Array.Empty<string>();
        }

        public string TargetDirectory { get; }
        public IReadOnlyList<string> SavedFiles { get; }
        public IReadOnlyList<string> Errors { get; }
        public bool IsSuccess => Errors.Count == 0 && SavedFiles.Count > 0;
    }

    public static class ExportHelpers
    {
        private static readonly IClashReportExporter[] Exporters = new IClashReportExporter[]
        {
            new HtmlClashReportExporter(),
            new XmlClashReportExporter(),
            new ExcelClashReportExporter()
        };

        public static IClashReportExporter GetExporter(ClashExportFormat format)
        {
            IClashReportExporter exporter = Exporters.FirstOrDefault(item => item.Format == format);
            if (exporter == null)
            {
                throw new ArgumentOutOfRangeException(nameof(format), format, "Неподдерживаемый формат экспорта.");
            }

            return exporter;
        }

        public static IClashReportExporter ResolveExporter(string filePath, int filterIndex = 1)
        {
            string extension = Path.GetExtension(filePath);
            if (!string.IsNullOrEmpty(extension))
            {
                if (string.Equals(extension, ".html", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(extension, ".htm", StringComparison.OrdinalIgnoreCase))
                {
                    return GetExporter(ClashExportFormat.Html);
                }

                if (string.Equals(extension, ".xml", StringComparison.OrdinalIgnoreCase))
                {
                    return GetExporter(ClashExportFormat.Xml);
                }

                if (string.Equals(extension, ".xlsx", StringComparison.OrdinalIgnoreCase))
                {
                    return GetExporter(ClashExportFormat.Excel);
                }
            }

            int zeroBasedIndex = filterIndex - 1;
            if (zeroBasedIndex >= 0 && zeroBasedIndex < Exporters.Length)
            {
                return Exporters[zeroBasedIndex];
            }

            return GetExporter(ClashExportFormat.Html);
        }

        public static void ExportReport(ClashReportData report, ClashExportFormat format, string filePath)
        {
            if (report == null)
            {
                throw new ArgumentNullException(nameof(report));
            }

            GetExporter(format).Export(report, filePath);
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

        public static bool TryResolveDocumentReportTarget(
            string documentFilePath,
            out string directoryPath,
            out string baseFileName,
            out string error)
        {
            directoryPath = string.Empty;
            baseFileName = string.Empty;
            error = "Сначала сохраните файл Navisworks (.nwf), чтобы сохранить отчёты рядом с ним.";

            if (string.IsNullOrWhiteSpace(documentFilePath))
            {
                return false;
            }

            string trimmed = documentFilePath.Trim();
            if (trimmed.EndsWith("\\", StringComparison.Ordinal) || trimmed.EndsWith("/", StringComparison.Ordinal))
            {
                return false;
            }

            bool isDrivePath = trimmed.Length >= 3
                && char.IsLetter(trimmed[0])
                && trimmed[1] == ':'
                && (trimmed[2] == '\\' || trimmed[2] == '/');
            bool isUncPath = trimmed.StartsWith(@"\\", StringComparison.Ordinal)
                || trimmed.StartsWith("//", StringComparison.Ordinal);

            if (!isDrivePath && !isUncPath)
            {
                return false;
            }

            if ((isDrivePath ? trimmed.IndexOf(':', 2) >= 0 : trimmed.IndexOf(':') >= 0)
                || trimmed.IndexOf('*') >= 0
                || trimmed.IndexOf('?') >= 0)
            {
                return false;
            }

            int lastSep = trimmed.LastIndexOfAny(new[] { '\\', '/' });
            string rawFileName = lastSep >= 0 ? trimmed.Substring(lastSep + 1) : trimmed;
            if (string.IsNullOrWhiteSpace(rawFileName)
                || rawFileName == "."
                || rawFileName == ".."
                || rawFileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                return false;
            }

            try
            {
                string fullPath = Path.GetFullPath(trimmed);
                if (isDrivePath && Directory.Exists(fullPath))
                {
                    return false;
                }

                string fileName = Path.GetFileName(fullPath);
                if (string.IsNullOrWhiteSpace(fileName))
                {
                    return false;
                }

                string directory = Path.GetDirectoryName(fullPath);
                if (string.IsNullOrWhiteSpace(directory))
                {
                    return false;
                }

                string title = Path.GetFileNameWithoutExtension(fullPath);
                if (string.IsNullOrWhiteSpace(title))
                {
                    title = "ClashManager";
                }

                directoryPath = directory;
                baseFileName = $"{title} Total ClashData";
                error = null;
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return false;
            }
        }

        public static ClashReportBatchExportResult ExportAllNextToDocument(ClashReportData report, string documentFilePath)
        {
            if (report == null)
            {
                throw new ArgumentNullException(nameof(report));
            }

            if (!TryResolveDocumentReportTarget(documentFilePath, out string directoryPath, out string baseFileName, out string error))
            {
                return new ClashReportBatchExportResult(string.Empty, Array.Empty<string>(), new[] { error });
            }

            return ExportAllToTarget(report, directoryPath, baseFileName);
        }

        public static ClashReportBatchExportResult ExportAllNextToDocument(Document doc)
        {
            if (doc == null || doc.IsDisposed)
            {
                return new ClashReportBatchExportResult(string.Empty, Array.Empty<string>(), new[] { "Нет активного документа Navisworks." });
            }

            string documentPath = string.Empty;
            try
            {
                documentPath = GetDocumentFilePath(doc);
                if (!TryResolveDocumentReportTarget(documentPath, out string directoryPath, out string baseFileName, out string error))
                {
                    return new ClashReportBatchExportResult(string.Empty, Array.Empty<string>(), new[] { error });
                }

                ClashReportData report = ClashReportBuilder.Build(doc);
                return ExportAllToTarget(report, directoryPath, baseFileName);
            }
            catch (Exception ex)
            {
                LogManager.Error(nameof(ExportHelpers), $"Failed to export clash reports for '{documentPath}'.", ex);
                return new ClashReportBatchExportResult(string.Empty, Array.Empty<string>(), new[] { ex.Message });
            }
        }

        private static ClashReportBatchExportResult ExportAllToTarget(ClashReportData report, string directoryPath, string baseFileName)
        {
            List<string> savedFiles = new List<string>(Exporters.Length);
            List<string> errors = new List<string>();

            foreach (IClashReportExporter exporter in Exporters)
            {
                string filePath = Path.Combine(directoryPath, baseFileName + exporter.DefaultExtension);
                try
                {
                    exporter.Export(report, filePath);
                    savedFiles.Add(filePath);
                    LogManager.Info(nameof(ExportHelpers), $"Exported {exporter.Format} clash report to '{filePath}'.");
                }
                catch (Exception ex)
                {
                    LogManager.Error(nameof(ExportHelpers), $"Failed to export {exporter.Format} clash report to '{filePath}'.", ex);
                    errors.Add($"{exporter.Format}: {ex.Message}");
                }
            }

            return new ClashReportBatchExportResult(directoryPath, savedFiles, errors);
        }
    }
}
