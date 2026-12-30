using ClashManager.Helpers;
using ClashManager.Models;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace ClashManager.Tests
{
    public class SearchPresetTests
    {
        [Theory]
        [InlineData("a.nwc", "a.nwc", true, true)]
        [InlineData("a.nwc", "a.nwc", false, false)]
        [InlineData("a.nwc", "A.NWC", false, false)]
        [InlineData("a.nwc", "a.nwc|b.nwc", false, true)]
        [InlineData("a.nwc|b.nwc", "a.nwc", false, false)]
        [InlineData("a.nwc", "", true, false)]
        public void ShouldApplyPresets_ModelFiles_MatchesExpectation(string applied, string current,
            bool modelsChanged, bool expected)
        {
            var separator = new[] { '|' };
            Assert.Equal(expected, NavisSearchHelper.ShouldApplyPresets(
                applied.Split(separator, System.StringSplitOptions.RemoveEmptyEntries),
                current.Split(separator, System.StringSplitOptions.RemoveEmptyEntries),
                modelsChanged));
        }


        [Theory]
        [InlineData("Equal", "=")]
        [InlineData("NotEqual", "≠")]
        [InlineData("DisplayStringContains", "~")]
        [InlineData("DisplayStringWildcard", "по маске")]
        [InlineData("NumericLessThan", "<")]
        [InlineData("NumericGreaterThan", ">")]
        [InlineData("NumericLessThanOrEqual", "≤")]
        [InlineData("NumericGreaterThanOrEqual", "≥")]
        [InlineData("DateTimeWithinDay", "±1 д.")]
        [InlineData("DateTimeWithinWeek", "±1 нед.")]
        public void NameIncludesComparison(string comparison, string label)
        {
            var name = SearchPreset.ShortName("Тип", SearchPreset.ComparisonLabel(comparison), "А", new string[0]);
            Assert.Equal($"Тип {label} А", name);
        }

        [Theory]
        [InlineData("Семейство содержит Труба", "Труба", 1)]
        [InlineData("Семейство содержит Тру… +2 (2)", "Труба", 3)]
        public void LegacyContainsNamesUseTilde(string name, string value, int count)
        {
            Assert.True(SearchPreset.TryUpgradeContainsName(name, value, count, out var field));
            Assert.Equal("Семейство", field);
            Assert.False(SearchPreset.TryUpgradeContainsName(name, "Дверь", count, out _));
        }

        [Fact]
        public void TooLongNameKeepsWholeConditionsAndCountsTheRest()
        {
            string b = new string('б', 40), c = new string('в', 40), d = new string('г', 40);
            Assert.Equal($"Тип = А и {b} или {c} +1",
                SearchPreset.ShortName("Тип", "=", "А", new string[0], new[] { (false, b), (true, c), (false, d) }));

            // Even the first condition does not fit: it is cut and the others are still counted.
            string name = SearchPreset.ShortName("Тип", "=", new string('а', 120), new string[0], new[] { (false, b) });
            Assert.Equal(100, name.Length);
            Assert.EndsWith("… +1", name);
        }

        [Fact]
        public void LongNamesReserveSpaceForDuplicateNumber()
        {
            var rest = Enumerable.Repeat((false, "Воздуховод круглый"), 13);
            var taken = new List<string>();
            for (int i = 0; i < 12; i++)
            {
                string name = SearchPreset.ShortName("Наименование семейства", "~", "Воздуховод прямоугольный", taken, rest);
                Assert.True(name.Length <= 100);
                Assert.StartsWith("Наименование семейства ~ ", name);
                Assert.DoesNotContain(name, taken);
                taken.Add(name);
            }
            Assert.EndsWith(" (12)", taken.Last());
        }

        [Fact]
        public void NameListsEveryValueWithItsAndOr()
        {
            Assert.Equal("Оборудование или Обобщенные модели и ~Задание",
                SearchPreset.ShortName("Категория", "=", "Оборудование", new string[0],
                    new[] { (true, "Обобщенные модели"), (false, SearchPreset.ConditionMark("DisplayStringContains", "Задание")) }));
            Assert.Equal("Семейство = Труба и Отвод",
                SearchPreset.ShortName("Семейство", "=", " Труба ", new string[0], new[] { (false, "Отвод") }));
            // A row without a value adds nothing.
            Assert.Equal("Тип = А",
                SearchPreset.ShortName("Тип", "=", "А", new string[0], new[] { (false, (string)null) }));
        }

        [Fact]
        public void CategoryNameDropsThePropertyWord()
        {
            // Any comparison but "=" keeps its sign.
            Assert.Equal("≠ Оборудование или ПРС",
                SearchPreset.ShortName("Категория", "≠", "Оборудование", new string[0], new[] { (true, "ПРС") }));
            Assert.Equal("~ Задание", SearchPreset.ShortName("Категория", "~", "Задание", new string[0]));
            Assert.Equal(new string('а', 99) + "…",
                SearchPreset.ShortName("Категория", "=", new string('а', 120), new string[0]));
        }

        [Fact]
        public void ConditionMarkShowsOneSignComparisons()
        {
            // A contains filter is marked briefly; surrounding spaces are trimmed.
            Assert.Equal("~Задание", SearchPreset.ConditionMark("DisplayStringContains", " Задание "));
            // Equal and multi-word comparisons leave the bare value.
            Assert.Equal("ПРС", SearchPreset.ConditionMark("Equal", "ПРС"));
            Assert.Equal("А*", SearchPreset.ConditionMark("DisplayStringWildcard", "А*"));
            Assert.Null(SearchPreset.ConditionMark("Equal", "  "));
        }

        [Fact]
        public void NameShowsTheBrackets()
        {
            Assert.Equal("(Обобщенные модели или Оборудование) и ~Задание",
                SearchPreset.ShortName("Категория", "=", "Обобщенные модели", new string[0],
                    new[] { (true, "Оборудование"), (false, "~Задание") }, new[] { (1, 0), (0, 1), (0, 0) }));
        }

        [Fact]
        public void TruncatedNameHasNoBrackets()
        {
            Assert.DoesNotContain("(", SearchPreset.ShortName("Тип", "=", new string('а', 60), new string[0],
                new[] { (true, new string('б', 60)) }, new[] { (1, 0), (0, 1) }));
        }

        [Fact]
        public void ShortNameKeepsValidXmlWhenCuttingASurrogatePair()
        {
            string start = new string('x', 92);
            var name = SearchPreset.ShortName("Тип", "=", start + "\U0001F527AB", new string[0]);
            Assert.Equal($"Тип = {start}…", name);
        }

        [Theory]
        [InlineData("Наименование семейства = Воздуховод пря…", "Воздуховод прямоугольный", true)]
        [InlineData("Наименование семейства = Отвод", "Отвод", false)]
        [InlineData("Тип = а", "а", false)]
        public void LongLegacyNamesAreToldApartFromNewOnes(string name, string value, bool legacy)
        {
            Assert.Equal(legacy, SearchPreset.IsLongLegacyName(name, value));
        }

        [Fact]
        public void ShortNameDistinguishesPresetsWithSamePrefix()
        {
            var taken = new[] { "Тип = А", "Тип = А (2)" };
            Assert.Equal("Тип = а (3)", SearchPreset.ShortName("Тип", "=", "а", taken));
        }

        [Fact]
        public void EmptyPresetCannotBecomeAnUnfilteredSearch()
        {
            Assert.Throws<InvalidDataException>(() =>
                SearchPreset.RowsPerPreset(new[] { new List<bool>() }, p => p).ToList());
        }
    }
}
