using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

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
        private static readonly HashSet<string> ReservedDeviceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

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

        public static string SanitizeFileName(string name, ISet<string> usedNames, string fallbackName = "ClashTest")
        {
            char[] invalidChars = Path.GetInvalidFileNameChars();
            string defaultName = string.IsNullOrWhiteSpace(fallbackName) ? "ClashTest" : fallbackName;
            string candidate = string.IsNullOrWhiteSpace(name) ? defaultName : name;

            StringBuilder sb = new StringBuilder(candidate.Length);
            foreach (char ch in candidate)
            {
                sb.Append(Array.IndexOf(invalidChars, ch) >= 0 ? '_' : ch);
            }

            string sanitized = sb.ToString().Trim().TrimEnd('.', ' ');
            if (string.IsNullOrWhiteSpace(sanitized))
            {
                sanitized = defaultName;
            }

            int dotIndex = sanitized.IndexOf('.');
            string deviceCandidate = dotIndex >= 0 ? sanitized.Substring(0, dotIndex) : sanitized;
            if (ReservedDeviceNames.Contains(deviceCandidate))
            {
                sanitized = "_" + sanitized;
            }

            if (usedNames == null)
            {
                return sanitized;
            }

            string uniqueName = sanitized;
            int suffix = 2;
            while (!usedNames.Add(uniqueName))
            {
                uniqueName = $"{sanitized} ({suffix})";
                suffix++;
            }

            return uniqueName;
        }
    }
}
