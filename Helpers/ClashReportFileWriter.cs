using ClashManager.Logging;
using System;
using ClashManager.Models;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace ClashManager.Helpers
{
    internal static class ClashReportFileWriter
    {
        public const string AssetsFolderSuffix = "_files";

        private static readonly Regex QuotedValuePattern = new Regex("(?<q>[\"'])(?<v>[^\"'<>]+)\\k<q>", RegexOptions.Compiled);
        // An item path: "Файл &gt; Model.nwc &gt; ..." in HTML, <node>Model.nwc</node> elements in XML.
        // Every node followed by a separator is captured as "n".
        // The prefix is captured, not a lookbehind: that is about 8 times faster on multi-MB reports.
        // Its \s* is atomic, or each tag that starts no path is rescanned once per indentation character.
        private static readonly Regex ItemPathPattern = new Regex(
            @"(?<p>>(?>\s*))(?>(?<n>(?:[^<>&]|&(?!gt;))*)(?:&gt;|</node>(?:\s*<node>)?))+",
            RegexOptions.Compiled);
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
            string linkPrefix,
            IReadOnlyDictionary<string, string> sourcePaths = null)
        {
            string reportStem = Path.GetFileNameWithoutExtension(reportFile);
            string nativeDir = string.IsNullOrEmpty(reportStem)
                ? null
                : Path.Combine(workDirectory, reportStem + AssetsFolderSuffix) + Path.DirectorySeparatorChar;
            string assetRoot = nativeDir != null && assets.All(a => a.StartsWith(nativeDir, StringComparison.OrdinalIgnoreCase))
                ? nativeDir
                : workDirectory;

            Dictionary<string, string> links = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> writtenAssetPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<(string Source, string Destination)> copies = new List<(string, string)>(assets.Count);
            foreach (string asset in assets)
            {
                string relativePath = asset.Substring(workDirectory.Length).TrimStart('\\', '/');
                string targetRelativePath = asset.Substring(assetRoot.Length).TrimStart('\\', '/');
                string newLink = EscapeRelativeReportLink(linkPrefix + targetRelativePath.Replace('\\', '/'));
                string destinationPath = Path.Combine(testImagesDirectory, targetRelativePath);
                copies.Add((asset, destinationPath));
                writtenAssetPaths.Add(FileWriteHelper.NormalizePath(destinationPath));

                RegisterLink(asset);
                RegisterLink(relativePath);

                void RegisterLink(string oldLink)
                {
                    links[oldLink] = newLink;
                    links[oldLink.Replace('\\', '/')] = newLink;
                }
            }

            try
            {
                // Small files on a network share: the time goes to round trips, so copy several at once.
                Parallel.ForEach(
                    copies,
                    new ParallelOptions { MaxDegreeOfParallelism = 8 },
                    copy => FileWriteHelper.CopyAtomically(copy.Source, copy.Destination));
            }
            catch (AggregateException ex)
            {
                // The user sees the message, so report the real I/O error.
                ExceptionDispatchInfo.Capture(ex.InnerExceptions[0]).Throw();
            }

            byte[] bytes = File.ReadAllBytes(FileWriteHelper.ToIoPath(reportFile));
            Encoding encoding = DetectEncoding(bytes, out int preambleLength);
            string text = encoding.GetString(bytes, preambleLength, bytes.Length - preambleLength);
            string ReplaceLink(Match match) =>
                links.TryGetValue(match.Groups["v"].Value.Trim(), out string newLink)
                    ? match.Groups["q"].Value + newLink + match.Groups["q"].Value
                    : null;

            // The absolute source path replaces the model node and everything before it.
            // The deepest node with a known source wins: that RVT is the one the element comes from.
            string ReplaceItemPath(Match match)
            {
                CaptureCollection nodes = match.Groups["n"].Captures;
                for (int i = nodes.Count - 1; i >= 0; i--)
                {
                    string node = nodes[i].Value.TrimEnd();
                    if (sourcePaths.TryGetValue(WebUtility.HtmlDecode(node.TrimStart()), out string sourcePath))
                    {
                        return match.Groups["p"].Value + WebUtility.HtmlEncode(sourcePath)
                            + match.Value.Substring(nodes[i].Index + node.Length - match.Index);
                    }
                }

                return null;
            }

            FileWriteHelper.WriteAtomically(targetFile, output =>
            {
                using (StreamWriter writer = new StreamWriter(output, encoding))
                {
                    if (sourcePaths?.Count > 0)
                    {
                        if (links.Count > 0)
                            text = QuotedValuePattern.Replace(text, match => ReplaceLink(match) ?? match.Value);
                        WriteReplacements(writer, text, ItemPathPattern, ReplaceItemPath);
                    }
                    else if (links.Count > 0)
                    {
                        WriteReplacements(writer, text, QuotedValuePattern, ReplaceLink);
                    }
                    else
                    {
                        writer.Write(text);
                    }
                }
            });

            CleanupStaleAssets(testImagesDirectory, writtenAssetPaths);
        }

        private static void WriteReplacements(StreamWriter writer, string text, Regex pattern, MatchEvaluator replace)
        {
            var buffer = new char[8192];
            int offset = 0;
            void WriteUntil(int end)
            {
                while (offset < end)
                {
                    int count = Math.Min(buffer.Length, end - offset);
                    text.CopyTo(offset, buffer, 0, count);
                    writer.Write(buffer, 0, count);
                    offset += count;
                }
            }

            for (Match match = pattern.Match(text); match.Success; match = match.NextMatch())
            {
                string replacement = replace(match);
                if (replacement == null)
                    continue;

                WriteUntil(match.Index);
                writer.Write(replacement);
                offset += match.Length;
            }
            WriteUntil(text.Length);
        }

        public static void CleanupStaleAssets(string assetsDirectory, ISet<string> keepFiles)
        {
            if (string.IsNullOrWhiteSpace(assetsDirectory))
            {
                return;
            }

            string ioAssetsDirectory = FileWriteHelper.ToIoPath(assetsDirectory);
            if (!Directory.Exists(ioAssetsDirectory))
            {
                return;
            }

            if (keepFiles.Count == 0)
            {
                TryIo(() => Directory.Delete(ioAssetsDirectory, true), assetsDirectory);
                return;
            }

            CleanupDirectory(assetsDirectory, keepFiles, deleteIfEmpty: false);
        }

        private static void CleanupDirectory(string directoryPath, ISet<string> keepFiles, bool deleteIfEmpty)
        {
            string ioDirectoryPath = FileWriteHelper.ToIoPath(directoryPath);
            TryIo(() =>
            {
                foreach (string existingFile in Directory.EnumerateFiles(ioDirectoryPath).ToList())
                {
                    if (!keepFiles.Contains(FileWriteHelper.NormalizePath(existingFile)))
                    {
                        TryIo(
                            () => File.Delete(FileWriteHelper.ToIoPath(existingFile)),
                            FileWriteHelper.StripExtendedPrefix(existingFile));
                    }
                }

                foreach (string subdirectory in Directory.EnumerateDirectories(ioDirectoryPath).ToList())
                {
                    CleanupDirectory(
                        FileWriteHelper.StripExtendedPrefix(subdirectory),
                        keepFiles,
                        deleteIfEmpty: true);
                }

                if (deleteIfEmpty && !Directory.EnumerateFileSystemEntries(ioDirectoryPath).Any())
                {
                    Directory.Delete(ioDirectoryPath, false);
                }
            }, directoryPath);
        }

        private static void TryIo(Action action, string path)
        {
            try
            {
                action();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                LogManager.Debug(nameof(ClashReportFileWriter), $"Failed asset cleanup at '{path}': {ex.Message}");
            }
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

        // Called with every test of the document, so unchecking one never moves another onto its file name.
        public static Dictionary<ClashReportTest, string> AssignFileStems(IReadOnlyList<ClashReportTest> allTests)
        {
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return allTests.ToDictionary(test => test, test => SanitizeFileName(test.Name, usedNames));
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
