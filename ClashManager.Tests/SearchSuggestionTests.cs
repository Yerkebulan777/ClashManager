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
        public void TypedText_InTheMiddleOfAValueDoesNotMatch()
        {
            Assert.Empty(NavisSearchHelper.FilterSuggestions(Values, "уба", 10));
        }


        [Fact]
        public void Result_IsCappedAndKeepsTheOrderOfTheInput()
        {
            Assert.Equal(new[] { "Воздуховод" }, NavisSearchHelper.FilterSuggestions(Values, "воз", 1).ToArray());
        }
    }
}
