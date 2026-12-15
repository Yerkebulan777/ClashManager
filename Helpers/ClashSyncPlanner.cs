using ClashManager.Models;
using System;
using System.Collections.Generic;

namespace ClashManager.Helpers
{
    internal enum ClashSyncAction
    {
        Add,
        Update,
        Rerun,
        SkipUpToDate
    }


    // One planned (source model, discipline) pair with both candidate target sets.
    internal sealed class PlannedClashGroup<TSpec>
    {
        // Also the display name of the planned test.
        public string Key { get; set; }
        public bool HasOverlappingTargets { get; set; }
        public int PrunedTargetCount { get; set; }
        public TSpec OverlappingSpec { get; set; }
        public TSpec AllTargetsSpec { get; set; }
    }


    internal sealed class ClashSyncOperation<TTest, TSpec>
    {
        public ClashSyncOperation(ClashSyncAction action, TTest existingTest, TSpec spec, bool needsRename)
        {
            Action = action;
            ExistingTest = existingTest;
            Spec = spec;
            NeedsRename = needsRename;
        }

        public ClashSyncAction Action { get; }
        // default(TTest) when Action is Add.
        public TTest ExistingTest { get; }
        public TSpec Spec { get; }
        public bool NeedsRename { get; }
    }


    internal sealed class ClashSyncPlan<TTest, TSpec>
    {
        public ClashSyncPlan(
            List<ClashSyncOperation<TTest, TSpec>> operations,
            List<TTest> obsoleteTests,
            int skippedNonOverlappingTests,
            int prunedTargetPairs)
        {
            Operations = operations;
            ObsoleteTests = obsoleteTests;
            SkippedNonOverlappingTests = skippedNonOverlappingTests;
            PrunedTargetPairs = prunedTargetPairs;
        }

        // In planned-group order.
        public List<ClashSyncOperation<TTest, TSpec>> Operations { get; }
        // Managed tests to remove once the operations are applied.
        public List<TTest> ObsoleteTests { get; }
        public int SkippedNonOverlappingTests { get; }
        public int PrunedTargetPairs { get; }
    }


    internal static class ClashSyncRules
    {
        public const double CriticalToleranceMm = 50;
        public const double StandardToleranceMm = 100;


        public static double GetPlannedTolerance(
            Discipline sourceDiscipline,
            Discipline targetDiscipline,
            double millimetersToDocument)
        {
            double toleranceMm = sourceDiscipline == Discipline.Architecture
                && targetDiscipline == Discipline.Architecture
                ? StandardToleranceMm
                : CriticalToleranceMm;
            return toleranceMm * millimetersToDocument;
        }
    }


    // Decides which clash tests to add, rename, update, rerun, skip, and remove.
    // Pure: the document is read only through the accessors given at construction.
    internal sealed class ClashSyncPlanner<TTest, TSpec>
    {
        private readonly IReadOnlyList<TTest> existingTests;
        private readonly Func<TTest, string> displayNameOf;
        private readonly Func<TTest, bool> hasResults;
        private readonly Func<TTest, bool> isComplete;
        private readonly Func<TTest, TSpec, bool> matchesPlannedSettings;


        public ClashSyncPlanner(
            IReadOnlyList<TTest> existingTests,
            Func<TTest, string> displayNameOf,
            Func<TTest, bool> hasResults,
            Func<TTest, bool> isComplete,
            Func<TTest, TSpec, bool> matchesPlannedSettings)
        {
            this.existingTests = existingTests;
            this.displayNameOf = displayNameOf;
            this.hasResults = hasResults;
            this.isComplete = isComplete;
            this.matchesPlannedSettings = matchesPlannedSettings;
        }


        public ClashSyncPlan<TTest, TSpec> Plan(IReadOnlyList<PlannedClashGroup<TSpec>> groups, bool skipComplete)
        {
            // Only managed tests take part: a test without a managed key is user-authored and is left alone.
            Dictionary<string, TTest> existingByKey = new Dictionary<string, TTest>(StringComparer.Ordinal);
            Dictionary<string, int> existingNamePriority = new Dictionary<string, int>(StringComparer.Ordinal);
            List<TTest> obsoleteTests = new List<TTest>();

            for (int i = 0; i < existingTests.Count; i++)
            {
                TTest existing = existingTests[i];
                if (!ClashTestOptimizationHelper.TryExtractManagedTestKey(displayNameOf(existing), out string existingKey, out bool isLegacy))
                {
                    continue;
                }

                string identity = ClashTestOptimizationHelper.GetManagedTestIdentity(existingKey);
                int namePriority = isLegacy ? 0 : (existingKey == identity ? 1 : 2);
                if (!existingByKey.TryGetValue(identity, out TTest currentExisting))
                {
                    existingByKey.Add(identity, existing);
                    existingNamePriority[identity] = namePriority;
                }
                else if (namePriority > existingNamePriority[identity])
                {
                    obsoleteTests.Add(currentExisting);
                    existingByKey[identity] = existing;
                    existingNamePriority[identity] = namePriority;
                }
                else
                {
                    obsoleteTests.Add(existing);
                }
            }

            List<ClashSyncOperation<TTest, TSpec>> operations = new List<ClashSyncOperation<TTest, TSpec>>(groups.Count);
            HashSet<string> activeKeys = new HashSet<string>(StringComparer.Ordinal);
            int skippedNonOverlappingTests = 0;
            int prunedTargetPairs = 0;

            for (int i = 0; i < groups.Count; i++)
            {
                PlannedClashGroup<TSpec> group = groups[i];
                string identity = ClashTestOptimizationHelper.GetManagedTestIdentity(group.Key);

                TSpec spec;
                if (group.HasOverlappingTargets)
                {
                    spec = group.OverlappingSpec;
                    prunedTargetPairs += group.PrunedTargetCount;
                }
                else if (existingByKey.TryGetValue(identity, out TTest existingWithResults) && hasResults(existingWithResults))
                {
                    // No model pair overlaps, but the test already holds results: keep every target.
                    spec = group.AllTargetsSpec;
                }
                else
                {
                    skippedNonOverlappingTests++;
                    prunedTargetPairs += group.PrunedTargetCount;
                    continue;
                }

                activeKeys.Add(identity);
                if (!existingByKey.TryGetValue(identity, out TTest existing))
                {
                    operations.Add(new ClashSyncOperation<TTest, TSpec>(ClashSyncAction.Add, default(TTest), spec, false));
                    continue;
                }

                ClashSyncAction action;
                if (!matchesPlannedSettings(existing, spec))
                {
                    action = ClashSyncAction.Update;
                }
                else if (skipComplete && isComplete(existing))
                {
                    action = ClashSyncAction.SkipUpToDate;
                }
                else
                {
                    action = ClashSyncAction.Rerun;
                }

                bool needsRename = !string.Equals(displayNameOf(existing), group.Key, StringComparison.Ordinal);
                operations.Add(new ClashSyncOperation<TTest, TSpec>(action, existing, spec, needsRename));
            }

            foreach (KeyValuePair<string, TTest> pair in existingByKey)
            {
                if (!activeKeys.Contains(pair.Key))
                {
                    obsoleteTests.Add(pair.Value);
                }
            }

            return new ClashSyncPlan<TTest, TSpec>(operations, obsoleteTests, skippedNonOverlappingTests, prunedTargetPairs);
        }
    }
}
