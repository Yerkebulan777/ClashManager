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

            var narrowing = NavisSearchHelper.NarrowingRows(rows, rows[target], row => row.Or, row => row.Property, row => row.Imported);

            Assert.Equal(expected, string.Join(" ", narrowing.SelectMany(clause => clause).Select(row => row.Id)));
        }


        [Fact]
        public void BracketOfTheAndGroup_NarrowsAsOneClause()
        {
            var rows = Rows("category |category name");

            var narrowing = NavisSearchHelper.NarrowingRows(rows, rows[2], row => row.Or, row => row.Property, row => row.Imported);

            Assert.Equal("0,1", string.Join("&", narrowing.Select(clause => string.Join(",", clause.Select(row => row.Id)))));
        }


        [Fact]
        public void RemovedRow_IsNarrowedByNothing()
        {
            var rows = Rows("category name");

            Assert.Empty(NavisSearchHelper.NarrowingRows(rows, (Id: 7, Or: false, Property: "name", Imported: false), row => row.Or,
                row => row.Property, row => row.Imported));
        }


        // Expected: «|» between OR groups, «&» between their clauses, «,» between the alternatives of a clause.
        [Theory]
        [InlineData("category |category name", "0,1&2")]
        [InlineData("name category |category |category", "0&1,2,3")]
        [InlineData("category name |category name", "0&1|2&3")]
        [InlineData("length length |length length", "0&1|2&3")]
        [InlineData("category |name |name", "0|1,2")]
        // «!» starts a group read from XML: it keeps the file's meaning while the row is still joined by OR.
        [InlineData("category |category! name", "0|1&2")]
        [InlineData("category! |category name", "0,1&2")]
        [InlineData("category category! name", "0&1&2")]
        public void OnlyOrRowsOfOneProperty_AreBracketed(string input, string expected)
        {
            var groups = NavisSearchHelper.GroupRows(Rows(input), row => row.Or, row => row.Property, row => row.Imported);

            Assert.Equal(expected, string.Join("|", groups.Select(group =>
                string.Join("&", group.Select(clause => string.Join(",", clause.Select(row => row.Id)))))));
        }


        [Fact]
        public void Expanding_TakesOneAlternativeFromEveryClause()
        {
            var clauses = new[] { new List<int> { 1, 2 }, new List<int> { 3 }, new List<int> { 4, 5 } };

            var expanded = NavisSearchHelper.Expand(clauses);

            Assert.Equal("134 135 234 235", string.Join(" ", expanded.Select(terms => string.Concat(terms))));
        }


        [Fact]
        public void SetsReadFromXml_AreNeverBracketedTogether()
        {
            // Ducts, then pipe fittings of at least 100 mm: two sets of one file.
            var rows = new List<ExchangeSearchRow>
            {
                new ExchangeSearchRow { Property = "category", GridValue = "ducts", StartsGroup = true },
                new ExchangeSearchRow { Property = "category", GridValue = "fittings", StartsGroup = true },
                new ExchangeSearchRow { Property = "size", GridValue = "100" },
            };

            var groups = NavisSearchHelper.GroupRows(rows, row => row.StartsGroup, row => row.Property, row => row.StartsGroup);

            Assert.Equal("ducts|fittings&100", string.Join("|", groups.Select(group =>
                string.Join("&", group.Select(clause => string.Join(",", clause.Select(row => row.GridValue)))))));
        }


        // «category |name» is two rows, the second joined by OR.
        private static (int Id, bool Or, string Property, bool Imported)[] Rows(string input)
        {
            return input.Split(' ')
                .Select((token, id) => (id, token.StartsWith("|"), token.Trim('|', '!'), token.EndsWith("!")))
                .ToArray();
        }


        [Fact]
        public void Result_IsCappedAndKeepsTheOrderOfTheInput()
        {
            Assert.Equal(new[] { "Воздуховод" }, NavisSearchHelper.FilterSuggestions(Values, "воз", 1).ToArray());
        }
    }
}
