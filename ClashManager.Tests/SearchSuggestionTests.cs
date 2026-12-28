using ClashManager.Helpers;
using System.Collections.Generic;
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
            var rows = Rows("category name category |name");

            var narrowing = NavisSearchHelper.NarrowingRows(rows, rows[target], row => row.Or, row => row.Property);

            Assert.Equal(expected, string.Join(" ", narrowing.Select(row => row.Id)));
        }


        [Fact]
        public void RemovedRow_IsNarrowedByNothing()
        {
            var rows = Rows("category name");

            Assert.Empty(NavisSearchHelper.NarrowingRows(rows, (Id: 7, Or: false, Property: "name"), row => row.Or, row => row.Property));
        }


        // Expected: «|» between OR groups, «&» between the rows of one. Rows of one property get no special treatment:
        // presets saved by the released version must keep their meaning.
        [Theory]
        [InlineData("category |category name", "0|1&2")]
        [InlineData("category name |category name", "0&1|2&3")]
        [InlineData("category |name |name", "0|1|2")]
        [InlineData("|category name", "0&1")]
        public void AndBindsTighterThanOr(string input, string expected)
        {
            var groups = NavisSearchHelper.SplitByOr(Rows(input), row => row.Or);

            Assert.Equal(expected, string.Join("|", groups.Select(group => string.Join("&", group.Select(row => row.Id)))));
        }


        // «category |name» is two rows, the second joined by OR.
        private static (int Id, bool Or, string Property)[] Rows(string input)
        {
            return input.Split(' ')
                .Select((token, id) => (id, token.StartsWith("|"), token.Trim('|')))
                .ToArray();
        }


        [Fact]
        public void Result_IsCappedAndKeepsTheOrderOfTheInput()
        {
            Assert.Equal(new[] { "Воздуховод" }, NavisSearchHelper.FilterSuggestions(Values, "воз", 1).ToArray());
        }
    }
}
