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
