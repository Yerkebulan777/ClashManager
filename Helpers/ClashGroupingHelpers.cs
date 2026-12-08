using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using GroupItem = Autodesk.Navisworks.Api.GroupItem;
using NavisApplication = Autodesk.Navisworks.Api.Application;

namespace ClashManager.Helpers
{
    // Outcome of grouping, or ungrouping, the results of a few clash tests.
    internal sealed class ClashGroupingResult
    {
        public GroupingMode First { get; set; }
        public GroupingMode Second { get; set; }
        // true when the groups were removed instead of being created.
        public bool IsUngroup { get; set; }
        // Tests whose groups were changed.
        public int TestCount { get; set; }
        public int ResultCount { get; set; }
        public int GroupCount { get; set; }
        public int LooseCount { get; set; }
        // true when the user canceled; the tests done by then stay as they were grouped.
        public bool WasCanceled { get; set; }
        public int RemovedDuplicateCount { get; set; }
        public TimeSpan Elapsed { get; set; }
    }


    // Groups the results of clash tests in the document.
    internal static class ClashGroupingHelpers
    {
        // Read keys and copy results in batches between progress updates.
        private const int ProgressBatchSize = 32;
        private const double KeyReadingFraction = 0.5;


        public static ClashGroupingResult Group(
            Document document,
            DocumentClashTests clashData,
            IList<ClashTest> tests,
            GroupingMode first,
            GroupingMode second,
            IReadOnlyList<ItemFileModel> models,
            Progress progress)
        {
            if (first == GroupingMode.None)
            {
                throw new ArgumentException("The first level of grouping is required.", nameof(first));
            }

            return Run(document, clashData, tests, first, second, models, progress);
        }


        public static ClashGroupingResult Ungroup(Document document, DocumentClashTests clashData, IList<ClashTest> tests)
        {
            return Run(document, clashData, tests, GroupingMode.None, GroupingMode.None, null, null);
        }


        private static ClashGroupingResult Run(
            Document document,
            DocumentClashTests clashData,
            IList<ClashTest> tests,
            GroupingMode first,
            GroupingMode second,
            IReadOnlyList<ItemFileModel> models,
            Progress progress)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            if (clashData == null)
            {
                throw new ArgumentNullException(nameof(clashData));
            }

            if (tests == null)
            {
                throw new ArgumentNullException(nameof(tests));
            }

            Stopwatch stopwatch = Stopwatch.StartNew();
            ClashGroupingResult result = new ClashGroupingResult
            {
                First = first,
                Second = first == GroupingMode.None ? GroupingMode.None : second,
                IsUngroup = first == GroupingMode.None
            };

            List<ClashTest> liveTests = tests.Where(test => !test.IsDisposed).ToList();
            if (liveTests.Count == 0)
            {
                return result;
            }

            bool ownsProgress = progress == null;
            try
            {
                if (ownsProgress)
                {
                    progress = NavisApplication.BeginProgress("Проверка коллизий", "Обработка результатов...");
                }

                for (int i = 0; i < liveTests.Count; i++)
                {
                    ClashTest test = liveTests[i];
                    bool completed = false;
                    progress.BeginSubOperation(1.0 / (liveTests.Count - i), $"Проверка {i + 1} из {liveTests.Count}: {test.DisplayName}");
                    try
                    {
                        if (progress.Update(0.0))
                        {
                            completed = GroupTest(document, clashData, test, first, second, models, progress, result);
                        }
                    }
                    finally
                    {
                        progress.EndSubOperation(completed);
                    }

                    if (!completed)
                    {
                        result.WasCanceled = true;
                        break;
                    }
                }
            }
            finally
            {
                if (ownsProgress && progress != null)
                {
                    NavisApplication.EndProgress();
                }
            }

            stopwatch.Stop();
            result.Elapsed = stopwatch.Elapsed;
            string by = result.IsUngroup ? string.Empty : $" by {ClashGroupingRules.ModeLabel(first)} then {ClashGroupingRules.ModeLabel(result.Second)}";
            LogManager.Info(
                nameof(ClashGroupingHelpers),
                (result.IsUngroup ? "Ungrouped " : "Grouped ") + $"{result.ResultCount} result(s) of {result.TestCount} test(s){by}: "
                + $"{result.GroupCount} group(s), {result.LooseCount} outside in {result.Elapsed.TotalSeconds:F2}s"
                + (result.WasCanceled ? " [CANCELED]." : "."));

            return result;
        }


        // Returns false when the user cancels before the grouped test is written.
        private static bool GroupTest(
            Document document,
            DocumentClashTests clashData,
            ClashTest test,
            GroupingMode first,
            GroupingMode second,
            IReadOnlyList<ItemFileModel> models,
            Progress progress,
            ClashGroupingResult result)
        {
            List<ClashResult> results = ClashDetectHelpers.EnumerateClashResults(test)
                .Where(item => !item.IsDisposed)
                .ToList();
            int removedDuplicates = 0;
            if (first != GroupingMode.None)
            {
                results = ClashDuctInsulationDeduplicatorHelper.FilterOutDuplicates(document, results, out removedDuplicates, progress);
                if (progress != null && progress.IsCanceled)
                {
                    return false;
                }
            }

            bool hasGroups = test.Children.Any(child => child is GroupItem);

            ProgressKeys keys = new ProgressKeys(progress, results.Count * (second == GroupingMode.None ? 1 : 2));
            ClashGroupingKeyReader reader = new ClashGroupingKeyReader(document, models, first, second);
            ClashGroupingPlan<ClashResult> plan = first == GroupingMode.None
                ? ClashGroupingPlanner.Plan(results, null, null)
                : ClashGroupingPlanner.Plan(
                    results,
                    keys.Guard(reader.KeysFor(first, true)),
                    second == GroupingMode.None ? null : keys.Guard(reader.KeysFor(second, false)));
            bool canceled = keys.Canceled || progress.IsCanceled;
            string storeys = reader.DescribeStoreyDecisions();
            string modes = first == GroupingMode.None ? "ungroup" : $"{first} → {second}";
            string log = $"Grouping plan '{test.DisplayName}' ({modes}): {results.Count} result(s), "
                + $"{plan.Groups.Count} group(s), {plan.LooseItems.Count} outside"
                + (removedDuplicates > 0 ? $", {removedDuplicates} inner duct duplicate(s) removed" : string.Empty);
            if (plan.Groups.Count > 0)
            {
                log += " | group examples: " + string.Join(", ", plan.Groups.Take(3)
                    .Select(group => $"{group.Label}={group.Items.Count}"));
            }

            if (storeys.Length > 0)
            {
                log += $" | level lookups: {storeys}";
            }

            if (keys.ReadFailures > 0)
            {
                log += $" | {keys.ReadFailures} key read failure(s), first: {keys.FirstReadError}";
            }

            LogManager.Info(nameof(ClashGroupingHelpers), (log + (canceled ? " [CANCELED]" : string.Empty))
                .Replace('\r', ' ').Replace('\n', ' '));
            if (canceled)
            {
                return false;
            }

            if (plan.Groups.Count == 0 && !hasGroups && removedDuplicates == 0)
            {
                return true;
            }

            if (!Apply(document, clashData, test, plan, results.Count, progress))
            {
                return false;
            }

            result.TestCount++;
            result.ResultCount += results.Count;
            result.GroupCount += plan.Groups.Count;
            result.LooseCount += plan.LooseItems.Count;
            result.RemovedDuplicateCount += removedDuplicates;
            return true;
        }


        // Prepare the entire replacement before editing the document so cancellation needs no rollback.
        private static bool Apply(
            Document document,
            DocumentClashTests clashData,
            ClashTest test,
            ClashGroupingPlan<ClashResult> plan,
            int totalResults,
            Progress progress)
        {
            using (ClashTest replacement = (ClashTest)test.CreateCopyWithoutChildren())
            {
                SavedItemCollection children = replacement.Children;
                int copied = 0;
                foreach (ClashGroupingBucket<ClashResult> bucket in plan.Groups)
                {
                    ClashResultGroup group = new ClashResultGroup { DisplayName = bucket.Label };
                    bool attached = false;
                    try
                    {
                        if (!CopyResults(group.Children, bucket.Items, totalResults, progress, ref copied))
                        {
                            return false;
                        }

                        // A child group becomes read-only when attached to the replacement test.
                        children.Add(group);
                        attached = true;
                    }
                    finally
                    {
                        if (!attached)
                        {
                            group.Dispose();
                        }
                    }
                }

                if (!CopyResults(children, plan.LooseItems, totalResults, progress, ref copied) || !progress.Update(1.0))
                {
                    return false;
                }

                int index = clashData.Tests.IndexOf(test);
                if (index < 0)
                {
                    throw new InvalidOperationException($"Не удалось найти проверку коллизий «{test.DisplayName}».");
                }

                using (Transaction transaction = document.IsActiveTransaction ? null : document.BeginTransaction(test.DisplayName))
                {
                    try
                    {
                        clashData.TestsReplaceWithCopy(index, replacement);
                    }
                    finally
                    {
                        transaction?.Commit();
                    }
                }

                return true;
            }
        }


        private static bool CopyResults(
            SavedItemCollection children, List<ClashResult> results, int total, Progress progress, ref int copied)
        {
            foreach (ClashResult item in results)
            {
                AddChild(children, item.CreateCopy());
                copied++;
                if (copied % ProgressBatchSize == 0 && copied < total)
                {
                    double fraction = KeyReadingFraction + (1.0 - KeyReadingFraction) * copied / total;
                    if (!progress.Update(fraction))
                    {
                        return false;
                    }
                }
            }

            return true;
        }


        internal static void AddChild(SavedItemCollection children, SavedItem item)
        {
            try
            {
                children.Add(item);
            }
            catch
            {
                item.Dispose();
                throw;
            }
        }


        // The key sources of one test as the planner gets them: nothing more is read once the user cancels, and a
        // key that cannot be read leaves its result unclassified instead of stopping the grouping.
        private sealed class ProgressKeys
        {
            private readonly Progress progress;
            private readonly int total;
            private int read;


            public ProgressKeys(Progress progress, int total)
            {
                this.progress = progress;
                this.total = total;
            }


            public bool Canceled { get; private set; }
            public int ReadFailures { get; private set; }
            public string FirstReadError { get; private set; }


            public ClashGroupingKeySource<ClashResult> Guard(ClashGroupingKeySource<ClashResult> source)
            {
                return new ClashGroupingKeySource<ClashResult>(
                    result =>
                    {
                        Canceled = Canceled || progress.IsCanceled;
                        if (Canceled)
                        {
                            return null;
                        }

                        try
                        {
                            return source.KeyOf(result);
                        }
                        catch (Exception ex)
                        {
                            ReadFailures++;
                            FirstReadError = FirstReadError ?? $"{ex.GetType().Name}: {ex.Message}";
                            return null;
                        }
                        finally
                        {
                            read++;
                            if (read % ProgressBatchSize == 0)
                            {
                                progress.Update(KeyReadingFraction * Math.Min(1.0, (double)read / total));
                            }
                        }
                    },
                    source.UnclassifiedLabel);
            }
        }
    }
}
