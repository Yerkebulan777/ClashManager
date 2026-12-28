using ClashManager.Helpers;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace ClashManager.Tests
{
    public sealed class SearchExpressionTests
    {
        [Theory]
        [InlineData("A |B C", "A,BC")]
        [InlineData("(A |B) C", "AC,BC")]
        [InlineData("A B |C D", "AB,CD")]
        [InlineData("A (B |C)", "AB,AC")]
        [InlineData("((A |B) C) |D", "AC,BC,D")]
        [InlineData("(A |B) (C |D)", "AC,AD,BC,BD")]
        [InlineData("((A)) |(B)", "A,B")]
        public void Brackets_AreReadAsWritten(string input, string expected)
        {
            var node = SearchExpression.Parse(Rows(input), out string error);

            Assert.Null(error);
            Assert.Equal(expected, Variants(node));
        }


        [Theory]
        [InlineData("A) |(B", "Строка 1: лишняя «)».")]
        [InlineData("A B))", "Строка 2: лишняя «)».")]
        [InlineData("((A |B) C", "Строка 1: не закрыта «(».")]
        [InlineData("A (B", "Строка 2: не закрыта «(».")]
        public void UnbalancedBrackets_NameTheRow(string input, string expected)
        {
            Assert.Null(SearchExpression.Parse(Rows(input), out string error));
            Assert.Equal(expected, error);
        }


        [Fact]
        public void NoRows_AreNoExpressionAndNoError()
        {
            Assert.Null(SearchExpression.Parse(new List<Row>(), out string error));
            Assert.Null(error);
        }


        [Fact]
        public void NoExpression_IsOneEmptyVariant() => Assert.Empty(Assert.Single(SearchExpression.Expand<Row>(null)));


        [Theory]
        [InlineData("A B C", "B", "AC")]
        [InlineData("(A |B) C", "B", "C")]
        [InlineData("A |B", "A", "")]
        public void DroppedRow_KeepsAndButRemovesOr(string input, string dropped, string expected)
        {
            var node = SearchExpression.Parse(Rows(input), out _);

            Assert.Equal(expected, Variants(SearchExpression.Map(node, row => row.Name == dropped ? null : row)));
        }


        [Theory]
        [InlineData("(A |B) C |D", "C", "", "A ИЛИ B")]
        [InlineData("(A |B) C |D", "A", "", "C")]
        [InlineData("(A |B) C |D", "D", "", null)]
        [InlineData("(A |B) C", "C", "B", null)]
        [InlineData("A (B |C) D", "A", "", "(B ИЛИ C) И D")]
        public void Narrowing_TakesOnlyWhatMustAlsoHold(string input, string target, string dropped, string expected)
        {
            var rows = Rows(input);

            var narrowing = SearchExpression.Narrowing(
                SearchExpression.Parse(rows, out _), rows.Single(r => r.Name == target), r => r.Name == dropped);

            Assert.Equal(expected, narrowing == null ? null : SearchExpression.Format(narrowing, r => r.Name));
        }


        [Fact]
        public void Narrowing_UnbalancedOrRemovedRow_IsNull()
        {
            var rows = Rows("(A B");
            Assert.Null(SearchExpression.Narrowing(SearchExpression.Parse(rows, out _), rows[1], r => false));

            var other = Rows("A B");
            Assert.Null(SearchExpression.Narrowing(SearchExpression.Parse(other, out _), new Row { Name = "X" }, r => false));
        }


        [Fact]
        public void Formula_KeepsTheBracketsOfTheRows() =>
            Assert.Equal("((A ИЛИ B)) И C", SearchExpression.FormatRows(Rows("((A |B)) C"), r => r.Name));


        [Theory]
        [InlineData("(A |B) C", 0, "(B) C")]
        [InlineData("X |(A B)", 1, "X |(B)")]
        [InlineData("A (B |C)", 2, "A (B)")]
        [InlineData("A (B) C", 1, "A C")]
        [InlineData("A |B C", 1, "A |C")]
        [InlineData("A B |C", 1, "A |C")]
        [InlineData("(A |B) C", 1, "(A) C")]
        [InlineData("A (B", 1, "A")]
        [InlineData("A) B", 0, "B")]
        public void RemovingARow_KeepsBracketsAndTheGroupConnector(string input, int index, string expected)
        {
            var rows = Rows(input);

            SearchExpression.RemoveRow(rows, index);

            Assert.Equal(expected, Text(rows));
        }


        [Theory]
        [InlineData(0, 1, 1)]
        [InlineData(2, 1, 3)]
        [InlineData(3, 1, 0)]
        [InlineData(4, 5, 5)]
        [InlineData(5, 5, 0)]
        [InlineData(9, 2, 0)]
        public void ClickOnABracketCell_AddsOneUpToTheRowCountButAtLeastThree(int current, int rows, int expected) =>
            Assert.Equal(expected, SearchExpression.NextBracketCount(current, rows));


        // «N~Задание» is a name row: a node without element properties has a name and nothing else.
        // «|» separates the alternatives, «;» the groups, «,» the names of one group.
        [Theory]
        [InlineData("C=Уровни|C=ОВ C=ОВ2", "")]
        [InlineData("N~Задание C=ОВ N=КЖ", "N~Задание,N=КЖ")]
        [InlineData("N~Задание", "N~Задание")]
        [InlineData("C=ОВ N~Задание|N~Другое|C=ОВ2 N~Задание|N~Задание C=ОВ3", "N~Задание;N~Другое")]
        public void NameGroups_NameRowsOfEachAlternativeOnceInOrderOfFirstAppearance(string alternatives, string expected)
        {
            var groups = SearchExpression.NameGroups(Alternatives(alternatives.Split('|')), IsName, term => term);

            Assert.Equal(expected, string.Join(";", groups.Select(names => string.Join(",", names))));
        }


        private static bool IsName(string term) => term.StartsWith("N");


        // Alternatives as expanded: the rows of one must all hold.
        private static List<List<string>> Alternatives(params string[] alternatives) =>
            alternatives.Select(alternative => alternative.Split(' ').ToList()).ToList();


        // The rows written back the way Rows reads them.
        private static string Text(IList<Row> rows) => string.Join(" ", rows.Select(row =>
            (row.OrWithPrevious ? "|" : "") + new string('(', row.OpenBrackets) + row.Name + new string(')', row.CloseBrackets)));


        private sealed class Row : IExpressionRow
        {
            public string Name;
            public bool OrWithPrevious { get; set; }
            public int OpenBrackets { get; set; }
            public int CloseBrackets { get; set; }
        }


        // «(A |B) C» is three rows, B joined by OR.
        private static List<Row> Rows(string input) => input.Split(' ').Select(token => new Row
        {
            Name = token.Trim('|', '(', ')'),
            OrWithPrevious = token.StartsWith("|"),
            OpenBrackets = token.Count(c => c == '('),
            CloseBrackets = token.Count(c => c == ')')
        }).ToList();


        // «AC,BC»: A and C, or B and C.
        private static string Variants(ExpressionNode<Row> node) =>
            string.Join(",", SearchExpression.Expand(node).Select(terms => string.Concat(terms.Select(row => row.Name))));
    }
}
