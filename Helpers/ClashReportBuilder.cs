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
                var itemFileCache = new Dictionary<ModelItem, (string FileName, Discipline Discipline)>();
                foreach (ClashTest test in clashData.Tests.OfType<ClashTest>())
                {
                    if (!test.IsDisposed)
                    {
                        tests.Add(BuildTest(test, toMm, itemFileCache));
                    }
                }
            }

            return tests;
        }

        private static ClashReportTest BuildTest(
            ClashTest test,
            double toMm,
            Dictionary<ModelItem, (string FileName, Discipline Discipline)> itemFileCache)
        {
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
                                RecordClashResult(subResult, totalCounts, countsByFile, itemFileCache);
                            }
                        }
                    }
                    else if (child is ClashResult result)
                    {
                        RecordClashResult(result, totalCounts, countsByFile, itemFileCache);
                    }
                }
            }

            List<ClashReportFileSummary> fileSummaries = countsByFile
                .OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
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
                TestId = test.Guid
            };
        }

        private static void RecordClashResult(
            ClashResult result,
            int[] totalCounts,
            Dictionary<string, (int[] Counts, Discipline Discipline)> countsByFile,
            Dictionary<ModelItem, (string FileName, Discipline Discipline)> itemFileCache)
        {
            int statusIndex = (int)MapStatus(result.Status);
            totalCounts[statusIndex]++;

            (string fileName, Discipline discipline) = ResolveItem1File(result, itemFileCache);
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

        private static (string FileName, Discipline Discipline) ResolveItem1File(
            ClashResult result,
            Dictionary<ModelItem, (string FileName, Discipline Discipline)> itemFileCache)
        {
            ModelItem item1 = !ClashGroupingKeyReader.IsDisposed(result.Item1) ? result.Item1 : null;
            var resolved = ResolveModelItemFile(item1, itemFileCache);
            if (!string.IsNullOrEmpty(resolved.FileName))
            {
                return resolved;
            }

            ModelItem composite1 = !ClashGroupingKeyReader.IsDisposed(result.CompositeItem1) ? result.CompositeItem1 : null;
            if (composite1 != null && !Equals(composite1, item1))
            {
                resolved = ResolveModelItemFile(composite1, itemFileCache);
                if (!string.IsNullOrEmpty(resolved.FileName))
                {
                    return resolved;
                }
            }

            return (UnknownFileName, Discipline.Undefined);
        }

        private static (string FileName, Discipline Discipline) ResolveModelItemFile(
            ModelItem start,
            Dictionary<ModelItem, (string FileName, Discipline Discipline)> itemFileCache)
        {
            if (start == null)
            {
                return default;
            }

            if (itemFileCache.TryGetValue(start, out var cached))
            {
                return cached;
            }

            string rawSource = ClashGroupingKeyReader.FindSourceFile(start, preferFileName: true);
            string fileName = ExtractModelFileName(rawSource);
            Discipline discipline = !string.IsNullOrEmpty(fileName)
                ? ProjectStructureHelper.ResolveModelDiscipline(rawSource, fileName)
                : Discipline.Undefined;
            var resolved = (fileName, discipline);
            itemFileCache[start] = resolved;
            return resolved;
        }

        internal static string ExtractModelFileName(string rawSourceFile)
        {
            if (string.IsNullOrWhiteSpace(rawSourceFile))
            {
                return null;
            }

            string trimmed = rawSourceFile.Trim();
            int lastSeparator = trimmed.LastIndexOfAny(new[] { '\\', '/' });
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
