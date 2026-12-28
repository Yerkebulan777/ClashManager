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


        [Fact]
        public void Result_IsCappedAndKeepsTheOrderOfTheInput()
        {
            Assert.Equal(new[] { "Воздуховод" }, NavisSearchHelper.FilterSuggestions(Values, "воз", 1).ToArray());
        }
    }
}
