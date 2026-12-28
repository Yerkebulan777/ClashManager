using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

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
        // shortcut: the alternatives multiply with every AND of ORs; cap them if formulas grow past a few groups.
        public static List<List<T>> Expand<T>(ExpressionNode<T> node) where T : class
        {
            if (node == null) return new List<List<T>> { new List<T>() };
            if (node.Children == null) return new List<List<T>> { new List<T> { node.Row } };
            if (node.IsOr) return node.Children.SelectMany(child => Expand(child)).ToList();

            return node.Children.Aggregate(Expand<T>(null), (variants, child) =>
                variants.SelectMany(left => Expand(child).Select(right => left.Concat(right).ToList())).ToList());
        }


        // The name rows of every alternative that has any, once per distinct set and in order of first appearance.
        // A node without element properties (a solid of a family nested in another one, a group node of the tree)
        // has its name in Item only, so those rows are searched again for such nodes, apart from the other rows.
        public static List<List<T>> NameGroups<T>(IEnumerable<List<T>> alternatives, Func<T, bool> isName, Func<T, string> nameKey)
        {
            var groups = new List<List<T>>();
            var seen = new HashSet<string>();
            foreach (List<T> alternative in alternatives)
            {
                List<T> names = alternative.Where(isName).ToList();
                if (names.Count == 0) continue;

                if (seen.Add(string.Join("\u0001", names.Select(nameKey)))) groups.Add(names);
            }

            return groups;
        }


        // What must hold together with `target`, from the ANDs on the way to it; null when nothing does.
        public static ExpressionNode<T> Narrowing<T>(ExpressionNode<T> root, T target, Func<T, bool> excluded) where T : class
        {
            var required = new List<ExpressionNode<T>>();
            bool found = CollectRequired(root, target, row => excluded(row) ? null : row, required);
            return found && required.Count > 0 ? Join(false, required) : null;
        }


        // True when the target is under the node.
        private static bool CollectRequired<T>(ExpressionNode<T> node, T target, Func<T, T> keep, List<ExpressionNode<T>> required) where T : class
        {
            if (node == null) return false;
            if (node.Children == null) return ReferenceEquals(node.Row, target);

            int index = node.Children.FindIndex(child => CollectRequired(child, target, keep, required));
            if (index < 0) return false;
            if (!node.IsOr)
            {
                required.AddRange(node.Children.Where((child, i) => i != index)
                    .Select(child => Map(child, keep)).Where(child => child != null));
            }

            return true;
        }


        // The formula as it is searched: brackets only around an OR inside an AND.
        public static string Format<T>(ExpressionNode<T> node, Func<T, string> text) where T : class
        {
            if (node.Children == null) return text(node.Row);
            return string.Join(node.IsOr ? " ИЛИ " : " И ", node.Children.Select(child =>
                !node.IsOr && child.IsOr ? $"({Format(child, text)})" : Format(child, text)));
        }


        // The formula as the user wrote it: the brackets of the rows.
        public static string FormatRows<T>(IList<T> rows, Func<T, string> text) where T : IExpressionRow
        {
            var formula = new StringBuilder();
            for (int i = 0; i < rows.Count; i++)
            {
                if (i > 0) formula.Append(rows[i].OrWithPrevious ? " ИЛИ " : " И ");
                formula.Append('(', rows[i].OpenBrackets).Append(text(rows[i])).Append(')', rows[i].CloseBrackets);
            }

            return formula.ToString();
        }


        // Removes a row and hands its unpaired brackets to the neighbours. The neighbours change first,
        // so a list that raises events is consistent after its last one.
        public static void RemoveRow<T>(IList<T> rows, int index) where T : class, IExpressionRow
        {
            T removed = rows[index];
            int pairs = Math.Min(removed.OpenBrackets, removed.CloseBrackets);
            int open = removed.OpenBrackets - pairs;
            int close = removed.CloseBrackets - pairs;
            if (close > 0 && index > 0) rows[index - 1].CloseBrackets += close;
            if (index + 1 < rows.Count)
            {
                T next = rows[index + 1];
                if (open > 0)
                {
                    // The next row now opens the group, so it takes over how the group is joined.
                    next.OpenBrackets += open;
                    next.OrWithPrevious = removed.OrWithPrevious;
                }
                else if (removed.OrWithPrevious && close == 0)
                {
                    next.OrWithPrevious = true;
                }
            }

            rows.RemoveAt(index);
        }


        // A click on a bracket cell: one more, empty again past the number of rows (but never fewer than three).
        public static int NextBracketCount(int current, int rows)
        {
            return current >= Math.Max(3, rows) ? 0 : current + 1;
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
