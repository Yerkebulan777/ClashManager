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
        public void Plan_WithoutAnUnclassifiedLabel_LeavesResultsWithoutAnElementOutsideGroups()
        {
            ClashGroupingKeySource<string> first = new ClashGroupingKeySource<string>(
                item => item.StartsWith("a", StringComparison.Ordinal) ? Key("A", "Элемент A") : null,
                null);
            ClashGroupingPlan<string> plan = ClashGroupingPlanner.Plan(
                new[] { "a1", "missing1", "a2", "missing2" }, first, null);

            Assert.Equal("Элемент A=a1,a2 / loose: missing1,missing2", Describe(plan));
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


        [Theory]
        [InlineData(4, "01 Этаж_Зона X=0, Y=0, Z=0 м=r1,r2 / loose: ")]
        [InlineData(5, " / loose: r1,r2")]
        public void Plan_SpatialParts_KeepTheirLabelAndNeverMergeAcrossZones(double secondX, string expected)
        {
            ClashGroupingPlan<string> plan = ClashGroupingPlanner.Plan(
                new[] { "r1", "r2" },
                new ClashGroupingKeySource<string>(_ => ClashGroupingRules.StoreyKey(0, "01 Этаж"), null),
                new ClashGroupingKeySource<string>(
                    item => ClashGroupingRules.CoordinateZoneKey(item == "r1" ? 0 : secondX, 0, 0), null));

            Assert.Equal(expected, Describe(plan));
        }


        [Fact]
        public void Plan_GridFallback_GroupsTheSameCrossingOnTheStoreyAndKeepsOtherCrossingsSeparate()
        {
            Dictionary<string, ClashGroupingKey> crossings = new Dictionary<string, ClashGroupingKey>
            {
                ["r1"] = ClashGroupingRules.LocationKey(0, "01 Этаж", "А-1 : 01 Этаж", "А", "1", 10, 20, false, keepSeparate: true),
                ["r2"] = ClashGroupingRules.LocationKey(1, "02 Этаж", "А-1 : 02 Этаж", "А", "1", 10, 20, false, keepSeparate: true),
                ["r3"] = ClashGroupingRules.LocationKey(0, "01 Этаж", "А-1 : 01 Этаж", "А", "1", 30, 20, false, keepSeparate: true)
            };

            ClashGroupingPlan<string> plan = ClashGroupingPlanner.Plan(
                new[] { "r1", "r2", "r3" },
                new ClashGroupingKeySource<string>(_ => ClashGroupingRules.StoreyKey(0, "01 Этаж"), null),
                Keys(crossings));

            Assert.Equal("01 Этаж_А-1=r1,r2 / loose: r3", Describe(plan));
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


        [Theory]
        [InlineData(null, null, null)]
        [InlineData("Этаж 2", null, "Этаж 2")]
        [InlineData(null, "Этаж 3", "Этаж 3")]
        [InlineData("Этаж 2", "ЭТАЖ 2", "Этаж 2")]
        [InlineData("Этаж 2", "Этаж 3", "Этаж 2 → Этаж 3")]
        [InlineData("Этаж 3", "Этаж 2", "Этаж 3 → Этаж 2")]
        public void StoreyKeys_UseBothElementLevelsWhenPresent(string first, string second, string label)
        {
            ClashGroupingKey key = ClashGroupingRules.CombineStoreys(
                ClashGroupingRules.NamedStoreyKey(first), ClashGroupingRules.NamedStoreyKey(second));

            Assert.Equal(label, key?.Label);
        }


        [Theory]
        [InlineData("  Этаж 2  ", "Этаж 2")]
        [InlineData("LcRevitElement(Level \"Этаж 2\", #311)", "Этаж 2")]
        [InlineData("Level \"Этаж 3\", #312", "Этаж 3")]
        [InlineData("<No Level>", null)]
        [InlineData("<Без уровня>", null)]
        [InlineData(null, null)]
        public void StoreyName_ReadsTheExportedLevelName(string value, string expected)
        {
            Assert.Equal(expected, ClashGroupingRules.StoreyName(value));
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
        public void CoordinateZoneKey_GroupsCentersByFiveMeterZonesInThreeDimensions()
        {
            ClashGroupingKey zone = ClashGroupingRules.CoordinateZoneKey(-0.1, 10, 0.1);

            Assert.Equal("Зона X=-5, Y=10, Z=0 м", zone.Label);
            Assert.Equal(zone.Id, ClashGroupingRules.CoordinateZoneKey(-5, 14.99, 4.99).Id);
            Assert.NotEqual(zone.Id, ClashGroupingRules.CoordinateZoneKey(0, 10, 0.1).Id);
            Assert.NotEqual(zone.Id, ClashGroupingRules.CoordinateZoneKey(-0.1, 15, 0.1).Id);
            Assert.NotEqual(zone.Id, ClashGroupingRules.CoordinateZoneKey(-0.1, 10, 5).Id);
            Assert.Null(ClashGroupingRules.CoordinateZoneKey(double.NaN, 10, 0.1));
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


        [Theory]
        [InlineData(GroupingMode.None, "нет")]
        [InlineData(GroupingMode.Storey, "Этаж")]
        [InlineData(GroupingMode.Location, "Пересечение осей")]
        [InlineData(GroupingMode.ClashElement, "Элемент АР/КЖ")]
        [InlineData(GroupingMode.ElementCategory, "Категория АР/КЖ")]
        [InlineData(GroupingMode.MepSystem, "Система ВК/ОВ")]
        [InlineData(GroupingMode.ElementA, "Элемент A")]
        [InlineData(GroupingMode.DisciplineA, "По разделу A или расположению")]
        public void ModeLabel_UsesRussianNames(GroupingMode mode, string expected)
        {
            Assert.Equal(expected, ClashGroupingRules.ModeLabel(mode));
        }


        [Theory]
        [InlineData(GroupingMode.Storey, "Без этажа")]
        [InlineData(GroupingMode.Location, "Вне осей")]
        [InlineData(GroupingMode.ClashElement, null)]
        [InlineData(GroupingMode.ElementA, null)]
        [InlineData(GroupingMode.DisciplineA, null)]
        [InlineData(GroupingMode.ElementCategory, null)]
        [InlineData(GroupingMode.MepSystem, null)]
        public void UnclassifiedLabel_OnlySpatialModesGroupResultsWithoutAKey(GroupingMode mode, string expected)
        {
            Assert.Equal(expected, ClashGroupingRules.UnclassifiedLabel(mode));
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
        public void SectionKeys_WithoutAModelDiscipline_LeaveTheElementUnclassified()
        {
            ClashGroupingSide element = new ClashGroupingSide
            {
                HasElement = true,
                NodeKey = "node1",
                Category = "Стены",
                System = "ПВ-1"
            };

            Assert.NotNull(element.ElementKey());
            Assert.Null(element.CategoryKey());
            Assert.Null(element.SystemKey());
        }


        [Theory]
        [InlineData(Discipline.Architecture, true, false)]
        [InlineData(Discipline.StructuralDesign, true, false)]
        [InlineData(Discipline.HeatingVentilation, false, true)]
        [InlineData(Discipline.PlumbingSystems, false, true)]
        [InlineData(Discipline.HVACSystems, false, true)]
        [InlineData(Discipline.ElectricalSystems, false, false)]
        [InlineData(Discipline.CommunicationSystems, false, false)]
        [InlineData(Discipline.FireAlarmSystems, false, false)]
        public void SectionKeys_UseTheAssignedModelDiscipline(Discipline discipline, bool isArchitectureOrStructure, bool isPlumbingOrHvac)
        {
            ClashGroupingSide element = new ClashGroupingSide
            {
                HasElement = true,
                ModelDiscipline = discipline,
                NodeKey = "node1",
                Category = "Категория элемента",
                System = "ПВ-1"
            };

            Assert.NotNull(element.ElementKey());
            Assert.Equal(isArchitectureOrStructure ? "node1" : null, element.ArchitectureOrStructureElementKey()?.Id);
            Assert.Equal(isArchitectureOrStructure ? element.Category : null, element.CategoryKey()?.Label);
            Assert.Equal(isPlumbingOrHvac ? element.System : null, element.SystemKey()?.Label);
        }


        [Fact]
        public void SystemKeys_KeepIdenticallyNamedSystemsFromDifferentSectionsApart()
        {
            ClashGroupingSide plumbing = new ClashGroupingSide
            {
                HasElement = true, ModelDiscipline = Discipline.PlumbingSystems, System = "Система 1"
            };
            ClashGroupingSide ventilation = new ClashGroupingSide
            {
                HasElement = true, ModelDiscipline = Discipline.HeatingVentilation, System = "Система 1"
            };

            Assert.NotEqual(plumbing.SystemKey().Id, ventilation.SystemKey().Id);
        }


        [Theory]
        [InlineData("AR", "Система 1", "Элемент (ID 42)")]
        [InlineData("KJ", "Система 1", "Элемент (ID 42)")]
        [InlineData("VK", "Система 1", "Система 1")]
        [InlineData("OV", "Система 1", "Система 1")]
        [InlineData("OViK", "Система 1", "Система 1")]
        [InlineData("VK", null, "Элемент (ID 42)")]
        [InlineData("OV", " ", "Элемент (ID 42)")]
        [InlineData("EOM", "Система 1", null)]
        [InlineData("SS", "Система 1", null)]
        [InlineData("PS", "Система 1", null)]
        [InlineData("Unknown", "Система 1", null)]
        public void DisciplineKey_LeavesSectionsWithoutSpecificRulesForSpatialGrouping(string section, string system, string expected)
        {
            string file = $@"C:\Project\01_PROJECT\{section}\model.nwc";
            ClashGroupingSide side = new ClashGroupingSide
            {
                HasElement = true,
                SourceFile = file,
                Id = "42",
                Name = "Элемент",
                ModelDiscipline = ProjectStructureHelper.GetModelDiscipline(file),
                System = system
            };

            ClashGroupingKey key = side.DisciplineKey();

            if (expected == null)
            {
                Assert.Null(key);
                return;
            }

            Assert.Equal(expected, key.Label);
            Assert.Equal(expected == system ? "system|" + side.ModelDiscipline + "|" + system : file + "|42", key.Id);
        }


        [Theory]
        [InlineData("a", "b", "c", "a")]
        [InlineData(null, "b", "c", "b")]
        [InlineData("", "b", "c", "b")]
        [InlineData(null, "", "c", "c")]
        [InlineData(null, "b", null, "b")]
        [InlineData(null, "", null, null)]
        public void FirstNonEmpty_ReturnsFirstValueThatIsNotNullOrEmpty(string first, string second, string third, string expected)
        {
            Assert.Equal(expected, ClashGroupingRules.FirstNonEmpty(first, second, third));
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
