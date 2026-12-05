using ClashManager.Helpers;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace ClashManager.Tests
{
    public sealed class ClashGroupingPlannerTests
    {
        private const string None = "none";


        private static ClashGroupingKey Key(string id, string label, string sortKey = "")
        {
            return ClashGroupingKey.Create(id, label, sortKey);
        }


        // A key source that knows the keys of the given items and classifies no other.
        private static ClashGroupingKeySource<string> Keys(Dictionary<string, ClashGroupingKey> keys)
        {
            return new ClashGroupingKeySource<string>(item => keys.TryGetValue(item, out ClashGroupingKey key) ? key : null, None);
        }


        private static string Describe(List<ClashGroupingBucket<string>> buckets)
        {
            return string.Join(" | ", buckets.Select(bucket => bucket.Label + "=" + string.Join(",", bucket.Items)));
        }


        private static string Describe(ClashGroupingPlan<string> plan)
        {
            return Describe(plan.Groups) + " / loose: " + string.Join(",", plan.LooseItems);
        }


        [Fact]
        public void Bucket_OrdersBySortKeyThenByName_AndClosesWithTheUnclassified()
        {
            Dictionary<string, ClashGroupingKey> keys = new Dictionary<string, ClashGroupingKey>
            {
                ["b1"] = Key("b", "B", "0001"),
                ["a1"] = Key("a", "A", "0001"),
                ["c1"] = Key("c", "A", "0000"),
                ["a2"] = Key("a2", "a", ""),
                ["d1"] = Key("d", "X", ""),
                ["d2"] = Key("d2", "X (2)", "")
            };

            List<ClashGroupingBucket<string>> buckets = ClashGroupingPlanner.Bucket(
                new List<string> { "b1", "a1", "none", "c1", "a2", "d1", "d2" },
                Keys(keys).KeyOf,
                None);

            Assert.Equal("a=a2 | X=d1 | X (2)=d2 | A=c1 | A (2)=a1 | B=b1 | none=none", Describe(buckets));
        }


        [Fact]
        public void Bucket_NamesEveryBucketOfItsOwn()
        {
            Dictionary<string, ClashGroupingKey> keys = new Dictionary<string, ClashGroupingKey>
            {
                ["x1"] = Key("x1", "X"),
                ["x2"] = Key("x2", "X"),
                ["x3"] = Key("x3", "X (2)")
            };

            List<ClashGroupingBucket<string>> buckets = ClashGroupingPlanner.Bucket(new[] { "x1", "x2", "x3" }, Keys(keys).KeyOf, None);

            Assert.Equal(new[] { "X", "X (2)", "X (2) (2)" }, buckets.Select(bucket => bucket.Label));
        }


        [Fact]
        public void Bucket_SharesTheBucketOfOneKeyAndTheLastBucketOfNoKey()
        {
            Dictionary<string, ClashGroupingKey> keys = new Dictionary<string, ClashGroupingKey>
            {
                ["k1"] = Key("same", "K", "1"),
                ["k2"] = Key("same", "K", "1")
            };

            List<ClashGroupingBucket<string>> buckets = ClashGroupingPlanner.Bucket(new[] { "n1", "k1", "n2", "k2" }, Keys(keys).KeyOf, None);

            Assert.Equal("K=k1,k2 | none=n1,n2", Describe(buckets));
        }


        [Fact]
        public void Bucket_WithoutItems_GivesNoBucket()
        {
            Assert.Empty(ClashGroupingPlanner.Bucket(new string[0], Keys(new Dictionary<string, ClashGroupingKey>()).KeyOf, None));
        }


        [Fact]
        public void Plan_OneMode_GroupsFromTwoResultsAndLeavesTheRestLoose()
        {
            Dictionary<string, ClashGroupingKey> keys = new Dictionary<string, ClashGroupingKey>
            {
                ["r1"] = Key("a", "A"),
                ["r2"] = Key("a", "A"),
                ["r3"] = Key("b", "B")
            };

            ClashGroupingPlan<string> plan = ClashGroupingPlanner.Plan(new[] { "r1", "r2", "r3" }, Keys(keys), null);

            Assert.Equal("A=r1,r2 / loose: r3", Describe(plan));
        }


        [Fact]
        public void Plan_FollowsTheSortKeyOfTheMode()
        {
            Dictionary<string, ClashGroupingKey> keys = new Dictionary<string, ClashGroupingKey>
            {
                ["r1"] = Key("2", "02 Этаж", "2"),
                ["r2"] = Key("2", "02 Этаж", "2"),
                ["r3"] = Key("1", "01 Этаж", "1"),
                ["r4"] = Key("1", "01 Этаж", "1")
            };

            ClashGroupingPlan<string> plan = ClashGroupingPlanner.Plan(new[] { "r1", "r2", "r3", "r4" }, Keys(keys), null);

            Assert.Equal("01 Этаж=r3,r4 | 02 Этаж=r1,r2 / loose: ", Describe(plan));
        }


        [Fact]
        public void Plan_TwoModes_PutTheSecondIntoTheGroupName()
        {
            ClashGroupingPlan<string> plan = ClashGroupingPlanner.Plan(
                new[] { "r1", "r2", "r3" },
                Keys(new Dictionary<string, ClashGroupingKey>
                {
                    ["r1"] = Key("1", "01 Этаж"),
                    ["r2"] = Key("1", "01 Этаж"),
                    ["r3"] = Key("1", "01 Этаж")
                }),
                Keys(new Dictionary<string, ClashGroupingKey>
                {
                    ["r1"] = Key("a1", "A-1"),
                    ["r2"] = Key("a1", "A-1"),
                    ["r3"] = Key("b2", "B-2")
                }));

            Assert.Equal("01 Этаж_A-1=r1,r2 / loose: r3", Describe(plan));
        }


        [Fact]
        public void Plan_ResultsAloneInTheirPart_StayTogetherUnderTheFirstName()
        {
            ClashGroupingPlan<string> plan = ClashGroupingPlanner.Plan(
                new[] { "r1", "r2", "r3", "r4" },
                Keys(new Dictionary<string, ClashGroupingKey>
                {
                    ["r1"] = Key("1", "01 Этаж"),
                    ["r2"] = Key("1", "01 Этаж"),
                    ["r3"] = Key("1", "01 Этаж"),
                    ["r4"] = Key("1", "01 Этаж")
                }),
                Keys(new Dictionary<string, ClashGroupingKey>
                {
                    ["r1"] = Key("a1", "A-1"),
                    ["r2"] = Key("a1", "A-1"),
                    ["r3"] = Key("b2", "B-2"),
                    ["r4"] = Key("c3", "C-3")
                }));

            Assert.Equal("01 Этаж_A-1=r1,r2 | 01 Этаж=r3,r4 / loose: ", Describe(plan));
        }


        [Fact]
        public void Plan_SecondModeThatSplitsNothing_KeepsTheGroupOfTheFirst()
        {
            ClashGroupingPlan<string> plan = ClashGroupingPlanner.Plan(
                new[] { "r1", "r2", "r3" },
                Keys(new Dictionary<string, ClashGroupingKey>
                {
                    ["r1"] = Key("1", "01 Этаж"),
                    ["r2"] = Key("1", "01 Этаж"),
                    ["r3"] = Key("1", "01 Этаж")
                }),
                Keys(new Dictionary<string, ClashGroupingKey>
                {
                    ["r1"] = Key("a1", "A-1"),
                    ["r2"] = Key("a1", "A-1"),
                    ["r3"] = Key("a1", "A-1")
                }));

            Assert.Equal("01 Этаж=r1,r2,r3 / loose: ", Describe(plan));
        }


        [Fact]
        public void Plan_SecondModeClassifyingNothing_KeepsTheGroupOfTheFirst()
        {
            ClashGroupingPlan<string> plan = ClashGroupingPlanner.Plan(
                new[] { "r1", "r2", "r3" },
                Keys(new Dictionary<string, ClashGroupingKey>
                {
                    ["r1"] = Key("1", "01 Этаж"),
                    ["r2"] = Key("1", "01 Этаж"),
                    ["r3"] = Key("1", "01 Этаж")
                }),
                Keys(new Dictionary<string, ClashGroupingKey>()));

            Assert.Equal("01 Этаж=r1,r2,r3 / loose: ", Describe(plan));
        }


        [Fact]
        public void Plan_TwoResultsInDifferentParts_StayInTheGroupOfTheFirst()
        {
            ClashGroupingPlan<string> plan = ClashGroupingPlanner.Plan(
                new[] { "r1", "r2" },
                Keys(new Dictionary<string, ClashGroupingKey>
                {
                    ["r1"] = Key("1", "01 Этаж"),
                    ["r2"] = Key("1", "01 Этаж")
                }),
                Keys(new Dictionary<string, ClashGroupingKey>
                {
                    ["r1"] = Key("a1", "A-1"),
                    ["r2"] = Key("b2", "B-2")
                }));

            Assert.Equal("01 Этаж=r1,r2 / loose: ", Describe(plan));
        }


        [Fact]
        public void Plan_WithoutFirstKeySource_LeavesEveryItemLoose()
        {
            ClashGroupingPlan<string> plan = ClashGroupingPlanner.Plan(
                new[] { "r1", "r2" },
                null,
                Keys(new Dictionary<string, ClashGroupingKey>
                {
                    ["r1"] = Key("a1", "A-1"),
                    ["r2"] = Key("a1", "A-1")
                }));

            Assert.Empty(plan.Groups);
            Assert.Equal(new[] { "r1", "r2" }, plan.LooseItems);
        }


        [Fact]
        public void Plan_WithoutItems_GivesNoGroup()
        {
            ClashGroupingPlan<string> plan = ClashGroupingPlanner.Plan(new string[0], Keys(new Dictionary<string, ClashGroupingKey>()), null);

            Assert.Empty(plan.Groups);
            Assert.Empty(plan.LooseItems);
        }


        [Fact]
        public void Plan_KeepsTheNamesUniqueWhenAJoinedNameIsAlreadyTaken()
        {
            Dictionary<string, ClashGroupingKey> first = new Dictionary<string, ClashGroupingKey>
            {
                ["p1"] = Key("x", "X"),
                ["p2"] = Key("x", "X"),
                ["p3"] = Key("x", "X"),
                ["q1"] = Key("xy", "X_Y"),
                ["q2"] = Key("xy", "X_Y")
            };
            Dictionary<string, ClashGroupingKey> second = new Dictionary<string, ClashGroupingKey>
            {
                ["p1"] = Key("y", "Y"),
                ["p2"] = Key("y", "Y"),
                ["p3"] = Key("z", "Z")
            };

            // "X" splits into "X_Y" and a single result, and "X_Y" is also a group of its own.
            ClashGroupingPlan<string> plan = ClashGroupingPlanner.Plan(new[] { "p1", "p2", "p3", "q1", "q2" }, Keys(first), Keys(second));

            Assert.Equal("X_Y=p1,p2 | X_Y (2)=q1,q2 / loose: p3", Describe(plan));
        }


        [Fact]
        public void Plan_WithStoreyAndLocationKeys_ListsTheGroupsByLevelThenByPlace()
        {
            // "A-1" on the first floor, on the second floor, and the crossings around it on the first floor.
            Dictionary<string, ClashGroupingKey> storeys = new Dictionary<string, ClashGroupingKey>
            {
                ["r1"] = ClashGroupingRules.StoreyKey(0, "01 Этаж"),
                ["r2"] = ClashGroupingRules.StoreyKey(0, "01 Этаж"),
                ["r3"] = ClashGroupingRules.StoreyKey(0, "01 Этаж"),
                ["r4"] = ClashGroupingRules.StoreyKey(0, "01 Этаж"),
                ["r5"] = ClashGroupingRules.StoreyKey(0, "01 Этаж"),
                ["r6"] = ClashGroupingRules.StoreyKey(1, "02 Этаж"),
                ["r7"] = ClashGroupingRules.StoreyKey(1, "02 Этаж"),
                ["r8"] = ClashGroupingRules.StoreyKey(1, "02 Этаж"),
                ["r9"] = ClashGroupingRules.StoreyKey(1, "02 Этаж"),
                ["r10"] = ClashGroupingRules.StoreyKey(0, "01 Этаж")
            };
            Dictionary<string, ClashGroupingKey> crossings = new Dictionary<string, ClashGroupingKey>
            {
                ["r1"] = Crossing("Б-2", "Б", "2", 20, 30),
                ["r2"] = Crossing("Б-2", "Б", "2", 20, 30),
                ["r3"] = Crossing("A-1", "A", "1", 10, 20),
                ["r4"] = Crossing("A-1", "A", "1", 10, 20),
                ["r5"] = Crossing("A-2", "A", "2", 10, 30),
                ["r6"] = Crossing("A-1", "A", "1", 10, 20),
                ["r7"] = Crossing("A-1", "A", "1", 10, 20),
                ["r8"] = Crossing("Б-2", "Б", "2", 20, 30),
                ["r9"] = Crossing("Б-2", "Б", "2", 20, 30),
                ["r10"] = Crossing("В-3", "В", "3", 30, 40)
            };

            ClashGroupingPlan<string> plan = ClashGroupingPlanner.Plan(
                new[] { "r1", "r2", "r3", "r4", "r5", "r6", "r7", "r8", "r9", "r10" },
                Keys(storeys),
                Keys(crossings));

            // By floor, inside a floor by the place of the crossing; the results alone at their crossings close their floor.
            Assert.Equal("01 Этаж_A-1=r3,r4 | 01 Этаж_Б-2=r1,r2 | 01 Этаж=r5,r10 | 02 Этаж_A-1=r6,r7 | 02 Этаж_Б-2=r8,r9 / loose: ", Describe(plan));
        }


        private static ClashGroupingKey Crossing(string name, string firstAxis, string secondAxis, double x, double y)
        {
            return ClashGroupingRules.LocationKey(0, "01 Этаж", name, firstAxis, secondAxis, x, y, false);
        }
    }


    public sealed class ClashGroupingRulesTests
    {
        [Theory]
        // The expected kind is passed as its number: the type itself is internal, and a public test method cannot take it.
        [InlineData(@"C:\P\01_PROJECT\3240_01_03_S1_AR_01_M3.nwc", (int)DisciplineKind.Architectural)]
        [InlineData(@"C:\P\01_PROJECT\2.3 KR\3240_01_03_S1_KR_01_M3.nwc", (int)DisciplineKind.Structural)]
        [InlineData(@"C:\P\01_PROJECT\2.3 КЖ\model.nwc", (int)DisciplineKind.Structural)]
        [InlineData(@"C:\P\ОВ\model.nwc", (int)DisciplineKind.Mep)]
        [InlineData(@"C:\P\ОВиК\model.nwc", (int)DisciplineKind.Mep)]
        [InlineData(@"C:\P\OViK\model.nwc", (int)DisciplineKind.Mep)]
        [InlineData(@"C:\P\EOM\panel.nwc", (int)DisciplineKind.Mep)]
        [InlineData(@"\\server\share\01_PROJECT\2.3 VK\NWC\3240_01_03_S1_VK_01_M3.nwc", (int)DisciplineKind.Mep)]
        [InlineData(@"C:\OV\a\b\model.nwc", (int)DisciplineKind.Mep)]
        [InlineData("OV.nwc", (int)DisciplineKind.Mep)]
        [InlineData(@"C:\P\ОВ\3240_KR.nwc", (int)DisciplineKind.Structural)]
        [InlineData(@"C:\P\ARCHIVE\model.nwc", (int)DisciplineKind.Unknown)]
        [InlineData(@"C:\Users\ov\x.nwc", (int)DisciplineKind.Unknown)]
        [InlineData(@"C:\Users\ps\Desktop\model.nwd", (int)DisciplineKind.Unknown)]
        [InlineData(@"C:\OV\a\b\c\model.nwc", (int)DisciplineKind.Unknown)]
        [InlineData("model.nwc", (int)DisciplineKind.Unknown)]
        [InlineData("", (int)DisciplineKind.Unknown)]
        [InlineData(null, (int)DisciplineKind.Unknown)]
        public void KindFromPath_ReadsTheNearestCodeInUpperCase(string path, int expected)
        {
            Assert.Equal((DisciplineKind)expected, ClashGroupingRules.KindFromPath(path));
        }


        [Theory]
        [InlineData("3240_01_03_S1_ar_01_M3.nwc", (int)DisciplineKind.Unknown)]
        [InlineData("ARCH_model.nwc", (int)DisciplineKind.Unknown)]
        [InlineData("ClashTest PAR 1", (int)DisciplineKind.Unknown)]
        [InlineData("Стены", (int)DisciplineKind.Unknown)]
        [InlineData(null, (int)DisciplineKind.Unknown)]
        [InlineData("АР Стены", (int)DisciplineKind.Architectural)]
        [InlineData("АР Оборудование и Арматура трубопроводов", (int)DisciplineKind.Architectural)]
        [InlineData("КЖ Вертикальные конструкции", (int)DisciplineKind.Structural)]
        [InlineData("MEP Воздуховоды", (int)DisciplineKind.Mep)]
        [InlineData(@"lcop_selection_set_tree\ОВ Вентиляция", (int)DisciplineKind.Mep)]
        public void KindFromText_MatchesACodeAsAWholeWord(string text, int expected)
        {
            Assert.Equal((DisciplineKind)expected, ClashGroupingRules.KindFromText(text));
        }


        [Theory]
        [InlineData(Discipline.Architecture, (int)DisciplineKind.Architectural)]
        [InlineData(Discipline.StructuralDesign, (int)DisciplineKind.Structural)]
        [InlineData(Discipline.Undefined, (int)DisciplineKind.Unknown)]
        [InlineData(Discipline.ElectricalSystems, (int)DisciplineKind.Mep)]
        [InlineData(Discipline.LowVoltageSystems, (int)DisciplineKind.Mep)]
        [InlineData(Discipline.HeatingVentilation, (int)DisciplineKind.Mep)]
        [InlineData(Discipline.PlumbingSystems, (int)DisciplineKind.Mep)]
        [InlineData(Discipline.HVACSystems, (int)DisciplineKind.Mep)]
        public void KindOf_MapsTheDisciplineOfTheModelList(Discipline discipline, int expected)
        {
            Assert.Equal((DisciplineKind)expected, ClashGroupingRules.KindOf(discipline));
        }


        [Theory]
        [InlineData(0.0, 0, 0)]
        [InlineData(3.3, 0, 1)]
        [InlineData(3.6, 1, 1)]
        [InlineData(3.7, 1, 1)]
        [InlineData(7.19, 1, 2)]
        [InlineData(8.1, 2, 2)]
        [InlineData(8.5, 2, 3)]
        [InlineData(100.0, 3, 3)]
        [InlineData(-5.0, 0, 0)]
        public void StoreyIndex_IsTheLevelThePointLiesOn_WhereTheNearestLevelWouldBeAnother(
            double elevation,
            int expectedStorey,
            int expectedNearest)
        {
            double[] levels = { 0.0, 3.6, 7.2, 9.0 };

            Assert.Equal(expectedStorey, ClashGroupingRules.FindStoreyIndex(levels, elevation));
            Assert.Equal(expectedNearest, ClashGroupingRules.FindNearestIndex(levels, elevation));
        }


        [Fact]
        public void LevelIndexes_WithoutLevels_DoNotFail()
        {
            Assert.Equal(0, ClashGroupingRules.FindStoreyIndex(new double[0], 1.0));
            Assert.Equal(0, ClashGroupingRules.FindNearestIndex(new double[0], 1.0));
        }


        [Fact]
        public void StoreyKey_NamesTheLevel_AndSortsByHeight()
        {
            ClashGroupingKey first = ClashGroupingRules.StoreyKey(1, "01 Этаж");
            ClashGroupingKey tenth = ClashGroupingRules.StoreyKey(10, "10 Этаж");

            Assert.Equal("01 Этаж", first.Label);
            Assert.Equal("Без имени", ClashGroupingRules.StoreyKey(2, string.Empty).Label);
            Assert.NotEqual(first.Id, tenth.Id);
            Assert.True(string.CompareOrdinal(first.SortKey, tenth.SortKey) < 0);
        }


        [Fact]
        public void LocationKey_NamesTheLevelOnlyWhenTheLocationIsTheWholeGroupName()
        {
            ClashGroupingKey top = ClashGroupingRules.LocationKey(1, "02 Этаж", "A-1", "A", "1", 10, 20, true);
            ClashGroupingKey inner = ClashGroupingRules.LocationKey(1, "02 Этаж", "A-1", "A", "1", 10, 20, false);

            Assert.Equal("A-1 : 02 Этаж", top.Label);
            Assert.Equal("A-1", inner.Label);
            Assert.Equal(top.Id, inner.Id);
        }


        [Fact]
        public void LocationKey_SeparatesTheCrossingsOfDifferentLevels_AndSortsByLevelThenByPlace()
        {
            ClashGroupingKey ground = ClashGroupingRules.LocationKey(0, "01 Этаж", "A-1", "A", "1", 10, 20, true);
            ClashGroupingKey upper = ClashGroupingRules.LocationKey(1, "02 Этаж", "A-1", "A", "1", 10, 20, true);
            ClashGroupingKey east = ClashGroupingRules.LocationKey(0, "01 Этаж", "Б-1", "Б", "1", 30, 20, true);
            ClashGroupingKey north = ClashGroupingRules.LocationKey(0, "01 Этаж", "A-2", "A", "2", 10, 40, true);

            Assert.NotEqual(ground.Id, upper.Id);

            List<ClashGroupingKey> sorted = new List<ClashGroupingKey> { north, upper, ground, east }
                .OrderBy(key => key.SortKey, StringComparer.Ordinal)
                .ToList();
            Assert.Equal(new[] { ground, east, north, upper }, sorted);
        }


        [Fact]
        public void LocationKey_WithoutTheNameOfTheCrossing_JoinsTheAxes()
        {
            Assert.Equal("A-1 : 01 Этаж", ClashGroupingRules.LocationKey(0, "01 Этаж", null, "A", "1", 0, 0, true).Label);
            Assert.Equal("Без имени", ClashGroupingRules.LocationKey(0, null, null, null, null, 0, 0, false).Label);
        }


        [Fact]
        public void SortableNumber_SortsLikeTheNumber()
        {
            double[] ascending =
            {
                double.NegativeInfinity, double.MinValue, -100.5, -1, -0.0, 0, 0.25, 1, 100.5, double.MaxValue, double.PositiveInfinity
            };
            string[] codes = ascending.Select(ClashGroupingRules.SortableNumber).ToArray();

            Assert.Equal(codes, codes.OrderBy(code => code, StringComparer.Ordinal));
            // Negative zero is the number zero, so it shares its code.
            Assert.Equal(codes.Length - 1, codes.Distinct().Count());
            Assert.Equal(ClashGroupingRules.SortableNumber(0), ClashGroupingRules.SortableNumber(double.NaN));
        }


        [Fact]
        public void GroupByModes_ListEveryModeButNone_WithTheirRussianNames()
        {
            Assert.Equal(
                new[] { GroupingMode.Storey, GroupingMode.Location, GroupingMode.ClashElement, GroupingMode.ElementCategory, GroupingMode.MepSystem },
                ClashGroupingRules.GroupByModes.Select(mode => mode.Key));
            Assert.Equal(
                new[] { "Этаж", "Пересечение осей", "Элемент АР/КЖ", "Категория АР/КЖ", "Система ВК/ОВ" },
                ClashGroupingRules.GroupByModes.Select(mode => mode.Value));
        }


        [Fact]
        public void ThenByModes_StartWithNone_AndGoOnLikeTheFirstMode()
        {
            Assert.Equal(new KeyValuePair<GroupingMode, string>(GroupingMode.None, "нет"), ClashGroupingRules.ThenByModes[0]);
            Assert.Equal(ClashGroupingRules.GroupByModes.ToArray(), ClashGroupingRules.ThenByModes.Skip(1).ToArray());
        }


        [Theory]
        [InlineData(GroupingMode.Storey, "Без этажа")]
        [InlineData(GroupingMode.Location, "Вне осей")]
        [InlineData(GroupingMode.ClashElement, "Без элемента")]
        [InlineData(GroupingMode.ElementCategory, "Без категории")]
        [InlineData(GroupingMode.MepSystem, "Без системы")]
        public void UnclassifiedLabel_NamesTheBucketOfTheResultsWithoutAKey(GroupingMode mode, string expected)
        {
            Assert.Equal(expected, ClashGroupingRules.UnclassifiedLabel(mode));
        }


        private static ClashGroupingSide Side(DisciplineKind kind, string system = null)
        {
            return new ClashGroupingSide { HasElement = true, Kind = kind, System = system };
        }


        [Fact]
        public void Host_TheOnlySideOfArchitectureOrStructure_DescribesTheClash()
        {
            ClashGroupingSide duct = Side(DisciplineKind.Mep, "ПВ-1");
            ClashGroupingSide wall = Side(DisciplineKind.Architectural);

            Assert.Same(wall, ClashGroupingSide.Host(duct, wall));
            Assert.Same(wall, ClashGroupingSide.Host(wall, duct));
        }


        [Fact]
        public void Host_TwoHostSidesOrNone_TakesTheFirstSelection()
        {
            // Architecture against structure, two MEP models, and a model without a discipline.
            ClashGroupingSide wall = Side(DisciplineKind.Architectural);
            ClashGroupingSide column = Side(DisciplineKind.Structural);
            ClashGroupingSide duct = Side(DisciplineKind.Mep);
            ClashGroupingSide pipe = Side(DisciplineKind.Mep);
            ClashGroupingSide unknown = Side(DisciplineKind.Unknown);

            Assert.Same(wall, ClashGroupingSide.Host(wall, column));
            Assert.Same(column, ClashGroupingSide.Host(column, wall));
            Assert.Same(duct, ClashGroupingSide.Host(duct, pipe));
            Assert.Same(unknown, ClashGroupingSide.Host(unknown, duct));
        }


        [Fact]
        public void Host_SkipsTheSideThatHasNoElement()
        {
            ClashGroupingSide duct = Side(DisciplineKind.Mep);

            Assert.Same(duct, ClashGroupingSide.Host(ClashGroupingSide.Empty, duct));
            Assert.Null(ClashGroupingSide.Host(ClashGroupingSide.Empty, ClashGroupingSide.Empty));
        }


        [Fact]
        public void ElementKey_NamesCategoryElementAndId_AndKeepsTheModelsApart()
        {
            ClashGroupingSide wall = new ClashGroupingSide
            {
                HasElement = true,
                SourceFile = @"C:\Models\АР.nwc",
                Id = "123456",
                NodeKey = "node1",
                Name = "BI_стена",
                Category = "Стены"
            };

            Assert.Equal("Стены BI_стена (ID 123456)", wall.ElementKey().Label);
            Assert.Equal(@"C:\Models\АР.nwc|123456", wall.ElementKey().Id);
        }


        [Fact]
        public void ElementKey_WithoutAModelFile_TellsTheElementApartByItsNode()
        {
            ClashGroupingSide element = new ClashGroupingSide
            {
                HasElement = true,
                Id = "42",
                NodeKey = "node7",
                Name = "Стены BI_стена"
            };

            Assert.Equal("node7", element.ElementKey().Id);
            Assert.Equal("Стены BI_стена (ID 42)", element.ElementKey().Label);
        }


        [Fact]
        public void Keys_WithoutElementCategoryOrSystem_GiveNothing()
        {
            ClashGroupingSide element = new ClashGroupingSide { HasElement = true, NodeKey = "node1" };

            Assert.Equal("Без имени", element.ElementKey().Label);
            Assert.Null(element.CategoryKey());
            Assert.Null(element.SystemKey());
        }


        [Fact]
        public void Keys_OfASideWithoutAnElement_GiveNothing()
        {
            Assert.Null(ClashGroupingSide.Empty.ElementKey());
        }


        [Fact]
        public void CategoryKey_AndSystemKey_NameThemselves()
        {
            ClashGroupingSide duct = new ClashGroupingSide { HasElement = true, Category = "Воздуховоды", System = "ПВ-1" };

            Assert.Equal("Воздуховоды", duct.CategoryKey().Label);
            Assert.Equal("ПВ-1", duct.SystemKey().Label);
        }


        [Fact]
        public void WithSystem_TakesTheOnlyMepSide()
        {
            ClashGroupingSide wall = Side(DisciplineKind.Architectural);
            ClashGroupingSide duct = Side(DisciplineKind.Mep, "ПВ-1");

            Assert.Same(duct, ClashGroupingSide.WithSystem(wall, duct));
            Assert.Same(duct, ClashGroupingSide.WithSystem(duct, wall));
        }


        [Fact]
        public void WithSystem_TwoMepSides_TakesTheFirstSelection_AndTheOtherWhenItHasNoSystem()
        {
            ClashGroupingSide pipe = Side(DisciplineKind.Mep, "ВК1");
            ClashGroupingSide duct = Side(DisciplineKind.Mep, "ПВ-1");

            Assert.Same(pipe, ClashGroupingSide.WithSystem(pipe, duct));
            Assert.Same(duct, ClashGroupingSide.WithSystem(Side(DisciplineKind.Mep), duct));
        }


        [Fact]
        public void WithSystem_NoSystemAnywhere_GivesNoSide()
        {
            Assert.Null(ClashGroupingSide.WithSystem(Side(DisciplineKind.Architectural), Side(DisciplineKind.Mep)));
            Assert.Null(ClashGroupingSide.WithSystem(ClashGroupingSide.Empty, ClashGroupingSide.Empty));
        }
    }


    public sealed class ClashGroupingStatusTests
    {
        private static ClashGroupingResult Result(GroupingMode first, GroupingMode second, Action<ClashGroupingResult> configure = null)
        {
            ClashGroupingResult result = new ClashGroupingResult { First = first, Second = second, IsUngroup = first == GroupingMode.None };
            configure?.Invoke(result);
            return result;
        }


        [Fact]
        public void GroupingText_WithTwoLevels_NamesThemAndCountsTheGroups()
        {
            ClashGroupingResult result = Result(GroupingMode.Storey, GroupingMode.Location, value =>
            {
                value.TestCount = 2;
                value.ResultCount = 120;
                value.GroupCount = 14;
                value.LooseCount = 3;
            });

            Assert.Equal("Группировка «Этаж → Пересечение осей»: 120 результатов в 14 групп, 3 вне групп.", ClashStatusFormatter.GroupingText(result));
        }


        [Fact]
        public void GroupingText_WithoutLooseResults_LeavesThatPartOut()
        {
            ClashGroupingResult result = Result(GroupingMode.MepSystem, GroupingMode.None, value =>
            {
                value.TestCount = 1;
                value.ResultCount = 40;
                value.GroupCount = 6;
            });

            Assert.Equal("Группировка «Система ВК/ОВ»: 40 результатов в 6 групп.", ClashStatusFormatter.GroupingText(result));
        }


        [Fact]
        public void GroupingText_WhenNoGroupWasFormed_SaysSo()
        {
            ClashGroupingResult result = Result(GroupingMode.Storey, GroupingMode.None);

            Assert.Equal("Группировка «Этаж»: группы не образовались.", ClashStatusFormatter.GroupingText(result));
        }


        [Fact]
        public void GroupingText_WhenCanceled_CountsWhatWasDone()
        {
            ClashGroupingResult result = Result(GroupingMode.Storey, GroupingMode.None, value =>
            {
                value.WasCanceled = true;
                value.TestCount = 2;
                value.ResultCount = 120;
            });

            Assert.Equal("Группировка «Этаж» отменена: обработано проверок 2, результатов 120.", ClashStatusFormatter.GroupingText(result));
        }


        [Fact]
        public void UngroupingText_CountsTheResultsOfTheTests()
        {
            ClashGroupingResult result = Result(GroupingMode.None, GroupingMode.None, value =>
            {
                value.TestCount = 2;
                value.ResultCount = 120;
            });

            Assert.Equal("Разгруппировка: 120 результатов в 2 проверках.", ClashStatusFormatter.GroupingText(result));
            Assert.Equal(
                "В выбранных проверках нет групп.",
                ClashStatusFormatter.GroupingText(Result(GroupingMode.None, GroupingMode.None)));
            Assert.Equal(
                "Разгруппировка отменена: обработано проверок 1.",
                ClashStatusFormatter.GroupingText(Result(GroupingMode.None, GroupingMode.None, value =>
                {
                    value.WasCanceled = true;
                    value.TestCount = 1;
                })));
        }


        [Fact]
        public void GroupingToolTip_CountsEverythingOnItsOwnLine()
        {
            ClashGroupingResult result = Result(GroupingMode.Storey, GroupingMode.Location, value =>
            {
                value.TestCount = 2;
                value.ResultCount = 120;
                value.GroupCount = 14;
                value.LooseCount = 3;
                value.Elapsed = TimeSpan.FromSeconds(1.234);
            });

            string[] lines = ClashStatusFormatter.GroupingToolTip(result)
                .Split(new[] { Environment.NewLine }, StringSplitOptions.None);

            Assert.Equal(
                new[]
                {
                    "Проверок: 2",
                    "Результатов: 120",
                    "Групп: 14",
                    "Вне групп: 3",
                    $"Время: {(1.234).ToString("F2", System.Globalization.CultureInfo.CurrentCulture)} с"
                },
                lines);
        }
    }
}
