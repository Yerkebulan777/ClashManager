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
        private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();
        private static readonly (Encoding Encoding, byte[] Preamble)[] BomEncodings =
        {
            CreateBomEntry(new UTF8Encoding(true)),
            CreateBomEntry(new UnicodeEncoding(false, true)),
            CreateBomEntry(new UnicodeEncoding(true, true))
        };
        private static readonly UTF8Encoding StrictUtf8NoBom = new UTF8Encoding(false, true);
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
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
                        {
                            WriteReplacements(writer, text, QuotedValuePattern, ReplaceLink, ItemPathPattern, ReplaceItemPath);
                        }
                        else
                        {
                            WriteReplacements(writer, text, ItemPathPattern, ReplaceItemPath);
                        }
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

        // Stream replacements from two regex cursors in ascending order to avoid materializing a full copy of text.
        private static void WriteReplacements(
            StreamWriter writer,
            string text,
            Regex firstPattern,
            MatchEvaluator firstReplace,
            Regex secondPattern,
            MatchEvaluator secondReplace)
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

            Match first = firstPattern.Match(text);
            Match second = secondPattern.Match(text);
            while (first.Success || second.Success)
            {
                while (first.Success && first.Index < offset)
                {
                    first = first.NextMatch();
                }

                while (second.Success && second.Index < offset)
                {
                    second = second.NextMatch();
                }

                if (!first.Success && !second.Success)
                {
                    break;
                }

                bool useFirst = first.Success && (!second.Success || first.Index <= second.Index);
                Match current = useFirst ? first : second;
                string replacement = useFirst ? firstReplace(current) : secondReplace(current);
                if (useFirst)
                {
                    first = first.NextMatch();
                }
                else
                {
                    second = second.NextMatch();
                }

                if (replacement == null)
                {
                    continue;
                }

                WriteUntil(current.Index);
                writer.Write(replacement);
                offset = current.Index + current.Length;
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

        private static (Encoding Encoding, byte[] Preamble) CreateBomEntry(Encoding encoding)
        {
            return (encoding, encoding.GetPreamble());
        }


        private static bool StartsWithBytes(byte[] bytes, byte[] prefix)
        {
            if (bytes.Length < prefix.Length)
            {
                return false;
            }

            for (int i = 0; i < prefix.Length; i++)
            {
                if (bytes[i] != prefix[i])
                {
                    return false;
                }
            }

            return true;
        }


        private static Encoding DetectEncoding(byte[] bytes, out int preambleLength)
        {
            foreach (var entry in BomEncodings)
            {
                if (StartsWithBytes(bytes, entry.Preamble))
                {
                    preambleLength = entry.Preamble.Length;
                    return entry.Encoding;
                }
            }

            preambleLength = 0;
            try
            {
                _ = StrictUtf8NoBom.GetCharCount(bytes);
                return Utf8NoBom;
            }
            catch (DecoderFallbackException)
            {
                return Encoding.Default;
            }
        }

        // Escape each slash-delimited segment without allocating Split/LINQ intermediates per asset.
        public static string EscapeRelativeReportLink(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return string.Empty;
            }

            StringBuilder sb = new StringBuilder(path.Length + 16);
            int start = 0;
            while (true)
            {
                int slash = path.IndexOf('/', start);
                string segment = slash >= 0 ? path.Substring(start, slash - start) : path.Substring(start);
                if (segment.Length > 0)
                {
                    string escaped = Uri.EscapeDataString(segment);
                    sb.Append(escaped.IndexOf('\'') >= 0 ? escaped.Replace("'", "%27") : escaped);
                }

                if (slash < 0)
                {
                    break;
                }

                sb.Append('/');
                start = slash + 1;
            }

            return sb.ToString();
        }

        // Called with every test of the document, so unchecking one never moves another onto its file name.
        public static Dictionary<ClashReportTest, string> AssignFileStems(IReadOnlyList<ClashReportTest> allTests)
        {
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return allTests.ToDictionary(test => test, test => SanitizeFileName(test.Name, usedNames));
        }

        public static string SanitizeFileName(string name, ISet<string> usedNames, string fallbackName = "ClashTest")
        {
            string defaultName = string.IsNullOrWhiteSpace(fallbackName) ? "ClashTest" : fallbackName;
            string candidate = string.IsNullOrWhiteSpace(name) ? defaultName : name;

            StringBuilder sb = new StringBuilder(candidate.Length);
            foreach (char ch in candidate)
            {
                sb.Append(Array.IndexOf(InvalidFileNameChars, ch) >= 0 ? '_' : ch);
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
