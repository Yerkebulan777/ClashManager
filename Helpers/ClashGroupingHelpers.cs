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
        public TimeSpan Elapsed { get; set; }
    }


    // Groups the results of clash tests in the document.
    internal static class ClashGroupingHelpers
    {
        // Keys are read in batches of this many results between the updates of the progress bar.
        private const int ProgressBatchSize = 32;


        public static ClashGroupingResult Group(
            Document document,
            DocumentClashTests clashData,
            IList<ClashTest> tests,
            GroupingMode first,
            GroupingMode second,
            IReadOnlyList<ItemFileModel> models)
        {
            if (first == GroupingMode.None)
            {
                throw new ArgumentException("The first level of grouping is required.", nameof(first));
            }

            return Run(document, clashData, tests, first, second, models);
        }


        public static ClashGroupingResult Ungroup(Document document, DocumentClashTests clashData, IList<ClashTest> tests)
        {
            return Run(document, clashData, tests, GroupingMode.None, GroupingMode.None, null);
        }


        private static ClashGroupingResult Run(
            Document document,
            DocumentClashTests clashData,
            IList<ClashTest> tests,
            GroupingMode first,
            GroupingMode second,
            IReadOnlyList<ItemFileModel> models)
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

            Progress progress = null;
            try
            {
                progress = NavisApplication.BeginProgress("Группировка коллизий", "Чтение результатов...");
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
                if (progress != null)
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


        // Returns false when the user canceled before the test was touched.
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
            bool hasGroups = test.Children.Any(child => child is GroupItem);

            // Copies of the results: the originals are disposed together with the test once it is replaced.
            List<ClashResultGroup> groups = new List<ClashResultGroup>();
            List<ClashResult> loose = new List<ClashResult>();
            try
            {
                ProgressKeys keys = new ProgressKeys(progress, results.Count * (second == GroupingMode.None ? 1 : 2));
                ClashGroupingKeyReader reader = new ClashGroupingKeyReader(document, models);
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
                    + $"{plan.Groups.Count} group(s), {plan.LooseItems.Count} outside";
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

                // Nothing to group leaves the test as it is.
                if (plan.Groups.Count == 0 && !hasGroups)
                {
                    return true;
                }

                foreach (ClashGroupingBucket<ClashResult> bucket in plan.Groups)
                {
                    ClashResultGroup group = new ClashResultGroup { DisplayName = bucket.Label };
                    foreach (ClashResult item in bucket.Items)
                    {
                        group.Children.Add((ClashResult)item.CreateCopy());
                    }

                    groups.Add(group);
                }

                loose.AddRange(plan.LooseItems.Select(item => (ClashResult)item.CreateCopy()));

                if (!Apply(document, clashData, test, groups, loose, progress))
                {
                    return false;
                }

                result.TestCount++;
                result.ResultCount += results.Count;
                result.GroupCount += groups.Count;
                result.LooseCount += loose.Count;
                return true;
            }
            finally
            {
                foreach (ClashResultGroup group in groups)
                {
                    group.Dispose();
                }

                foreach (ClashResult copy in loose)
                {
                    copy.Dispose();
                }
            }
        }


        // Replaces the test by a copy without results and fills it with the groups, then the results outside them.
        // Returns false when the user canceled; the test is then put back as it was.
        private static bool Apply(
            Document document,
            DocumentClashTests clashData,
            ClashTest test,
            List<ClashResultGroup> groups,
            List<ClashResult> loose,
            Progress progress)
        {
            int index = clashData.Tests.IndexOf(test);
            if (index < 0)
            {
                throw new InvalidOperationException($"Не удалось найти проверку коллизий «{test.DisplayName}».");
            }

            bool completed = false;
            bool replaced = false;
            using (Transaction transaction = document.IsActiveTransaction ? null : document.BeginTransaction(test.DisplayName))
            using (ClashTest backup = (ClashTest)test.CreateCopy())
            using (ClashTest empty = (ClashTest)test.CreateCopyWithoutChildren())
            {
                try
                {
                    // Replacing disposes the test with its results, hence the copies made beforehand.
                    clashData.TestsReplaceWithCopy(index, empty);
                    replaced = true;

                    GroupItem target = (GroupItem)clashData.Tests[index];
                    foreach (ClashResultGroup group in groups)
                    {
                        if (progress.IsCanceled)
                        {
                            return false;
                        }

                        clashData.TestsAddCopy(target, group);
                    }

                    foreach (ClashResult copy in loose)
                    {
                        if (progress.IsCanceled)
                        {
                            return false;
                        }

                        clashData.TestsAddCopy(target, copy);
                    }

                    completed = true;
                    return true;
                }
                finally
                {
                    if (!completed && replaced)
                    {
                        clashData.TestsReplaceWithCopy(index, backup);
                    }

                    transaction?.Commit();
                }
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
                                progress.Update(Math.Min(1.0, (double)read / total));
                            }
                        }
                    },
                    source.UnclassifiedLabel);
            }
        }
    }
}
