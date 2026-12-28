using System;
using System.Collections.Generic;
using System.Linq;

namespace ClashManager.Helpers
{
    // A row of the search formula as the table shows it.
    internal interface IExpressionRow
    {
        bool OrWithPrevious { get; set; }
        int OpenBrackets { get; set; }
        int CloseBrackets { get; set; }
    }


    // A row (Children == null) or an AND / OR of at least two nodes.
    internal sealed class ExpressionNode<T> where T : class
    {
        public ExpressionNode(T row)
        {
            Row = row;
        }

        public ExpressionNode(bool isOr, List<ExpressionNode<T>> children)
        {
            IsOr = isOr;
            Children = children;
        }

        public T Row { get; }
        public bool IsOr { get; }
        public List<ExpressionNode<T>> Children { get; }
    }


    // The search formula without Navisworks types: brackets first, then AND, then OR.
    internal static class SearchExpression
    {
        // Null with the reason when the brackets do not match; null without one when there are no rows.
        // OrWithPrevious of the first row means nothing.
        public static ExpressionNode<T> Parse<T>(IList<T> rows, out string error) where T : class, IExpressionRow
        {
            error = null;
            var unclosed = new Stack<int>();
            for (int i = 0; i < rows.Count; i++)
            {
                for (int k = 0; k < rows[i].OpenBrackets; k++) unclosed.Push(i);
                for (int k = 0; k < rows[i].CloseBrackets; k++)
                {
                    if (unclosed.Count == 0)
                    {
                        error = $"Строка {i + 1}: лишняя «)».";
                        return null;
                    }

                    unclosed.Pop();
                }
            }

            if (unclosed.Count > 0)
            {
                error = $"Строка {unclosed.Peek() + 1}: не закрыта «(».";
                return null;
            }

            if (rows.Count == 0) return null;

            // A level is one pair of brackets: OR alternatives, each a list of AND parts.
            var outer = new Stack<List<List<ExpressionNode<T>>>>();
            var level = NewLevel<T>();
            for (int i = 0; i < rows.Count; i++)
            {
                // The OR of a row stands before its «(», so it belongs to the level that is still open.
                if (i > 0 && rows[i].OrWithPrevious) level.Add(new List<ExpressionNode<T>>());
                for (int k = 0; k < rows[i].OpenBrackets; k++)
                {
                    outer.Push(level);
                    level = NewLevel<T>();
                }

                level[level.Count - 1].Add(new ExpressionNode<T>(rows[i]));
                for (int k = 0; k < rows[i].CloseBrackets; k++)
                {
                    ExpressionNode<T> group = Close(level);
                    level = outer.Pop();
                    level[level.Count - 1].Add(group);
                }
            }

            return Close(level);
        }


        private static List<List<ExpressionNode<T>>> NewLevel<T>() where T : class
        {
            return new List<List<ExpressionNode<T>>> { new List<ExpressionNode<T>>() };
        }


        private static ExpressionNode<T> Close<T>(List<List<ExpressionNode<T>>> level) where T : class
        {
            return Join(true, level.Select(parts => Join(false, parts)).ToList());
        }


        // The alternatives of the formula: any one is a match, the rows of one must all hold.
        // No formula is one empty alternative.
        public static List<List<T>> Expand<T>(ExpressionNode<T> node) where T : class
        {
            if (node == null) return new List<List<T>> { new List<T>() };
            if (node.Children == null) return new List<List<T>> { new List<T> { node.Row } };
            if (node.IsOr) return node.Children.SelectMany(child => Expand(child)).ToList();

            return node.Children.Aggregate(Expand<T>(null), (variants, child) =>
                variants.SelectMany(left => Expand(child).Select(right => left.Concat(right).ToList())).ToList());
        }


        // A null from `map` drops the row: an AND keeps the rest, an OR that lost a part is dropped whole.
        public static ExpressionNode<TResult> Map<T, TResult>(ExpressionNode<T> node, Func<T, TResult> map)
            where T : class where TResult : class
        {
            if (node == null) return null;
            if (node.Children == null)
            {
                TResult row = map(node.Row);
                return row == null ? null : new ExpressionNode<TResult>(row);
            }

            var children = node.Children.Select(child => Map(child, map)).Where(child => child != null).ToList();
            if (children.Count == 0 || node.IsOr && children.Count < node.Children.Count) return null;
            return Join(node.IsOr, children);
        }


        // One node needs no AND / OR around it.
        private static ExpressionNode<T> Join<T>(bool isOr, List<ExpressionNode<T>> nodes) where T : class
        {
            return nodes.Count == 1 ? nodes[0] : new ExpressionNode<T>(isOr, nodes);
        }
    }
}
