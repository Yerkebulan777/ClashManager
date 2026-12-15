using ClashManager.Helpers;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace ClashManager.Tests
{
    public sealed class ClashSyncPlannerTests
    {
        private const string Pair = "M vs Architecture";


        private sealed class FakeTest
        {
            public FakeTest(string name, bool hasResults = false, bool isComplete = false)
            {
                Name = name;
                HasResults = hasResults;
                IsComplete = isComplete;
            }

            public string Name { get; }
            public bool HasResults { get; }
            public bool IsComplete { get; }
        }


        private sealed class FakeSpec
        {
            public string Key { get; set; }
            public bool AllTargets { get; set; }
        }


        private static ClashSyncPlan<FakeTest, FakeSpec> Plan(
            List<FakeTest> existing,
            List<PlannedClashGroup<FakeSpec>> groups,
            bool skipComplete = true,
            bool existingMatchesPlan = true,
            Func<FakeTest, bool> hasResults = null)
        {
            ClashSyncPlanner<FakeTest, FakeSpec> planner = new ClashSyncPlanner<FakeTest, FakeSpec>(
                existing,
                test => test.Name,
                hasResults ?? (test => test.HasResults),
                test => test.IsComplete,
                (test, spec) => existingMatchesPlan);

            return planner.Plan(groups, skipComplete);
        }


        private static PlannedClashGroup<FakeSpec> Group(string key, bool hasOverlappingTargets = true, int prunedTargetCount = 0)
        {
            return new PlannedClashGroup<FakeSpec>
            {
                Key = key,
                HasOverlappingTargets = hasOverlappingTargets,
                PrunedTargetCount = prunedTargetCount,
                OverlappingSpec = new FakeSpec { Key = key, AllTargets = false },
                AllTargetsSpec = new FakeSpec { Key = key, AllTargets = true }
            };
        }


        [Fact]
        public void NothingExistingAndNothingPlanned_GivesAnEmptyPlan()
        {
            ClashSyncPlan<FakeTest, FakeSpec> plan = Plan(new List<FakeTest>(), new List<PlannedClashGroup<FakeSpec>>());

            Assert.Empty(plan.Operations);
            Assert.Empty(plan.ObsoleteTests);
            Assert.Equal(0, plan.SkippedNonOverlappingTests);
            Assert.Equal(0, plan.PrunedTargetPairs);
        }


        [Fact]
        public void PlannedPairWithoutTest_IsAdded()
        {
            ClashSyncPlan<FakeTest, FakeSpec> plan = Plan(
                new List<FakeTest>(),
                new List<PlannedClashGroup<FakeSpec>> { Group(Pair) });

            ClashSyncOperation<FakeTest, FakeSpec> operation = Assert.Single(plan.Operations);
            Assert.Equal(ClashSyncAction.Add, operation.Action);
            Assert.Null(operation.ExistingTest);
            Assert.False(operation.NeedsRename);
            Assert.Equal(Pair, operation.Spec.Key);
            Assert.Empty(plan.ObsoleteTests);
        }


        [Fact]
        public void MatchingTestWithStaleResults_IsRerun()
        {
            FakeTest existing = new FakeTest(Pair, hasResults: true);
            ClashSyncPlan<FakeTest, FakeSpec> plan = Plan(
                new List<FakeTest> { existing },
                new List<PlannedClashGroup<FakeSpec>> { Group(Pair) });

            ClashSyncOperation<FakeTest, FakeSpec> operation = Assert.Single(plan.Operations);
            Assert.Equal(ClashSyncAction.Rerun, operation.Action);
            Assert.Same(existing, operation.ExistingTest);
            Assert.False(operation.NeedsRename);
            Assert.Empty(plan.ObsoleteTests);
        }


        [Theory]
        [InlineData(true, true)]
        [InlineData(false, false)]
        public void CompleteMatchingTest_IsSkippedOnlyWhenRequested(bool skipComplete, bool expectSkip)
        {
            FakeTest existing = new FakeTest(Pair, hasResults: true, isComplete: true);
            ClashSyncPlan<FakeTest, FakeSpec> plan = Plan(
                new List<FakeTest> { existing },
                new List<PlannedClashGroup<FakeSpec>> { Group(Pair) },
                skipComplete);

            ClashSyncOperation<FakeTest, FakeSpec> operation = Assert.Single(plan.Operations);
            Assert.Equal(expectSkip ? ClashSyncAction.SkipUpToDate : ClashSyncAction.Rerun, operation.Action);
            Assert.Same(existing, operation.ExistingTest);
        }


        [Fact]
        public void TestWhoseSettingsDifferFromThePlan_IsUpdated()
        {
            FakeTest existing = new FakeTest(Pair, hasResults: true, isComplete: true);
            ClashSyncPlan<FakeTest, FakeSpec> plan = Plan(
                new List<FakeTest> { existing },
                new List<PlannedClashGroup<FakeSpec>> { Group(Pair) },
                skipComplete: true,
                existingMatchesPlan: false);

            ClashSyncOperation<FakeTest, FakeSpec> operation = Assert.Single(plan.Operations);
            Assert.Equal(ClashSyncAction.Update, operation.Action);
            Assert.Same(existing, operation.ExistingTest);
        }


        [Theory]
        [InlineData(Pair, Discipline.Architecture, "M / Архитектура")]
        [InlineData("M / Системы связи (СС)", Discipline.CommunicationSystems, "M / Системы связи")]
        [InlineData("M / Отопление и вентиляция (ОВ)", Discipline.HeatingVentilation, "M / Отопление и вентиляция")]
        [InlineData("M / Водоснабжение и канализация (ВК)", Discipline.PlumbingSystems, "M / Водоснабжение и канализация")]
        [InlineData("M / Отопление, вентиляция и кондиционирование (ОВиК)", Discipline.HVACSystems, "M / Отопление, вентиляция и кондиционирование")]
        [InlineData("M / Пожарная сигнализация (ПС)", Discipline.FireAlarmSystems, "M / Пожарная сигнализация")]
        public void FormerName_IsRenamedInPlace(string formerName, Discipline discipline, string expectedName)
        {
            FakeTest existing = new FakeTest(formerName, hasResults: true, isComplete: true);
            string localizedName = ClashTestOptimizationHelper.GetManagedTestName("M", discipline);
            ClashSyncPlan<FakeTest, FakeSpec> plan = Plan(
                new List<FakeTest> { existing },
                new List<PlannedClashGroup<FakeSpec>> { Group(localizedName, hasOverlappingTargets: false) });

            ClashSyncOperation<FakeTest, FakeSpec> operation = Assert.Single(plan.Operations);
            Assert.Equal(ClashSyncAction.SkipUpToDate, operation.Action);
            Assert.Same(existing, operation.ExistingTest);
            Assert.True(operation.NeedsRename);
            Assert.True(operation.Spec.AllTargets);
            Assert.Equal(expectedName, operation.Spec.Key);
            Assert.Empty(plan.ObsoleteTests);
        }


        [Fact]
        public void LegacyPrefixedName_IsRenamed()
        {
            FakeTest existing = new FakeTest("[CM] " + Pair, hasResults: true);
            ClashSyncPlan<FakeTest, FakeSpec> plan = Plan(
                new List<FakeTest> { existing },
                new List<PlannedClashGroup<FakeSpec>> { Group(Pair) });

            ClashSyncOperation<FakeTest, FakeSpec> operation = Assert.Single(plan.Operations);
            Assert.Equal(ClashSyncAction.Rerun, operation.Action);
            Assert.Same(existing, operation.ExistingTest);
            Assert.True(operation.NeedsRename);
            Assert.Empty(plan.ObsoleteTests);
        }


        [Theory]
        [InlineData(true, false, 1, 0)]
        [InlineData(false, false, 0, 1)]
        [InlineData(false, true, 0, 1)]
        [InlineData(true, true, 0, 1)]
        public void DuplicateTestsForOnePair_KeepOneAndRemoveTheOther(
            bool firstIsLegacy,
            bool secondIsLegacy,
            int expectedKeptIndex,
            int expectedRemovedIndex)
        {
            List<FakeTest> existing = new List<FakeTest>
            {
                new FakeTest((firstIsLegacy ? "[CM] " : string.Empty) + Pair),
                new FakeTest((secondIsLegacy ? "[CM] " : string.Empty) + Pair)
            };
            ClashSyncPlan<FakeTest, FakeSpec> plan = Plan(
                existing,
                new List<PlannedClashGroup<FakeSpec>> { Group(Pair) });

            Assert.Same(existing[expectedKeptIndex], Assert.Single(plan.Operations).ExistingTest);
            Assert.Same(existing[expectedRemovedIndex], Assert.Single(plan.ObsoleteTests));
        }


        [Fact]
        public void DuplicatesOfAnUnplannedPair_AreBothRemoved()
        {
            List<FakeTest> existing = new List<FakeTest> { new FakeTest("[CM] " + Pair), new FakeTest(Pair) };
            ClashSyncPlan<FakeTest, FakeSpec> plan = Plan(existing, new List<PlannedClashGroup<FakeSpec>>());

            Assert.Empty(plan.Operations);
            Assert.Equal(existing, plan.ObsoleteTests);
        }


        [Fact]
        public void UserAuthoredTest_IsLeftAlone()
        {
            ClashSyncPlan<FakeTest, FakeSpec> plan = Plan(
                new List<FakeTest> { new FakeTest("Custom Check") },
                new List<PlannedClashGroup<FakeSpec>>());

            Assert.Empty(plan.Operations);
            Assert.Empty(plan.ObsoleteTests);
        }


        [Fact]
        public void ManagedTestOfAPairThatIsNoLongerPlanned_IsRemoved()
        {
            FakeTest stale = new FakeTest(Pair, hasResults: true);
            ClashSyncPlan<FakeTest, FakeSpec> plan = Plan(
                new List<FakeTest> { stale },
                new List<PlannedClashGroup<FakeSpec>> { Group("M vs StructuralDesign") });

            Assert.Equal(ClashSyncAction.Add, Assert.Single(plan.Operations).Action);
            Assert.Same(stale, Assert.Single(plan.ObsoleteTests));
        }


        [Fact]
        public void NonOverlappingPairWithoutTest_IsSkippedAndItsPrunedPairsCounted()
        {
            ClashSyncPlan<FakeTest, FakeSpec> plan = Plan(
                new List<FakeTest>(),
                new List<PlannedClashGroup<FakeSpec>> { Group(Pair, hasOverlappingTargets: false, prunedTargetCount: 3) });

            Assert.Empty(plan.Operations);
            Assert.Equal(1, plan.SkippedNonOverlappingTests);
            Assert.Equal(3, plan.PrunedTargetPairs);
        }


        [Fact]
        public void NonOverlappingPairOfTestWithResults_KeepsEveryTarget()
        {
            FakeTest existing = new FakeTest(Pair, hasResults: true);
            ClashSyncPlan<FakeTest, FakeSpec> plan = Plan(
                new List<FakeTest> { existing },
                new List<PlannedClashGroup<FakeSpec>> { Group(Pair, hasOverlappingTargets: false, prunedTargetCount: 2) });

            ClashSyncOperation<FakeTest, FakeSpec> operation = Assert.Single(plan.Operations);
            Assert.Same(existing, operation.ExistingTest);
            Assert.True(operation.Spec.AllTargets);
            Assert.Equal(0, plan.SkippedNonOverlappingTests);
            Assert.Equal(0, plan.PrunedTargetPairs);
            Assert.Empty(plan.ObsoleteTests);
        }


        [Fact]
        public void NonOverlappingPairOfTestWithoutResults_RemovesThatTest()
        {
            FakeTest existing = new FakeTest(Pair);
            ClashSyncPlan<FakeTest, FakeSpec> plan = Plan(
                new List<FakeTest> { existing },
                new List<PlannedClashGroup<FakeSpec>> { Group(Pair, hasOverlappingTargets: false, prunedTargetCount: 1) });

            Assert.Empty(plan.Operations);
            Assert.Same(existing, Assert.Single(plan.ObsoleteTests));
            Assert.Equal(1, plan.SkippedNonOverlappingTests);
            Assert.Equal(1, plan.PrunedTargetPairs);
        }


        [Fact]
        public void OverlappingPair_UsesOverlappingTargetsAndCountsPrunedPairs()
        {
            FakeTest existing = new FakeTest(Pair, hasResults: true);
            ClashSyncPlan<FakeTest, FakeSpec> plan = Plan(
                new List<FakeTest> { existing },
                new List<PlannedClashGroup<FakeSpec>> { Group(Pair, hasOverlappingTargets: true, prunedTargetCount: 2) });

            Assert.False(Assert.Single(plan.Operations).Spec.AllTargets);
            Assert.Equal(0, plan.SkippedNonOverlappingTests);
            Assert.Equal(2, plan.PrunedTargetPairs);
        }


        [Fact]
        public void ResultPresence_IsReadOnlyForNonOverlappingPairs()
        {
            List<string> asked = new List<string>();
            List<FakeTest> existing = new List<FakeTest> { new FakeTest(Pair), new FakeTest("M vs StructuralDesign") };

            Plan(
                existing,
                new List<PlannedClashGroup<FakeSpec>>
                {
                    Group(Pair, hasOverlappingTargets: true, prunedTargetCount: 1),
                    Group("M vs StructuralDesign", hasOverlappingTargets: false)
                },
                hasResults: test =>
                {
                    asked.Add(test.Name);
                    return false;
                });

            Assert.Equal(new[] { "M vs StructuralDesign" }, asked);
        }


        [Fact]
        public void Operations_FollowThePlannedPairOrder()
        {
            ClashSyncPlan<FakeTest, FakeSpec> plan = Plan(
                new List<FakeTest>(),
                new List<PlannedClashGroup<FakeSpec>>
                {
                    Group("M vs StructuralDesign"),
                    Group(Pair),
                    Group("M vs HeatingVentilation")
                });

            Assert.Equal(
                new[] { "M vs StructuralDesign", Pair, "M vs HeatingVentilation" },
                plan.Operations.Select(operation => operation.Spec.Key).ToArray());
        }


        [Theory]
        [InlineData(Discipline.Architecture, Discipline.Architecture, 1.0, 100.0)]
        [InlineData(Discipline.Architecture, Discipline.Architecture, 0.5, 50.0)]
        [InlineData(Discipline.Architecture, Discipline.StructuralDesign, 1.0, 50.0)]
        [InlineData(Discipline.StructuralDesign, Discipline.Architecture, 1.0, 50.0)]
        [InlineData(Discipline.HeatingVentilation, Discipline.HVACSystems, 2.0, 100.0)]
        public void PlannedTolerance_IsStandardForArchitecturePairsAndCriticalOtherwise(
            Discipline source,
            Discipline target,
            double millimetersToDocument,
            double expected)
        {
            Assert.Equal(expected, ClashSyncRules.GetPlannedTolerance(source, target, millimetersToDocument));
        }
    }
}
