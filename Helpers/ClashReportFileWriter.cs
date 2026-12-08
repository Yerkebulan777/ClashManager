using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ClashManager.Helpers
{
    internal static class ClashReportFileWriter
    {
        private static readonly Regex QuotedValuePattern = new Regex("(?<q>[\"'])(?<v>[^\"'<>]+)\\k<q>", RegexOptions.Compiled);
        private static readonly HashSet<string> ReservedDeviceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        public static void WriteRelinkedReport(
            string reportFile,
            string targetFile,
            string workDirectory,
            IReadOnlyList<string> assets,
            string testImagesDirectory,
            string linkPrefix)
        {
            Dictionary<string, string> links = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string asset in assets)
            {
                string relativePath = asset.Substring(workDirectory.Length).TrimStart('\\', '/');
                string newLink = EscapeRelativeReportLink(linkPrefix + relativePath.Replace('\\', '/'));
                FileWriteHelper.CopyAtomically(asset, Path.Combine(testImagesDirectory, relativePath));
                foreach (string oldLink in new[] { asset, relativePath })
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

            FileWriteHelper.WriteAtomically(targetFile, output =>
            {
                using (StreamWriter writer = new StreamWriter(output, encoding))
                {
                    writer.Write(text);
                }
            });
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

        public static string EscapeRelativeReportLink(string path)
        {
            return string.Join("/", path.Split('/').Select(segment => Uri.EscapeDataString(segment).Replace("'", "%27")));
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
