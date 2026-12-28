using Autodesk.Navisworks.Api;
using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;


namespace ClashManager.Helpers
{
    internal static partial class NavisSearchHelper
    {
        // Only text, integer and boolean properties get value suggestions: exact doubles and dates are not worth picking from a list.
        internal static bool SupportsSuggestions(DataProperty property)
        {
            return ToSuggestion(property?.Value) != null;
        }


        // Distinct values of one property across the model, for the value box suggestions.
        // Time-sliced like PropertyScanSession: Step(budgetMs) runs on the dispatcher so the UI stays responsive.
        internal sealed class ValueScanSession : IDisposable
        {
            public string PropertyName { get; }
            private readonly int maxValues;
            private readonly HashSet<string> values = new HashSet<string>(StringComparer.Ordinal);
            private readonly Search search;
            private readonly IEnumerator<ModelItem> items;
            // Runs inside Step only, so a parked scan is not counted.
            private readonly Stopwatch scanTime = new Stopwatch();
#if DEBUG
            private readonly Stopwatch totalTime = Stopwatch.StartNew();
#endif

            // `filters` are the clauses from GetSuggestionFilters: only items that pass them are scanned. Rows that cannot be built are skipped.
            public ValueScanSession(Document document, DataProperty property, int maxValues,
                IEnumerable<List<ConditionModel>> filters, Dictionary<string, DataProperty> propertiesByName)
            {
                PropertyName = property.Name;
                // A boolean has two values at most: stop as soon as both are seen.
                this.maxValues = property.Value.IsBoolean ? 2 : maxValues;
                search = new Search { PruneBelowMatch = false };
                try
                {
                    search.Selection.SelectAll();
                    var query = new ElementQuery();
                    var clauses = new List<List<QueryTerm>>();
                    foreach (List<ConditionModel> filter in filters)
                    {
                        // A half-typed row does not narrow the suggestions.
                        var terms = new List<QueryTerm>();
                        foreach (ConditionModel row in filter)
                        {
                            if (TryReadValue(row, propertiesByName, out var value, out _, out _)) terms.Add(new QueryTerm(row, value));
                        }

                        if (terms.Count > 0) clauses.Add(terms);
                    }

                    query.AddClauses(clauses);
                    query.Apply(search, PropertyName);
                    items = search.FindIncremental(document, false).GetEnumerator();
                }
                catch
                {
                    search.Dispose();
                    throw;
                }
            }

            // True when the scan is over (all items seen or the value cap reached).
            public bool Step(int timeBudgetMs)
            {
                long startMs = scanTime.ElapsedMilliseconds;
                scanTime.Start();
                bool finished = true;
                int itemsChecked = 0;
                while (items.MoveNext())
                {
                    // Each of these is a new native wrapper with a finalizer: free them now, not on the finalizer thread.
                    using (ModelItem item = items.Current)
                    using (var categories = item.PropertyCategories)
                    using (DataProperty property = categories.FindPropertyByName(ElementCategoryName, PropertyName)
                        ?? categories.FindPropertyByName(LegacyElementCategoryName, PropertyName))
                    using (VariantData value = property?.Value)
                    {
                        string text = ToSuggestion(value);
                        if (!string.IsNullOrEmpty(text) && values.Add(text) && values.Count >= maxValues)
                        {
                            break;
                        }
                    }

                    if ((++itemsChecked & 15) == 0 && scanTime.ElapsedMilliseconds - startMs >= timeBudgetMs)
                    {
                        finished = false;
                        break;
                    }
                }

                scanTime.Stop();
                return finished;
            }

            // Distinct values collected so far.
            public int Count => values.Count;

            public List<string> Snapshot() => values.OrderBy(value => value, StringComparer.CurrentCulture).ToList();

            public List<string> BuildResult()
            {
#if DEBUG
                LogManager.Debug(nameof(NavisSearchHelper),
                    $"Property values '{PropertyName}': distinct={values.Count}, capped={values.Count >= maxValues}, scanMs={scanTime.ElapsedMilliseconds}, elapsedMs={totalTime.ElapsedMilliseconds}.");
#endif
                return Snapshot();
            }

            public void Dispose()
            {
                items.Dispose();
                search.Dispose();
            }
        }


        // Text as the value box expects it (bool.Parse / int.Parse / DisplayString), or null when the type has no suggestions.
        private static string ToSuggestion(VariantData value)
        {
            if (value == null)
            {
                return null;
            }

            if (value.IsDisplayString)
            {
                return value.ToDisplayString();
            }

            if (value.IsInt32)
            {
                return value.ToInt32().ToString(CultureInfo.CurrentCulture);
            }

            return value.IsBoolean ? value.ToBoolean().ToString() : null;
        }


        // Whether to rebuild the open list from a scan that is still running. `found` values are collected by now,
        // `published` of them are in the list (0 before the first time), `msSinceLastPublish` counts from the scan start at first.
        internal static bool ShouldPublishPartial(int found, int published, long msSinceLastPublish)
        {
            // The first values at once, then at most twice a second: each update sorts everything found so far.
            return found > published && (published == 0 || msSinceLastPublish >= 500);
        }


        // Turns `shown` into `next` by inserting and removing: a new list would drop the highlight and reset the scroll.
        internal static void MergeSuggestions(IList<string> shown, IReadOnlyList<string> next)
        {
            for (int i = 0; i < next.Count; i++)
            {
                if (i >= shown.Count || shown[i] != next[i]) shown.Insert(i, next[i]);
            }

            while (shown.Count > next.Count) shown.RemoveAt(shown.Count - 1);
        }


        // Keep the model's sort order within each match group.
        internal static List<string> FilterSuggestions(IReadOnlyList<string> all, string typed, int maxCount)
        {
            if (maxCount <= 0) return new List<string>();
            string query = typed?.Trim();
            if (string.IsNullOrEmpty(query))
            {
                return all.Take(maxCount).ToList();
            }

            var exact = new List<string>();
            var prefixes = new List<string>();
            var contains = new List<string>();
            foreach (string value in all)
            {
                int index = value.IndexOf(query, StringComparison.CurrentCultureIgnoreCase);
                if (index < 0) continue;
                var group = index > 0 ? contains : value.Length == query.Length ? exact : prefixes;
                if (group.Count < maxCount) group.Add(value);
                if (exact.Count == maxCount) break;
            }
            return exact.Concat(prefixes).Concat(contains).Take(maxCount).ToList();
        }
    }
}
