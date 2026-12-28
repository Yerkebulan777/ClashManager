using Autodesk.Navisworks.Api;
using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;


namespace ClashManager.Helpers
{
    internal static partial class NavisSearchHelper
    {
        internal const string ElementCategoryName = "LcRevitData_Element";
        internal const string LegacyElementCategoryName = "LcRevitData";

        private static PropertyCategory FindElementCategory(ModelItem item)
        {
            var categories = item.PropertyCategories;
            return categories.FindCategoryByName(ElementCategoryName)
                ?? categories.FindCategoryByName(LegacyElementCategoryName);
        }

        // An empty name is a row with no property picked: the search rejects it, so it must not keep the scan going.
        internal static bool HasProperties<T>(IReadOnlyDictionary<string, T> found, IEnumerable<string> names)
        {
            return names.All(name => string.IsNullOrEmpty(name) || found.ContainsKey(name));
        }


        // One search for all rows: conditions are ANDed, a row with OrWithPrevious starts a new OR group (see GroupRows
        // for the rows of one property, which are bracketed instead). The saved preset is resolved here so the Navisworks folder and the UI preset list share one name.
        public static (SearchPreset Saved, List<SearchPreset> Presets, bool PresetExisted, int MatchCount) SearchByConditions(Document document, IList<ConditionModel> conditions,
            Dictionary<string, DataProperty> propertiesByName)
        {
            if (conditions.Count == 0) throw new InvalidOperationException("Добавьте условие поиска.");
            using (var search = new Search())
            {
                search.PruneBelowMatch = false;
                search.Selection.SelectAll();
                var query = new ElementQuery();
                var (rows, firstProperty, description) = BuildRows(conditions, propertiesByName, query);
                query.Apply(search);
                string legacyName = description;
                Stopwatch findTime = Stopwatch.StartNew();
                using (ModelItemCollection results = search.FindAll(document, true))
                {
                    long findMs = findTime.ElapsedMilliseconds;
                    // The preset is written before the folder is applied: exclusions read from the XML, and a
                    // failed apply heals itself when the same conditions are searched again (the reuse keeps the name).
                    var reserved = ReservedNames(document).ToList();
                    var presets = SearchPreset.Load(reserved);
                    int previousCount = presets.Count;
                    var saved = SearchPreset.Save(presets, firstProperty, rows, reserved);
                    long presetMs = findTime.ElapsedMilliseconds - findMs;
                    if (results.Count > 0)
                    {
                        ApplySearchResults(document, saved.Name, results, legacyName);
                    }
                    LogManager.Info(nameof(NavisSearchHelper),
                        $"Property search: preset='{saved.Name}', rows={rows.Count}, matches={results.Count}, findMs={findMs}, presetMs={presetMs}, applyMs={findTime.ElapsedMilliseconds - findMs}.");
                    return (saved, presets, presets.Count == previousCount, results.Count);
                }
            }
        }


        // Validates the rows, queues them in the query and returns saved copies with the type bound.
        // `description` mirrors the legacy folder title: first property, comparison and value of every row.
        private static (List<ConditionModel> Rows, string FirstProperty, string Description) BuildRows(
            IList<ConditionModel> conditions, Dictionary<string, DataProperty> propertiesByName, ElementQuery query)
        {
            var rows = new List<ConditionModel>(conditions.Count);
            var terms = new List<QueryTerm>(conditions.Count);
            var description = new StringBuilder();
            string firstProperty = null;
            foreach (var condition in conditions)
            {
                if (!TryReadValue(condition, propertiesByName, out var value, out var property, out var error))
                    throw new InvalidOperationException($"Строка {rows.Count + 1}: {error}");

                bool startsGroup = rows.Count > 0 && condition.OrWithPrevious;
                terms.Add(new QueryTerm(condition, value));
                if (rows.Count == 0) firstProperty = property.DisplayName;
                else description.Append(startsGroup ? " ИЛИ " : " И ");
                description.Append(property.DisplayName).Append(' ').Append(condition.SearchConditionComparison)
                    .Append(' ').Append(condition.ConditionValue);

                var saved = condition.Copy();
                saved.SavedValueType = property.DataType;
                rows.Add(saved);
            }

            query.AddRows(terms);
            return (rows, firstProperty, description.ToString());
        }


        // Isolated view: everything without a match is hidden, matches stay visible and selected. No preset is saved.
        public static int IsolateByConditions(Document document, IList<ConditionModel> conditions,
            Dictionary<string, DataProperty> propertiesByName)
        {
            if (conditions.Count == 0) throw new InvalidOperationException("Добавьте условие поиска.");
            using (var search = new Search())
            {
                search.PruneBelowMatch = false;
                search.Selection.SelectAll();
                var query = new ElementQuery();
                var (rows, _, _) = BuildRows(conditions, propertiesByName, query);
                query.Apply(search);
                using (ModelItemCollection results = search.FindAll(document, true))
                {
                    if (results.Count > 0)
                    {
                        ApplyIsolation(document, results);
                    }
                    LogManager.Info(nameof(NavisSearchHelper),
                        $"Isolate: rows={rows.Count}, matches={results.Count}.");
                    return results.Count;
                }
            }
        }


        // False with the reason (a fragment: callers add the row) when the row cannot be searched.
        private static bool TryReadValue(ConditionModel condition, Dictionary<string, DataProperty> propertiesByName,
            out VariantData value, out (string DisplayName, VariantDataType DataType) metadata, out string error)
        {
            value = null;
            metadata = default;
            error = null;
            if (!condition.IsValidCondition())
            {
                error = "заполните свойство, сравнение и значение.";
                return false;
            }

            if (!propertiesByName.TryGetValue(condition.SelectedDataPropertyName, out var property))
            {
                error = "свойство недоступно в текущем документе.";
                return false;
            }

            SearchConditionComparison comparison = condition.SearchConditionComparison;
            var sample = property.Value;
            if (!GetComparisons(sample).Contains(comparison))
            {
                error = "сравнение недоступно для этого свойства.";
                return false;
            }

            try
            {
                metadata = (property.DisplayName, sample.DataType);
                value = GetVariantData(metadata.DataType, condition.ConditionValue, CultureInfo.CurrentCulture);
            }
            catch (Exception ex) when (ex is FormatException || ex is OverflowException)
            {
                error = $"неверное значение для свойства «{property.DisplayName}».";
                return false;
            }

            return true;
        }

        // Repeat the complete expression per schema: (A AND B) OR (legacy A AND legacy B).
        // Alternating schemas per row would break the AND groups.
        // A search row with its parsed value.
        private sealed class QueryTerm
        {
            public QueryTerm(ConditionModel row, VariantData value)
            {
                Row = row;
                Value = value;
            }

            public ConditionModel Row { get; }
            public VariantData Value { get; }
        }

        private sealed class ElementQuery
        {
            // Any alternative is a match; the terms of one must all hold.
            private readonly List<List<QueryTerm>> alternatives = new List<List<QueryTerm>>();

            // One expression as its rows show it. Separate calls are alternatives: presets never share a bracket.
            public void AddRows(IList<QueryTerm> rows)
            {
                foreach (var group in GroupRows(rows, term => term.Row.OrWithPrevious, term => term.Row.SelectedDataPropertyName,
                    term => term.Row.StartsImportedGroup))
                    AddClauses(group);
            }

            public void AddClauses(IEnumerable<List<QueryTerm>> clauses)
            {
                alternatives.AddRange(Expand(clauses));
            }

            public void Apply(Search search, string requiredProperty = null)
            {
                Append(search, ElementCategoryName, requiredProperty);
                Append(search, LegacyElementCategoryName, requiredProperty);
            }

            private void Append(Search search, string category, string requiredProperty)
            {
                foreach (var terms in alternatives)
                {
                    var conditions = terms.Select(term =>
                    {
                        var condition = SearchCondition.HasPropertyByName(category, term.Row.SelectedDataPropertyName)
                            .CompareWith(term.Row.SearchConditionComparison, term.Value);
                        return term.Value.IsDisplayString ? condition.IgnoreStringValueCase() : condition;
                    }).ToList();
                    if (requiredProperty != null) conditions.Add(SearchCondition.HasPropertyByName(category, requiredProperty));

                    // Every alternative is its own OR group; the very first one needs no mark.
                    if (search.SearchConditions.Count > 0) conditions[0] = conditions[0].StartGroup();
                    foreach (var condition in conditions) search.SearchConditions.Add(condition);
                }
            }
        }

        internal static ModelItemCollection FindExclusions(Document document)
        {
            var timer = Stopwatch.StartNew();
            var presets = SearchPreset.Load(ReservedNames(document));
            if (presets.Count == 0)
            {
                LogManager.Info(nameof(NavisSearchHelper), "Exclusions: no saved presets.");
                return null;
            }

            using (var search = new Search())
            {
                search.Selection.SelectAll();
                // Hiding a parent hides its descendants as well.
                search.PruneBelowMatch = true;
                var query = new ElementQuery();
                int rowCount = 0;
                foreach (var (preset, rows) in SearchPreset.RowsPerPreset(presets, p => p.Rows))
                {
                    var culture = preset.CultureName == null ? CultureInfo.CurrentCulture : CultureInfo.GetCultureInfo(preset.CultureName);
                    var terms = new List<QueryTerm>(rows.Count);
                    foreach (ConditionModel row in rows)
                    {
                        if (!row.IsValidCondition())
                            throw new InvalidOperationException($"Неполное условие в заготовке «{preset.Name}».");
                        terms.Add(new QueryTerm(row, GetVariantData(row.SavedValueType, row.ConditionValue, culture)));
                    }

                    rowCount += rows.Count;
                    query.AddRows(terms);
                }

                query.Apply(search);
                var matches = search.FindAll(document, false);
                // Preset names name the document sets the hiding is expected to match, so they go into the log.
                LogManager.Info(nameof(NavisSearchHelper),
                    $"Exclusions: presets={presets.Count} [{string.Join("; ", presets.Select(p => p.Name))}], rows={rowCount}, matches={matches.Count}, elapsedMs={timer.ElapsedMilliseconds}.");
                return matches;
            }
        }


        // The filled rows that narrow `target`, as clauses that must all hold (the rows of one clause are alternatives).
        internal static List<List<ConditionModel>> GetSuggestionFilters(IList<ConditionModel> conditions, ConditionModel target)
        {
            return NarrowingRows(conditions, target, row => row.OrWithPrevious, row => row.SelectedDataPropertyName,
                    row => row.StartsImportedGroup)
                .Select(clause => clause.Where(row => row.IsValidCondition()).ToList())
                .Where(clause => clause.Count > 0)
                .ToList();
        }


        // The clauses of `target`'s OR group: other groups are alternatives to it. Rows on the same property do not
        // narrow it: «Категория = Оборудование» would leave nothing else to pick.
        internal static IEnumerable<List<T>> NarrowingRows<T>(IList<T> rows, T target, Func<T, bool> orWithPrevious,
            Func<T, string> property, Func<T, bool> startsImportedGroup)
        {
            // A row removed while its values are still loading is in no group: nothing narrows it.
            return GroupRows(rows, orWithPrevious, property, startsImportedGroup)
                .Where(group => group.Any(clause => clause.Contains(target)))
                .SelectMany(group => group)
                .Where(clause => property(clause[0]) != property(target));
        }


        // OR groups of AND clauses of alternative rows. AND binds tighter than OR, except that neighbouring rows of one
        // property joined only by OR are one clause: «Категория A, or Категория B, and Имя» is (A or B) and Имя.
        // Rows of one property that mix AND and OR (two number ranges) keep the usual precedence, and so do the sets of
        // an imported file. Generic so tests run without the Navisworks assemblies.
        internal static List<List<List<T>>> GroupRows<T>(IList<T> rows, Func<T, bool> orWithPrevious, Func<T, string> property,
            Func<T, bool> startsImportedGroup)
        {
            var groups = new List<List<List<T>>>();
            for (int start = 0, end; start < rows.Count; start = end)
            {
                bool onlyOr = true;
                for (end = start + 1; end < rows.Count && property(rows[end]) == property(rows[start])
                    && !(orWithPrevious(rows[end]) && startsImportedGroup(rows[end])); end++)
                {
                    onlyOr &= orWithPrevious(rows[end]);
                }

                List<T> run = rows.Skip(start).Take(end - start).ToList();
                foreach (List<T> clause in onlyOr ? new[] { run } : run.Select(row => new List<T> { row }))
                {
                    if (groups.Count == 0 || orWithPrevious(clause[0])) groups.Add(new List<List<T>>());
                    groups[groups.Count - 1].Add(clause);
                }
            }

            return groups;
        }


        // Every way to take one alternative from each clause (Navisworks search has no brackets).
        internal static List<List<T>> Expand<T>(IEnumerable<List<T>> clauses)
        {
            var combinations = new List<List<T>> { new List<T>() };
            foreach (List<T> clause in clauses)
            {
                combinations = combinations.SelectMany(head => clause.Select(term => new List<T>(head) { term })).ToList();
            }

            return combinations;
        }


        // Property display names shared by several properties (the same Revit parameter in different parameter groups, for example).
        internal static HashSet<string> GetAmbiguousDisplayNames(IEnumerable<DataProperty> properties)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var ambiguous = new HashSet<string>(StringComparer.Ordinal);
            foreach (DataProperty property in properties)
            {
                string name = property.DisplayName;
                if (!seen.Add(name)) ambiguous.Add(name);
            }
            return ambiguous;
        }


        // Isolate: show everything, hide what is outside the matches and select them. Manual hiding is dropped on
        // purpose (a failure leaves everything shown): parts hidden earlier inside a match would otherwise stay hidden.
        private static void ApplyIsolation(Document document, ModelItemCollection results)
        {
            var roots = new List<ModelItem>();
            for (int i = document.Models.Count - 1; i >= 0; i--)
            {
                ModelItem root = document.Models[i].RootItem;
                if (root == null || root.IsDisposed)
                {
                    LogManager.Warn(nameof(NavisSearchHelper), $"Isolate: model #{i} has no usable root item.");
                    continue;
                }

                roots.Add(root);
            }

            List<ModelItem> hidden = PlanIsolation(
                roots,
                new HashSet<ModelItem>(results),
                item => item.Parent,
                branch => branch.Children.Where(child => child != null && !child.IsDisposed));

            List<ModelItem> previousSelection = document.CurrentSelection.SelectedItems.ToList();
            try
            {
                document.CurrentSelection.CopyFrom(results);
                document.Models.ResetAllHidden();
                if (hidden.Count > 0)
                {
                    document.Models.SetHidden(hidden, true);
                }
            }
            catch
            {
                document.CurrentSelection.CopyFrom(previousSelection);
                if (hidden.Count > 0)
                {
                    document.Models.SetHidden(hidden, false);
                }

                throw;
            }
        }


        // What to hide: the roots and the neighbours of the paths to the matches. Only those paths are opened: walking
        // match-free subtrees or a match's own geometry froze Navisworks on a federated model.
        // `parent` returns null at a root; each node above the matches is climbed once.
        internal static List<T> PlanIsolation<T>(IEnumerable<T> roots, HashSet<T> matches,
            Func<T, T> parent, Func<T, IEnumerable<T>> children)
        {
            // An ancestor of some match -> whether it is itself a match or lies under one.
            var ancestors = new Dictionary<T, bool>();
            var path = new List<T>();
            foreach (T match in matches)
            {
                bool inside = false;
                path.Clear();
                for (T node = parent(match); node != null; node = parent(node))
                {
                    if (ancestors.TryGetValue(node, out inside)) break;
                    path.Add(node);
                }

                for (int i = path.Count - 1; i >= 0; i--)
                {
                    inside = inside || matches.Contains(path[i]);
                    ancestors.Add(path[i], inside);
                }
            }

            // Nothing under a match is opened: the match is already shown whole.
            return roots.Concat(ancestors.Where(node => !node.Value).SelectMany(node => children(node.Key)))
                .Where(item => !matches.Contains(item) && !ancestors.ContainsKey(item))
                .ToList();
        }


        // Saves the matches as a selection set, selects them and hides them; undoes all of it if any step fails.
        // `legacyName` is the pre-short-name folder title: folders with it are stale duplicates to remove.
        private static void ApplySearchResults(Document document, string name, ModelItemCollection results, string legacyName)
        {
            var timer = Stopwatch.StartNew();
            long Lap()
            {
                long ms = timer.ElapsedMilliseconds;
                timer.Restart();
                return ms;
            }

            using (FolderItem folder = CreateSelectionSet(name, results))
            {
                long setsMs = Lap();
                List<ModelItem> previousSelection = document.CurrentSelection.SelectedItems.ToList();
                List<ModelItem> visibleMatches = results.Where(item => !item.IsHidden).ToList();
                long stateMs = Lap();
                try
                {
                    document.CurrentSelection.CopyFrom(results);
                    long selectMs = Lap();
                    if (visibleMatches.Count > 0)
                    {
                        document.Models.SetHidden(visibleMatches, true);
                    }
                    long hideMs = Lap();
                    SaveSearchFolder(document, folder, legacyName);
                    LogManager.Info(nameof(NavisSearchHelper),
                        $"Apply search: matches={results.Count}, hidden={visibleMatches.Count}, sets={folder.Children.Count}, setsMs={setsMs}, stateMs={stateMs}, selectMs={selectMs}, hideMs={hideMs}, folderMs={Lap()}.");
                }
                catch
                {
                    document.CurrentSelection.CopyFrom(previousSelection);
                    if (visibleMatches.Count > 0)
                    {
                        document.Models.SetHidden(visibleMatches, false);
                    }

                    throw;
                }
            }
        }


        private static void SaveSearchFolder(Document document, FolderItem folder, string legacyName)
        {
            var sets = document.SelectionSets;
            var items = sets.Value;
            var matches = new List<int>();
            var stale = new List<int>();
            for (int i = 0; i < items.Count; i++)
            {
                // Search results contain only static sets, one per model.
                if (items[i] is FolderItem existing && existing.Children.Count > 0
                    && existing.Children.All(child => child is SelectionSet set && !set.HasSearch))
                {
                    if (existing.DisplayName == folder.DisplayName) matches.Add(i);
                    else if (existing.DisplayName == legacyName) stale.Add(i);
                }
            }

            if (matches.Count == 0 && stale.Count == 0)
            {
                sets.AddCopy(folder);
                return;
            }

            // Remove older duplicates from the end so the first folder keeps its position.
            var doomed = new List<int>(stale);
            if (matches.Count > 0) doomed.AddRange(matches.Skip(1));
            doomed.Sort((a, b) => b.CompareTo(a));
            var removed = new Stack<(int Index, SavedItem Copy)>();
            try
            {
                foreach (int index in doomed)
                {
                    var copy = sets.Value[index].CreateCopy();
                    try
                    {
                        int count = sets.Value.Count;
                        sets.RemoveAt(index);
                        if (sets.Value.Count == count)
                            throw new InvalidOperationException($"Не удалось удалить дубликат «{folder.DisplayName}».");
                    }
                    catch
                    {
                        copy.Dispose();
                        throw;
                    }
                    removed.Push((index, copy));
                }
                if (matches.Count > 0)
                {
                    // Removals below the first match shift it: compensate before replacing.
                    int target = matches[0] - doomed.Count(index => index < matches[0]);
                    sets.ReplaceWithCopy(target, folder);
                }
                else sets.AddCopy(folder);
            }
            catch
            {
                foreach (var item in removed)
                    sets.InsertCopy(item.Index, item.Copy);
                throw;
            }
            finally
            {
                foreach (var item in removed)
                    item.Copy.Dispose();
            }
        }

        // Document names a new preset must avoid: SaveSearchFolder replaces same-named folders and must never touch a foreign one.
        internal static IEnumerable<string> ReservedNames(Document document)
        {
            if (document == null) yield break;
            foreach (SavedItem item in document.SelectionSets.Value)
            {
                yield return item.DisplayName;
            }
        }

        private static FolderItem CreateSelectionSet(string displayName, ModelItemCollection searchResults)
        {
            FolderItem folder = new FolderItem { DisplayName = displayName };
            // Only a model's own node has a Model, so an element is grouped by the nearest such node above it.
            foreach (var group in GroupByNearest(searchResults, item => item.Parent, node => node.HasModel))
            {
                using (ModelItemCollection collection = new ModelItemCollection())
                {
                    collection.AddRange(group.Distinct());
                    folder.Children.Add(new SelectionSet(collection)
                    {
                        DisplayName = group.Key.DisplayName ?? "Элементы"
                    });
                }
            }

            return folder;
        }

        // Groups items by the nearest node at or above each that passes `isTop` (the item itself when none does).
        // `parent` returns null at a root. Each ancestor is asked once: every step up is a call into Navisworks.
        internal static IEnumerable<IGrouping<T, T>> GroupByNearest<T>(IEnumerable<T> items, Func<T, T> parent, Func<T, bool> isTop)
            where T : class
        {
            var tops = new Dictionary<T, T>();
            T TopOf(T node)
            {
                if (node == null) return null;
                if (tops.TryGetValue(node, out T top)) return top;
                top = isTop(node) ? node : TopOf(parent(node));
                tops.Add(node, top);
                return top;
            }

            return items.GroupBy(item => TopOf(item) ?? item);
        }


        private static VariantData GetVariantData(VariantDataType dataType, string value, CultureInfo culture)
        {
            switch (dataType)
            {
                case VariantDataType.Boolean:
                    return VariantData.FromBoolean(bool.Parse(value));
                case VariantDataType.Int32:
                    return VariantData.FromInt32(int.Parse(value, culture));
                case VariantDataType.DisplayString:
                    return VariantData.FromDisplayString(value);
                case VariantDataType.DateTime:
                    return VariantData.FromDateTime(DateTime.Parse(value, culture));
                case VariantDataType.Double:
                    return VariantData.FromDouble(ParseNumber(value, culture));
                case VariantDataType.DoubleLength:
                    return VariantData.FromDoubleLength(ParseNumber(value, culture));
                case VariantDataType.DoubleAngle:
                    return VariantData.FromDoubleAngle(ParseNumber(value, culture));
                case VariantDataType.DoubleArea:
                    return VariantData.FromDoubleArea(ParseNumber(value, culture));
                case VariantDataType.DoubleVolume:
                    return VariantData.FromDoubleVolume(ParseNumber(value, culture));
                default:
                    throw new FormatException("Неподдерживаемый тип свойства.");
            }
        }


        private static double ParseNumber(string value, CultureInfo culture)
        {
            double number = double.Parse(value, NumberStyles.Float, culture);
            if (double.IsNaN(number) || double.IsInfinity(number))
            {
                throw new FormatException("Требуется конечное число.");
            }

            return number;
        }


        private static bool SupportsComparison(VariantData value)
        {
            return value != null
                && (value.IsBoolean || value.IsDisplayString || value.IsAnyDouble || value.IsInt32 || value.IsDateTime);
        }

        public static List<SearchConditionComparison> GetComparisons(VariantData variantData)
        {
            if (variantData.IsBoolean)
            {
                return new List<SearchConditionComparison>
                {
                    SearchConditionComparison.Equal,
                    SearchConditionComparison.NotEqual
                };
            }

            if (variantData.IsDisplayString)
            {
                return new List<SearchConditionComparison>
                {
                    SearchConditionComparison.Equal,
                    SearchConditionComparison.NotEqual,
                    SearchConditionComparison.DisplayStringContains,
                    SearchConditionComparison.DisplayStringWildcard
                };
            }

            if (variantData.IsAnyDouble || variantData.IsInt32)
            {
                return new List<SearchConditionComparison>
                {
                    SearchConditionComparison.Equal,
                    SearchConditionComparison.NotEqual,
                    SearchConditionComparison.NumericLessThan,
                    SearchConditionComparison.NumericLessThanOrEqual,
                    SearchConditionComparison.NumericGreaterThanOrEqual,
                    SearchConditionComparison.NumericGreaterThan
                };
            }

            if (variantData.IsDateTime)
            {
                return new List<SearchConditionComparison>
                {
                    SearchConditionComparison.Equal,
                    SearchConditionComparison.NotEqual,
                    SearchConditionComparison.DateTimeWithinDay,
                    SearchConditionComparison.DateTimeWithinWeek
                };
            }

            return new List<SearchConditionComparison>();
        }
    }
}
