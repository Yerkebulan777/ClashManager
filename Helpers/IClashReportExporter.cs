using ClashManager.Models;
using System;
using System.IO;

namespace ClashManager.Helpers
{
    public interface IClashReportExporter
    {
        ClashExportFormat Format { get; }
        string Filter { get; }
        string DefaultExtension { get; }
        void Export(ClashReportData report, string filePath);
    }

    internal static class ClashReportFileWriter
    {
        public static void EnsureDirectory(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                throw new ArgumentException("Путь к файлу не задан.", nameof(filePath));
            }

            string directoryPath = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directoryPath))
            {
                Directory.CreateDirectory(directoryPath);
            }
        }
    }
}
