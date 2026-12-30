using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using GroupItem = Autodesk.Navisworks.Api.GroupItem;

namespace ClashManager.Helpers
{
    // Outcome of grouping, or ungrouping, the results of a few clash tests.
    internal sealed class ClashGroupingResult
    {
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
            ClashGroupingResult result = new ClashGroupingResult();

            List<ClashTest> liveTests = tests.Where(test => !test.IsDisposed).ToList();
            if (liveTests.Count == 0)
            {
                return result;
            }

            // One pair of readers for all tests: the same elements clash in several of them.
            ClashGroupingKeyReader reader = new ClashGroupingKeyReader(document, models);
            var snapshots = new ClashDuctInsulationDeduplicatorHelper.SnapshotReader(document);
            for (int i = 0; i < liveTests.Count; i++)
            {
                ClashTest test = liveTests[i];
                bool completed = false;
                progress.BeginSubOperation(1.0 / (liveTests.Count - i), $"Проверка {i + 1} из {liveTests.Count}: {test.DisplayName}");
                try
                {
                    if (progress.Update(0.0))
                    {
                        completed = GroupTest(document, clashData, test, reader, snapshots, progress, result);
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

            stopwatch.Stop();
            result.Elapsed = stopwatch.Elapsed;
            LogManager.Info(
                nameof(ClashGroupingHelpers),
                $"Grouped {result.ResultCount} result(s) of {result.TestCount} test(s): "
                + $"{result.GroupCount} group(s), {result.LooseCount} outside in {result.Elapsed.TotalSeconds:F2}s"
                + (result.WasCanceled ? " [CANCELED]." : "."));

            return result;
        }


        // Returns false when the user cancels before the grouped test is written.
        private static bool GroupTest(
            Document document,
            DocumentClashTests clashData,
            ClashTest test,
            ClashGroupingKeyReader reader,
            ClashDuctInsulationDeduplicatorHelper.SnapshotReader snapshots,
            Progress progress,
            ClashGroupingResult result)
        {
            Stopwatch step = Stopwatch.StartNew();
            List<ClashResult> results = ClashDetectHelpers.EnumerateClashResults(test)
                .Where(item => !item.IsDisposed)
                .ToList();
            results = ClashDuctInsulationDeduplicatorHelper.FilterOutDuplicates(results, snapshots, out int removedDuplicates, progress);
            long duplicatesMs = step.ElapsedMilliseconds;
            if (progress.IsCanceled)
            {
                return false;
            }

            bool hasGroups = test.Children.Any(child => child is GroupItem);

            ProgressKeys keys = new ProgressKeys(progress, results.Count * 2);
            reader.BeginTest();
            step.Restart();
            ClashGroupingPlan<ClashResult> plan = ClashGroupingPlanner.Plan(
                results,
                keys.Guard(reader.StoreyKeys()),
                keys.Guard(reader.DisciplineKeys()));
            long keysMs = step.ElapsedMilliseconds;
            bool canceled = keys.Canceled || progress.IsCanceled;
            string storeys = reader.DescribeStoreyDecisions();
            StringBuilder log = new StringBuilder(256);
            log.Append($"Grouping plan '{test.DisplayName}': {results.Count} result(s), ")
                .Append($"{plan.Groups.Count} group(s), {plan.LooseItems.Count} outside");
            if (removedDuplicates > 0)
            {
                log.Append($", {removedDuplicates} inner duct duplicate(s) removed");
            }

            log.Append($" | duplicates {duplicatesMs} ms, keys {keysMs} ms");
            if (plan.Groups.Count > 0)
            {
                log.Append(" | group examples: ");
                int exampleCount = Math.Min(3, plan.Groups.Count);
                for (int i = 0; i < exampleCount; i++)
                {
                    if (i > 0)
                    {
                        log.Append(", ");
                    }

                    log.Append($"{plan.Groups[i].Label}={plan.Groups[i].Items.Count}");
                }
            }

            if (storeys.Length > 0)
            {
                log.Append($" | level lookups: {storeys}");
            }

            if (keys.ReadFailures > 0)
            {
                log.Append($" | {keys.ReadFailures} key read failure(s), first: {keys.FirstReadError}");
            }

            if (canceled)
            {
                log.Append(" [CANCELED]");
            }

            log.Replace('\r', ' ').Replace('\n', ' ');
            LogManager.Info(nameof(ClashGroupingHelpers), log.ToString());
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
            string testName = test.DisplayName;
            Stopwatch step = Stopwatch.StartNew();
            using (ClashTest replacement = (ClashTest)test.CreateCopyWithoutChildren())
            {
                SavedItemCollection children = replacement.Children;
                int copied = 0;
                var carried = new HashSet<Guid>();
                foreach (ClashGroupingBucket<ClashResult> bucket in plan.Groups)
                {
                    ClashResultGroup group = new ClashResultGroup { DisplayName = bucket.Label };
                    bool attached = false;
                    try
                    {
                        foreach (ClashResult item in bucket.Items)
                        {
                            CarryGroupComments(group, item, carried);
                        }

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

                if (!CopyResults(children, plan.LooseItems, totalResults, progress, ref copied, carried)
                    || !progress.Update(1.0))
                {
                    return false;
                }

                long copyMs = step.ElapsedMilliseconds;
                step.Restart();
                int index = clashData.RootTests().IndexOf(test);
                if (index < 0)
                {
                    throw new InvalidOperationException($"Не удалось найти проверку коллизий «{test.DisplayName}».");
                }

                using (Transaction transaction = document.IsActiveTransaction ? null : document.BeginTransaction(test.DisplayName))
                {
                    try
                    {
                        clashData.ReplaceRootTestWithCopy(index, replacement);
                    }
                    finally
                    {
                        transaction?.Commit();
                    }
                }

                LogManager.Info(nameof(ClashGroupingHelpers), $"Replaced '{testName}': copy {copyMs} ms, replace {step.ElapsedMilliseconds} ms.");
                return true;
            }
        }


        private static bool CopyResults(
            SavedItemCollection children, List<ClashResult> results, int total, Progress progress, ref int copied,
            HashSet<Guid> carryToEach = null)
        {
            foreach (ClashResult item in results)
            {
                SavedItem copy = item.CreateCopy();
                // A result that leaves its group for the root takes the group's comments with it.
                if (carryToEach != null)
                {
                    CarryGroupComments(copy, item, carryToEach);
                }

                AddChild(children, copy);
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


        // Regrouping builds new groups: the comments of an old group move to where its first result goes.
        private static void CarryGroupComments(SavedItem target, ClashResult source, HashSet<Guid> carried)
        {
            using (GroupItem parent = source.Parent)
            {
                if (parent is ClashResultGroup old && carried.Add(old.Guid))
                {
                    CopyComments(old, target);
                }
            }
        }


        // Comments carry over as copies.
        internal static void CopyComments(SavedItem source, SavedItem target)
        {
            foreach (Comment comment in source.Comments)
            {
                target.Comments.Add(new Comment(comment));
            }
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
