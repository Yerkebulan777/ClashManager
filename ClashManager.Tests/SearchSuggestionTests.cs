using ClashManager.Helpers;
using System.Linq;
using Xunit;

namespace ClashManager.Tests
{
    public sealed class SearchSuggestionTests
    {
        private static readonly string[] Values = { "Воздуховод", "воздухозаборник", "Труба", "Оборудование" };


        [Fact]
        public void NothingTyped_OffersTheFirstValuesUpToTheCap()
        {
            Assert.Equal(new[] { "Воздуховод", "воздухозаборник" }, NavisSearchHelper.FilterSuggestions(Values, "", 2).ToArray());
            Assert.Equal(new[] { "Воздуховод", "воздухозаборник" }, NavisSearchHelper.FilterSuggestions(Values, null, 2).ToArray());
        }


        [Fact]
        public void TypedText_MatchesTheStartOfAValueIgnoringCase()
        {
            Assert.Equal(new[] { "Воздуховод", "воздухозаборник" }, NavisSearchHelper.FilterSuggestions(Values, "ВОЗДУХ", 10).ToArray());
            Assert.Equal(new[] { "Воздуховод" }, NavisSearchHelper.FilterSuggestions(Values, "воздухов", 10).ToArray());
        }


        [Fact]
        public void TypedText_MatchesInsideAValueIgnoringCaseAndOuterSpaces()
        {
            Assert.Equal(new[] { "Труба" }, NavisSearchHelper.FilterSuggestions(Values, " РУБ ", 10));
            Assert.Empty(NavisSearchHelper.FilterSuggestions(Values, "кабель", 10));
        }

        [Fact]
        public void ExactAndPrefixMatchesComeBeforeOtherMatchesEvenWhenCapped()
        {
            var values = new[] { "А-125", "125 мм", "125" };
            Assert.Equal(new[] { "125", "125 мм" }, NavisSearchHelper.FilterSuggestions(values, "125", 2));
            Assert.Equal(new[] { "125", "125 мм", "А-125" }, NavisSearchHelper.FilterSuggestions(values, "125", 3));
        }


        [Theory]
        [InlineData(0, 0, 10000, false)]
        [InlineData(5, 5, 10000, false)]
        [InlineData(5, 0, 1000, true)]
        [InlineData(5, 0, 35, true)]
        [InlineData(6, 5, 100, false)]
        [InlineData(6, 5, 500, true)]
        public void RunningScan_UpdatesTheListOnlyWhenThereIsSomethingNew(int found, int published, long elapsedMs, bool expected)
        {
            Assert.Equal(expected, NavisSearchHelper.ShouldPublishPartial(found, published, elapsedMs));
        }


        [Theory]
        [InlineData("b d", "a b c d", "a b c d")]
        [InlineData("a b c", "b c", "b c")]
        [InlineData("a b c", "a x b", "a x b")]
        [InlineData("a b", "", "")]
        public void MergedList_EqualsTheNewOne(string shown, string next, string expected)
        {
            var list = shown.Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries).ToList();
            NavisSearchHelper.MergeSuggestions(list, next.Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries));
            Assert.Equal(expected, string.Join(" ", list));
        }


        [Theory]
        [InlineData(2, "1")]
        [InlineData(1, "0 2")]
        [InlineData(3, "")]
        public void OnlyOtherPropertiesOfTheAndGroup_NarrowTheSuggestions(int target, string expected)
        {
            var rows = new[]
            {
                (Id: 0, Or: false, Property: "category"),
                (Id: 1, Or: false, Property: "name"),
                (Id: 2, Or: false, Property: "category"),
                (Id: 3, Or: true, Property: "name"),
            };

            var narrowing = NavisSearchHelper.NarrowingRows(rows, rows[target], row => row.Or, row => row.Property);

            Assert.Equal(expected, string.Join(" ", narrowing.Select(row => row.Id)));
        }


        [Fact]
        public void Result_IsCappedAndKeepsTheOrderOfTheInput()
        {
            Assert.Equal(new[] { "Воздуховод" }, NavisSearchHelper.FilterSuggestions(Values, "воз", 1).ToArray());
        }
    }
}
