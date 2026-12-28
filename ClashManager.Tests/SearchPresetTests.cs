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
            var name = SearchPreset.ShortName("Тип", SearchPreset.ComparisonLabel(comparison), "А", 1, new string[0]);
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
        public void LongNamesReserveSpaceForOperatorCountAndDuplicateNumber()
        {
            var taken = new List<string>();
            for (int i = 0; i < 12; i++)
            {
                string name = SearchPreset.ShortName("Наименование семейства", "~", "Воздуховод прямоугольный", 14, taken);
                Assert.True(name.Length <= 30);
                Assert.Contains(" ~ ", name);
                Assert.DoesNotContain(name, taken);
                taken.Add(name);
            }
            Assert.EndsWith(" +13 (12)", taken.Last());
        }

        [Fact]
        public void ShortNameUsesFirstConditionAndCountsRemainingRows()
        {
            // No second condition: the bare row count remains the fallback mark.
            Assert.Equal("Семейство = Труба +2", SearchPreset.ShortName("Семейство", "=", " Труба ", 3, new string[0]));
            Assert.Equal("Тип = 123456789012345…", SearchPreset.ShortName("Тип", "=", "12345678901234567", 1, new string[0]));
        }

        [Fact]
        public void ShortNameNamesSecondConditionToKeepPresetsDistinct()
        {
            // Category values speak for themselves: no "Категория =" prefix.
            Assert.Equal("Оборудование +ПРС",
                SearchPreset.ShortName("Категория", "=", "Оборудование", 3, new string[0], "ПРС"));
            // Any comparison but "=" keeps its sign.
            Assert.Equal("≠ Оборудование +ПРС",
                SearchPreset.ShortName("Категория", "≠", "Оборудование", 3, new string[0], "ПРС"));
            Assert.Equal("~ Задание", SearchPreset.ShortName("Категория", "~", "Задание", 1, new string[0]));
            // Without the property word the value gets the full name budget.
            Assert.Equal("12345678901234567890123456… +2",
                SearchPreset.ShortName("Категория", "=", "123456789012345678901234567890", 3, new string[0]));
            Assert.Equal("Тип = А +Система…",
                SearchPreset.ShortName("Тип", "=", "А", 3, new string[0], "Система отопления"));
            Assert.Equal("Тип = А +ПРС (2)",
                SearchPreset.ShortName("Тип", "=", "А", 3, new[] { "Тип = А +ПРС" }, "ПРС"));
            // An empty second value falls back to the row count.
            Assert.Equal("Тип = А +2", SearchPreset.ShortName("Тип", "=", "А", 3, new string[0], "  "));
        }

        [Fact]
        public void ExtraHintMarksSecondConditionsComparison()
        {
            // A contains filter is marked briefly; surrounding spaces are trimmed.
            Assert.Equal("~Задание", SearchPreset.HintMark("DisplayStringContains", " Задание "));
            Assert.Equal("Оборудование +~Задание",
                SearchPreset.ShortName("Категория", "=", "Оборудование", 3, new string[0],
                    SearchPreset.HintMark("DisplayStringContains", "Задание")));
            // Equal and multi-word comparisons leave the bare value.
            Assert.Equal("ПРС", SearchPreset.HintMark("Equal", "ПРС"));
            Assert.Equal("А*", SearchPreset.HintMark("DisplayStringWildcard", "А*"));
            Assert.Null(SearchPreset.HintMark("Equal", "  "));
        }

        [Fact]
        public void ShortNameKeepsValidXmlWhenCuttingASurrogatePair()
        {
            var name = SearchPreset.ShortName("Тип", "=", "12345678901234\U0001F527AB", 1, new string[0]);
            Assert.Equal("Тип = 12345678901234…", name);
        }

        [Fact]
        public void ShortNameDistinguishesPresetsWithSamePrefix()
        {
            var taken = new[] { "Тип = А", "Тип = А (2)" };
            Assert.Equal("Тип = а (3)", SearchPreset.ShortName("Тип", "=", "а", 1, taken));
        }

        [Fact]
        public void CombiningPresetsPreservesAndOrAndStartsEachFollowingPresetWithOr()
        {
            var first = new List<bool> { true, false, true };
            var second = new List<bool> { false, false };
            var rows = SearchPreset.Combine(new[] { first, second }, p => p, or => or);

            Assert.Same(second, rows.ElementAt(3).Preset);
            Assert.Equal(new[] { false, false, true, true, false }, rows.Select(r => r.StartGroup));
        }

        [Fact]
        public void EmptyPresetCannotBecomeAnUnfilteredSearch()
        {
            Assert.Throws<InvalidDataException>(() =>
                SearchPreset.Combine(new[] { new List<bool>() }, p => p, or => or).ToList());
        }
    }
}
