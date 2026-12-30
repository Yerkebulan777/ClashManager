using ClashManager.Helpers;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace ClashManager.Tests
{
    public sealed class ClashOptimizationTests
    {
        private sealed class FakeModel
        {
            public FakeModel(string name, Discipline discipline, Bounds3D bounds)
            {
                Name = name;
                Discipline = discipline;
                Bounds = bounds;
            }

            public string Name { get; }
            public Discipline Discipline { get; }
            public Bounds3D Bounds { get; }
        }

        [Fact]
        public void Bounds3D_Intersects_HandlesOverlapTouchDisjointMarginEmptyAndUnknown()
        {
            Bounds3D boxA = Bounds3D.FromMinMax(10, 20, 30, 0, 10, 0);
            Assert.Equal(Bounds3DKind.Valid, boxA.Kind);
            Assert.Equal(0, boxA.MinX);
            Assert.Equal(10, boxA.MaxX);

            Bounds3D overlapping = Bounds3D.FromMinMax(5, 5, 5, 15, 15, 15);
            Assert.True(boxA.Intersects(overlapping));

            Bounds3D touching = Bounds3D.FromMinMax(10, 0, 0, 20, 10, 10);
            Assert.True(boxA.Intersects(touching));

            Bounds3D separatedByTwo = Bounds3D.FromMinMax(12, 0, 0, 22, 10, 10);
            Assert.False(boxA.Intersects(separatedByTwo));
            Assert.False(boxA.Intersects(separatedByTwo, -5.0));
            Assert.True(boxA.Intersects(separatedByTwo, 2.0));
            Assert.False(boxA.Intersects(separatedByTwo, 1.999));

            Assert.True(boxA.Intersects(separatedByTwo, double.NaN));
            Assert.True(boxA.Intersects(separatedByTwo, double.PositiveInfinity));

            Assert.False(boxA.Intersects(Bounds3D.Empty, 100.0));
            Assert.False(Bounds3D.Empty.Intersects(boxA, 100.0));
            Assert.False(Bounds3D.Empty.Intersects(Bounds3D.Unknown, 100.0));

            Assert.True(boxA.Intersects(Bounds3D.Unknown));
            Assert.True(Bounds3D.Unknown.Intersects(boxA));
            Assert.True(Bounds3D.Unknown.Intersects(Bounds3D.Unknown));

            Bounds3D invalidNaN = Bounds3D.FromMinMax(0, double.NaN, 0, 1, 1, 1);
            Bounds3D invalidInf = Bounds3D.FromMinMax(0, 0, 0, double.PositiveInfinity, 1, 1);
            Assert.Equal(Bounds3DKind.Unknown, invalidNaN.Kind);
            Assert.Equal(Bounds3DKind.Unknown, invalidInf.Kind);
        }

        [Fact]
        public void GetSpatialPruningRule_ReturnsExpectedRulesForAllTestKinds()
        {
            var hard = ClashTestOptimizationHelper.GetSpatialPruningRule(ClashSpatialTestKind.Hard, 0.05, false);
            Assert.True(hard.CanPrune);
            Assert.Equal(ClashTestOptimizationHelper.SpatialIntersectionEpsilon, hard.Margin);

            var hardConservative = ClashTestOptimizationHelper.GetSpatialPruningRule(ClashSpatialTestKind.HardConservative, 0.05, false);
            Assert.True(hardConservative.CanPrune);
            Assert.Equal(ClashTestOptimizationHelper.SpatialIntersectionEpsilon, hardConservative.Margin);

            var clearance = ClashTestOptimizationHelper.GetSpatialPruningRule(ClashSpatialTestKind.Clearance, 0.25, false);
            Assert.True(clearance.CanPrune);
            Assert.Equal(0.25 + ClashTestOptimizationHelper.SpatialIntersectionEpsilon, clearance.Margin, 12);

            var duplicate = ClashTestOptimizationHelper.GetSpatialPruningRule(ClashSpatialTestKind.Duplicate, 0.1, false);
            Assert.True(duplicate.CanPrune);
            Assert.Equal(0.1 + ClashTestOptimizationHelper.SpatialIntersectionEpsilon, duplicate.Margin, 12);

            var clearanceNaN = ClashTestOptimizationHelper.GetSpatialPruningRule(ClashSpatialTestKind.Clearance, double.NaN, false);
            Assert.False(clearanceNaN.CanPrune);

            var clearanceInf = ClashTestOptimizationHelper.GetSpatialPruningRule(ClashSpatialTestKind.Clearance, double.PositiveInfinity, false);
            Assert.False(clearanceInf.CanPrune);

            var custom = ClashTestOptimizationHelper.GetSpatialPruningRule(ClashSpatialTestKind.Custom, 0.05, false);
            Assert.False(custom.CanPrune);

            var simulated = ClashTestOptimizationHelper.GetSpatialPruningRule(ClashSpatialTestKind.Hard, 0.05, true);
            Assert.False(simulated.CanPrune);

            var selfIntersectHard = ClashTestOptimizationHelper.GetSpatialPruningRule(ClashSpatialTestKind.Hard, 0.05, false, true);
            Assert.False(selfIntersectHard.CanPrune);

            var selfIntersectClearance = ClashTestOptimizationHelper.GetSpatialPruningRule(ClashSpatialTestKind.Clearance, 0.25, false, true);
            Assert.False(selfIntersectClearance.CanPrune);

            var negativeClearance = ClashTestOptimizationHelper.GetSpatialPruningRule(ClashSpatialTestKind.Clearance, -0.5, false);
            Assert.True(negativeClearance.CanPrune);
            Assert.Equal(ClashTestOptimizationHelper.SpatialIntersectionEpsilon, negativeClearance.Margin, 12);

            var negativeDuplicate = ClashTestOptimizationHelper.GetSpatialPruningRule(ClashSpatialTestKind.Duplicate, -1.0, false);
            Assert.True(negativeDuplicate.CanPrune);
            Assert.Equal(ClashTestOptimizationHelper.SpatialIntersectionEpsilon, negativeDuplicate.Margin, 12);

            var duplicateNaN = ClashTestOptimizationHelper.GetSpatialPruningRule(ClashSpatialTestKind.Duplicate, double.NaN, false);
            Assert.False(duplicateNaN.CanPrune);

            var duplicateInf = ClashTestOptimizationHelper.GetSpatialPruningRule(ClashSpatialTestKind.Duplicate, double.PositiveInfinity, false);
            Assert.False(duplicateInf.CanPrune);
        }

        [Fact]
        public void PlanModelGroups_WhenAllOverlap_PreservesExactOriginalOrder()
        {
            Bounds3D shared = Bounds3D.FromMinMax(0, 0, 0, 10, 10, 10);
            List<FakeModel> models = new List<FakeModel>
            {
                new FakeModel("M1", Discipline.HeatingVentilation, shared),
                new FakeModel("M2", Discipline.Architecture, shared),
                new FakeModel("M3", Discipline.StructuralDesign, shared),
                new FakeModel("M4", Discipline.Architecture, shared),
                new FakeModel("M5", Discipline.HeatingVentilation, shared)
            };

            List<PlannedModelGroup<FakeModel>> plan = ClashTestOptimizationHelper.PlanModelGroups(
                models,
                m => m.Discipline,
                m => m.Bounds,
                (src, target) => (true, ClashTestOptimizationHelper.SpatialIntersectionEpsilon));

            List<(string Source, Discipline TargetDiscipline, string[] Targets)> expected =
                new List<(string, Discipline, string[])>();
            for (int index = 0; index < models.Count - 1; index++)
            {
                foreach (var group in models.Skip(index + 1).GroupBy(m => m.Discipline).OrderBy(g => g.Key))
                {
                    expected.Add((models[index].Name, group.Key, group.Select(m => m.Name).ToArray()));
                }
            }

            Assert.Equal(0, plan.Sum(g => g.PrunedTargetCount));
            Assert.Equal(0, plan.Count(g => !g.HasOverlappingTargets));
            Assert.Equal(expected.Count, plan.Count);

            for (int i = 0; i < expected.Count; i++)
            {
                Assert.Equal(expected[i].Source, plan[i].Source.Name);
                Assert.Equal(expected[i].TargetDiscipline, plan[i].TargetDiscipline);
                Assert.Equal(expected[i].Targets, plan[i].Targets.Select(t => t.Name).ToArray());
            }
        }

        [Fact]
        public void PlanModelGroups_MultiBuildingScenario_PrunesDisjointBuildings()
        {
            Bounds3D bldg1 = Bounds3D.FromMinMax(0, 0, 0, 50, 50, 30);
            Bounds3D bldg2 = Bounds3D.FromMinMax(200, 0, 0, 250, 50, 30);

            List<FakeModel> models = new List<FakeModel>
            {
                new FakeModel("B1_AR", Discipline.Architecture, bldg1),
                new FakeModel("B1_KR", Discipline.StructuralDesign, bldg1),
                new FakeModel("B2_AR", Discipline.Architecture, bldg2),
                new FakeModel("B2_KR", Discipline.StructuralDesign, bldg2)
            };

            List<PlannedModelGroup<FakeModel>> plan = ClashTestOptimizationHelper.PlanModelGroups(
                models,
                m => m.Discipline,
                m => m.Bounds,
                (src, target) => ClashTestOptimizationHelper.GetSpatialPruningRule(ClashSpatialTestKind.Hard, 0.05, false));

            PlannedModelGroup<FakeModel> b1ArVsAr = plan.Single(g => g.Source.Name == "B1_AR" && g.TargetDiscipline == Discipline.Architecture);
            Assert.False(b1ArVsAr.HasOverlappingTargets);
            Assert.Empty(b1ArVsAr.Targets);
            Assert.Equal(1, b1ArVsAr.PrunedTargetCount);

            PlannedModelGroup<FakeModel> b1ArVsKr = plan.Single(g => g.Source.Name == "B1_AR" && g.TargetDiscipline == Discipline.StructuralDesign);
            Assert.True(b1ArVsKr.HasOverlappingTargets);
            Assert.Single(b1ArVsKr.Targets);
            Assert.Equal("B1_KR", b1ArVsKr.Targets[0].Name);
            Assert.Equal(1, b1ArVsKr.PrunedTargetCount);

            PlannedModelGroup<FakeModel> b1KrVsAr = plan.Single(g => g.Source.Name == "B1_KR" && g.TargetDiscipline == Discipline.Architecture);
            Assert.False(b1KrVsAr.HasOverlappingTargets);

            PlannedModelGroup<FakeModel> b1KrVsKr = plan.Single(g => g.Source.Name == "B1_KR" && g.TargetDiscipline == Discipline.StructuralDesign);
            Assert.False(b1KrVsKr.HasOverlappingTargets);

            PlannedModelGroup<FakeModel> b2ArVsKr = plan.Single(g => g.Source.Name == "B2_AR" && g.TargetDiscipline == Discipline.StructuralDesign);
            Assert.True(b2ArVsKr.HasOverlappingTargets);
            Assert.Single(b2ArVsKr.Targets);
            Assert.Equal("B2_KR", b2ArVsKr.Targets[0].Name);

            Assert.Equal(4, plan.Sum(g => g.PrunedTargetCount));
            Assert.Equal(3, plan.Count(g => !g.HasOverlappingTargets));
        }

        [Fact]
        public void PlanModelGroups_ClearanceMarginAndUnknownOrEmptyBoundsAndNonPrunableRule()
        {
            Bounds3D boxA = Bounds3D.FromMinMax(0, 0, 0, 10, 10, 10);
            Bounds3D nearBox = Bounds3D.FromMinMax(10.4, 0, 0, 20, 10, 10);
            Bounds3D farBox = Bounds3D.FromMinMax(10.6, 0, 0, 20, 10, 10);

            List<FakeModel> models = new List<FakeModel>
            {
                new FakeModel("A", Discipline.Architecture, boxA),
                new FakeModel("Near", Discipline.StructuralDesign, nearBox),
                new FakeModel("Far", Discipline.StructuralDesign, farBox),
                new FakeModel("Unk", Discipline.StructuralDesign, Bounds3D.Unknown),
                new FakeModel("Emp", Discipline.StructuralDesign, Bounds3D.Empty)
            };

            List<PlannedModelGroup<FakeModel>> clearancePlan = ClashTestOptimizationHelper.PlanModelGroups(
                models,
                m => m.Discipline,
                m => m.Bounds,
                (src, target) => ClashTestOptimizationHelper.GetSpatialPruningRule(ClashSpatialTestKind.Clearance, 0.5, false));

            PlannedModelGroup<FakeModel> aToKr = clearancePlan.Single(g => g.Source.Name == "A");
            Assert.Equal(new[] { "Near", "Unk" }, aToKr.Targets.Select(t => t.Name).ToArray());
            Assert.Equal(2, aToKr.PrunedTargetCount);

            List<PlannedModelGroup<FakeModel>> unprunedPlan = ClashTestOptimizationHelper.PlanModelGroups(
                models,
                m => m.Discipline,
                m => m.Bounds,
                (src, target) => ClashTestOptimizationHelper.GetSpatialPruningRule(ClashSpatialTestKind.Custom, 0.05, false));

            PlannedModelGroup<FakeModel> unprunedGroup = unprunedPlan.Single(g => g.Source.Name == "A");
            Assert.Equal(4, unprunedGroup.Targets.Count);
            Assert.Equal(0, unprunedPlan.Sum(g => g.PrunedTargetCount));
            Assert.Equal(0, unprunedPlan.Count(g => !g.HasOverlappingTargets));
        }

        [Fact]
        public void PlanModelGroups_HandlesLessThanTwoModels()
        {
            List<PlannedModelGroup<FakeModel>> emptyPlan = ClashTestOptimizationHelper.PlanModelGroups(
                Array.Empty<FakeModel>(),
                m => m.Discipline,
                m => m.Bounds,
                (src, target) => (true, 0.0));
            Assert.Empty(emptyPlan);

            List<PlannedModelGroup<FakeModel>> singlePlan = ClashTestOptimizationHelper.PlanModelGroups(
                new[] { new FakeModel("M1", Discipline.Architecture, Bounds3D.Unknown) },
                m => m.Discipline,
                m => m.Bounds,
                (src, target) => (true, 0.0));
            Assert.Empty(singlePlan);
        }

        [Theory]
        [InlineData("3240_01_03_S1_AR_01_M3 vs Architecture", true)]
        [InlineData("Model vs HVACSystems", true)]
        [InlineData("Model / Пожарная сигнализация (ПС)", true)]
        [InlineData("M / Системы связи (СС)", true)]
        [InlineData("M / Отопление и вентиляция (ОВ)", true)]
        [InlineData("M / Водоснабжение и канализация (ВК)", true)]
        [InlineData("M / Отопление, вентиляция и кондиционирование (ОВиК)", true)]
        [InlineData("M / Архитектура", true)]
        [InlineData("A vs B vs Architecture", true)]
        [InlineData("[CM] 3240_01_03_S1_AR_01_M3 vs Architecture", true)]
        [InlineData("[CM] LegacyTest", true)]
        [InlineData("Custom Check", false)]
        [InlineData("АР Стены/МЕР Трубы", false)]
        [InlineData("AR vs KR", false)]
        [InlineData("Model vs Undefined", false)]
        [InlineData(" vs Architecture", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        [InlineData("[CM] ", false)]
        public void IsManagedTestName_RecognizesUnprefixedAndLegacyTestsOnly(string displayName, bool expected)
        {
            Assert.Equal(expected, ClashTestOptimizationHelper.IsManagedTestName(displayName));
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
            Assert.Equal(expected, ClashTestOptimizationHelper.GetPlannedTolerance(source, target, millimetersToDocument));
        }
    }
}
