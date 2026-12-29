using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ClashManager.Helpers
{
    // Counts total results and Element 1 per-file results of the document's clash tests:
    // the summary and per-file sheets the Excel report holds, and what the native HTML/XML export pass filters by.
    public static class ClashReportBuilder
    {
        internal const string UnknownFileName = "Без файла";
        private static readonly int StatusCount = Enum.GetValues(typeof(ClashItemStatus)).Length;

        public static IReadOnlyList<ClashReportTest> Build(Document doc)
        {
            if (doc == null)
            {
                throw new ArgumentNullException(nameof(doc));
            }

            double toMm = UnitConversion.ScaleFactor(doc.Units, Units.Millimeters);
            List<ClashReportTest> tests = new List<ClashReportTest>();
            DocumentClashTests clashData = doc.GetClash()?.TestsData;
            if (clashData != null)
            {
                using (var itemFileCache = new ReportFileCache())
                foreach (ClashTest test in clashData.RootTests().OfType<ClashTest>())
                {
                    if (!test.IsDisposed)
                    {
                        ClashReportTest report = BuildTest(test, toMm, itemFileCache);
                        // Only zero-result tests need their search sets evaluated again.
                        if (report.TotalCount == 0)
                        {
                            report.IsSelectionAEmpty = IsEmpty(test.SelectionA, doc);
                            report.IsSelectionBEmpty = IsEmpty(test.SelectionB, doc);
                        }

                        tests.Add(report);
                    }
                }
            }

            return tests;
        }

        private static bool IsEmpty(ClashSelection side, Document doc)
        {
            using (ModelItemCollection items = side.Selection.GetSelectedItems(doc))
            {
                return items.Count == 0;
            }
        }

        private static ClashReportTest BuildTest(
            ClashTest test,
            double toMm,
            ReportFileCache itemFileCache)
        {
            var pairs = new Dictionary<((string, Discipline), (string, Discipline)), int>();
            int[] totalCounts = new int[StatusCount];
            var countsByFile = new Dictionary<string, (int[] Counts, Discipline Discipline)>(StringComparer.OrdinalIgnoreCase);

            if (test.Children != null)
            {
                foreach (SavedItem child in test.Children)
                {
                    if (child == null || child.IsDisposed)
                    {
                        continue;
                    }

                    if (child is GroupItem group)
                    {
                        foreach (ClashResult subResult in ClashDetectHelpers.EnumerateClashResults(group))
                        {
                            if (subResult != null && !subResult.IsDisposed)
                            {
                                RecordClashResult(subResult, totalCounts, countsByFile, itemFileCache, pairs);
                            }
                        }
                    }
                    else if (child is ClashResult result)
                    {
                        RecordClashResult(result, totalCounts, countsByFile, itemFileCache, pairs);
                    }
                }
            }

            List<ClashReportFileSummary> fileSummaries = countsByFile
                .Select(entry => new ClashReportFileSummary(
                    entry.Key,
                    entry.Value.Counts.Sum(),
                    entry.Value.Counts[(int)ClashItemStatus.New],
                    entry.Value.Counts[(int)ClashItemStatus.Active],
                    entry.Value.Counts[(int)ClashItemStatus.Reviewed],
                    entry.Value.Counts[(int)ClashItemStatus.Approved],
                    entry.Value.Counts[(int)ClashItemStatus.Resolved],
                    entry.Value.Discipline))
                .ToList();

            return new ClashReportTest(
                test.DisplayName,
                test.Tolerance * toMm,
                test.LastRun,
                totalCounts.Sum(),
                totalCounts[(int)ClashItemStatus.New],
                totalCounts[(int)ClashItemStatus.Active],
                totalCounts[(int)ClashItemStatus.Reviewed],
                totalCounts[(int)ClashItemStatus.Approved],
                totalCounts[(int)ClashItemStatus.Resolved],
                fileSummaries)
            {
                FilePairs = pairs,
                TestId = test.Guid
            };
        }

        private static void RecordClashResult(
            ClashResult result,
            int[] totalCounts,
            Dictionary<string, (int[] Counts, Discipline Discipline)> countsByFile,
            ReportFileCache itemFileCache,
            Dictionary<((string, Discipline), (string, Discipline)), int> pairs)
        {
            int statusIndex = (int)MapStatus(result.Status);
            totalCounts[statusIndex]++;

            var first = ResolveFile(result, itemFileCache, true);
            var second = ResolveFile(result, itemFileCache, false);
            pairs.TryGetValue((first, second), out int count);
            pairs[(first, second)] = count + 1;

            var (fileName, discipline) = first;
            if (!countsByFile.TryGetValue(fileName, out var bucket))
            {
                bucket = (new int[StatusCount], discipline);
                countsByFile[fileName] = bucket;
            }
            else if (bucket.Discipline == Discipline.Undefined && discipline != Discipline.Undefined)
            {
                countsByFile[fileName] = (bucket.Counts, discipline);
            }

            bucket.Counts[statusIndex]++;
        }

        // Use the composite when the leaf has no model on either side.
        private static (string FileName, Discipline Discipline) ResolveFile(
            ClashResult result,
            ReportFileCache itemFileCache, bool first)
        {
            var file = itemFileCache.Resolve(first ? result.Item1 : result.Item2);
            if (string.IsNullOrEmpty(file.FileName))
            {
                file = itemFileCache.Resolve(first ? result.CompositeItem1 : result.CompositeItem2);
            }

            return string.IsNullOrEmpty(file.FileName) ? (UnknownFileName, Discipline.Undefined) : file;
        }


        // Keep one wrapper per distinct item until the last test has used it.
        private sealed class ReportFileCache : IDisposable
        {
            // Limit native handles even when every result has two unique participants.
            private const int MaxCachedItems = 8192;
            private readonly Dictionary<ModelItem, (ModelItem Key, (string, Discipline) File)> byItem =
                new Dictionary<ModelItem, (ModelItem, (string, Discipline))>();
            private readonly SourceFileCache sources = new SourceFileCache();


            // The cache owns retained keys, including those from the second side.
            public void Dispose() => ReleaseItems();


            // Only managed file information survives a cache reset.
            private void ReleaseItems()
            {
                foreach (ModelItem key in byItem.Keys)
                {
                    key.Dispose();
                }

                byItem.Clear();
            }


            // Release duplicate wrappers immediately without invalidating the stored key.
            public (string FileName, Discipline Discipline) Resolve(ModelItem item)
            {
                if (ClashGroupingKeyReader.IsDisposed(item))
                {
                    return default;
                }

                if (byItem.TryGetValue(item, out var cached))
                {
                    if (!ReferenceEquals(item, cached.Key))
                    {
                        item.Dispose();
                    }

                    return cached.File;
                }

                try
                {
                    if (byItem.Count >= MaxCachedItems)
                    {
                        ReleaseItems();
                    }

                    var file = sources.ResolveSource(ClashGroupingKeyReader.FindSourceFile(item, preferFileName: true));
                    byItem.Add(item, (item, file));
                    return file;
                }
                catch
                {
                    item.Dispose();
                    throw;
                }
            }
        }


        internal sealed class SourceFileCache
        {
            // Bound retention when every element reports a different source.
            private const int MaxSources = 1024;
            private readonly Dictionary<string, (string FileName, Discipline Discipline)> bySource =
                new Dictionary<string, (string, Discipline)>(StringComparer.Ordinal);

            internal (string FileName, Discipline Discipline) ResolveSource(string source)
            {
                if (string.IsNullOrEmpty(source))
                {
                    return default;
                }

                if (!bySource.TryGetValue(source, out var file))
                {
                    string name = ExtractModelFileName(source);
                    file = (name, name == null ? Discipline.Undefined : ProjectStructureHelper.ResolveModelDiscipline(source, name));
                    if (bySource.Count < MaxSources)
                    {
                        bySource.Add(source, file);
                    }
                }

                return file;
            }
        }

        internal static string ExtractModelFileName(string rawSourceFile)
        {
            if (string.IsNullOrWhiteSpace(rawSourceFile))
            {
                return null;
            }

            string trimmed = rawSourceFile.Trim();
            int lastSeparator = ExportHelpers.LastPathSeparator(trimmed);
            string fileName = (lastSeparator >= 0 ? trimmed.Substring(lastSeparator + 1) : trimmed).Trim();
            if (string.IsNullOrEmpty(fileName))
            {
                return null;
            }

            int lastDot = fileName.LastIndexOf('.');
            if (lastDot > 0)
            {
                string stem = fileName.Substring(0, lastDot).Trim();
                if (!string.IsNullOrEmpty(stem))
                {
                    return stem;
                }
            }

            return fileName;
        }

        private static ClashItemStatus MapStatus(ClashResultStatus status)
        {
            switch (status)
            {
                case ClashResultStatus.New:
                    return ClashItemStatus.New;
                case ClashResultStatus.Active:
                    return ClashItemStatus.Active;
                case ClashResultStatus.Reviewed:
                    return ClashItemStatus.Reviewed;
                case ClashResultStatus.Approved:
                    return ClashItemStatus.Approved;
                case ClashResultStatus.Resolved:
                    return ClashItemStatus.Resolved;
                default:
                    return ClashItemStatus.New;
            }
        }
    }
}
