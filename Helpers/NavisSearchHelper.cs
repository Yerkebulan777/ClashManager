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
        internal const string ElementCategoryName = "LcRevitData_Element";
        internal const string LegacyElementCategoryName = "LcRevitData";
        internal const string ElementNamePropertyName = "LcRevitPropertyElementName";

        // The category borrows its collection until its properties have been read.
        private static PropertyCategory FindElementCategory(PropertyCategoryCollection categories)
        {
            return categories.FindCategoryByName(ElementCategoryName)
                ?? categories.FindCategoryByName(LegacyElementCategoryName);
        }


        // An empty name is a row with no property picked: the search rejects it, so it must not keep the scan going.
        internal static bool HasProperties<T>(IReadOnlyDictionary<string, T> found, IEnumerable<string> names)
        {
            return names.All(name => string.IsNullOrEmpty(name) || found.ContainsKey(name));
        }


        // One search for all rows: brackets first, then AND, then OR (a row with OrWithPrevious).
        // The saved preset is resolved here so the Navisworks set and the UI preset list share one name.
        public static (SearchPreset Saved, List<SearchPreset> Presets, bool PresetExisted, int MatchCount) SearchByConditions(Document document, IList<ConditionModel> conditions,
            Dictionary<string, DataProperty> propertiesByName)
        {
            Stopwatch findTime = Stopwatch.StartNew();
            var (search, rows) = CreateSearch(conditions, propertiesByName);
            using (search)
            using (var results = search.FindAll(document, true))
            {
                long findMs = findTime.ElapsedMilliseconds;
                // The preset is written before the set is applied: exclusions read from the XML, and a
                // failed apply heals itself when the same conditions are searched again (the reuse keeps the name).
                var reserved = ReservedNames(document).ToList();
                var presets = SearchPreset.Load(reserved);
                int previousCount = presets.Count;
                var saved = SearchPreset.Save(presets, propertiesByName[rows[0].SelectedDataPropertyName].DisplayName, rows, reserved);
                long presetMs = findTime.ElapsedMilliseconds - findMs;
                if (results.Count > 0)
                {
                    ApplySearchResults(document, saved.Name, search, results, LegacyFolderName(rows, propertiesByName));
                }
                LogManager.Info(nameof(NavisSearchHelper),
                    $"Property search: preset='{saved.Name}', rows={rows.Count}, matches={results.Count}, findMs={findMs}, presetMs={presetMs}, applyMs={findTime.ElapsedMilliseconds - findMs}.");
                return (saved, presets, presets.Count == previousCount, results.Count);
            }
        }


        // The search of all rows and their saved copies with the type bound. The caller disposes the search.
        private static (Search Search, List<ConditionModel> Rows) CreateSearch(
            IList<ConditionModel> conditions, Dictionary<string, DataProperty> propertiesByName)
        {
            if (conditions.Count == 0) throw new InvalidOperationException("Добавьте условие поиска.");
            var search = new Search { PruneBelowMatch = false };
            try
            {
                search.Selection.SelectAll();
                using (var query = new ElementQuery())
                {
                    var rows = BuildRows(conditions, propertiesByName, query);
                    query.Apply(search);
                    return (search, rows);
                }
            }
            catch
            {
                search.Dispose();
                throw;
            }
        }


        // Validates the rows, adds their formula to the query and returns saved copies with the type bound.
        private static List<ConditionModel> BuildRows(
            IList<ConditionModel> conditions, Dictionary<string, DataProperty> propertiesByName, ElementQuery query)
        {
            var rows = new List<ConditionModel>(conditions.Count);
            var terms = new Dictionary<ConditionModel, QueryTerm>(conditions.Count);
            // Before the rows: the buttons must report what the formula line shows.
            var formula = SearchExpression.Parse(conditions, out string bracketError);
            if (bracketError != null) throw new InvalidOperationException(bracketError);
            foreach (var condition in conditions)
            {
                if (!TryReadValue(condition, propertiesByName, out var value, out var property, out var error))
                    throw new InvalidOperationException($"Строка {rows.Count + 1}: {error}");

                terms.Add(condition, query.CreateTerm(condition, value));

                var saved = condition.Copy();
                saved.SavedValueType = property.DataType;
                rows.Add(saved);
            }

            query.Add(SearchExpression.Map(formula, row => terms[row]));
            return rows;
        }


        // The legacy folder title: property, comparison and value of every row. Brackets keep a bracketed
        // search from taking over the folder of the same rows without them.
        private static string LegacyFolderName(List<ConditionModel> rows, Dictionary<string, DataProperty> propertiesByName)
        {
            return SearchExpression.FormatRows(rows, row =>
                $"{propertiesByName[row.SelectedDataPropertyName].DisplayName} {row.SearchConditionComparison} {row.ConditionValue}");
        }


        // Isolated view: everything without a match is hidden, matches stay visible and selected. No preset is saved.
        // `HiddenBefore` is what RestoreVisibility brings back; null when nothing matched and the view is unchanged.
        public static (int MatchCount, List<ModelItem> HiddenBefore) IsolateByConditions(Document document,
            IList<ConditionModel> conditions, Dictionary<string, DataProperty> propertiesByName)
        {
            var timer = Stopwatch.StartNew();
            var (search, rows) = CreateSearch(conditions, propertiesByName);
            using (search)
            using (var results = search.FindAll(document, true))
            {
                long findMs = timer.ElapsedMilliseconds;
                List<ModelItem> hiddenBefore = results.Count > 0 ? ApplyIsolation(document, results) : null;
                LogManager.Info(nameof(NavisSearchHelper),
                    $"Isolate: rows={rows.Count}, matches={results.Count}, hiddenBefore={hiddenBefore?.Count ?? 0}, findMs={findMs}, applyMs={timer.ElapsedMilliseconds - findMs}.");
                return (results.Count, hiddenBefore);
            }
        }


        internal static void RestoreVisibility(Document document, ICollection<ModelItem> hidden)
        {
            var timer = Stopwatch.StartNew();
            document.Models.ResetAllHidden();
            if (hidden.Count > 0)
            {
                document.Models.SetHidden(hidden, true);
            }

            LogManager.Info(nameof(NavisSearchHelper), $"Visibility set: hidden={hidden.Count}, elapsedMs={timer.ElapsedMilliseconds}.");
        }


        // Every item with its own hidden flag. A native search: walking the tree from here froze Navisworks.
        // The caller disposes the returned collection.
        internal static ModelItemCollection FindHiddenCollection(Document document)
        {
            var timer = Stopwatch.StartNew();
            using (var search = new Search())
            {
                search.Selection.SelectAll();
                search.PruneBelowMatch = false;
                search.SearchConditions.Add(SearchCondition
                    .HasPropertyByName(PropertyCategoryNames.Item, DataPropertyNames.ItemHidden)
                    .EqualValue(VariantData.FromBoolean(true)));
                ModelItemCollection hidden = search.FindAll(document, false);
                LogManager.Info(nameof(NavisSearchHelper), $"Find hidden: items={hidden.Count}, elapsedMs={timer.ElapsedMilliseconds}.");
                return hidden;
            }
        }


        private static List<ModelItem> FindHidden(Document document)
        {
            using (ModelItemCollection hidden = FindHiddenCollection(document))
            {
                return hidden.ToList();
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
            using (VariantData sample = property.Value)
            {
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
        }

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

        private sealed class ElementQuery : IDisposable
        {
            // Formula expansion can reuse a term in several alternatives. Own each value once until Apply copies it.
            private readonly List<VariantData> values = new List<VariantData>();


            public QueryTerm CreateTerm(ConditionModel row, VariantData value)
            {
                values.Add(value);
                return new QueryTerm(row, value);
            }


            public void Dispose()
            {
                foreach (VariantData value in values)
                {
                    value.Dispose();
                }

                values.Clear();
            }


            // Any alternative is a match; the terms of one must all hold.
            private readonly List<List<QueryTerm>> alternatives = new List<List<QueryTerm>>();

            // One formula; separate calls are alternatives.
            // A null formula matches everything that has the required property.
            public void Add(ExpressionNode<QueryTerm> formula)
            {
                alternatives.AddRange(SearchExpression.Expand(formula));
            }

            // Repeat the complete expression per schema: (A AND B) OR (legacy A AND legacy B).
            // Alternating schemas per row would break the AND groups.
            public void Apply(Search search, string requiredProperty = null)
            {
                Append(search, alternatives, ElementCategoryName, requiredProperty);
                Append(search, alternatives, LegacyElementCategoryName, requiredProperty);

                // A node without element properties (a solid of a family nested in another one, a group node of the
                // tree) has its name in Item only, so the rows above never see it. Its name is all it has: for such
                // nodes the name rows alone are one more OR alternative. The document set is this search and has
                // to find them in any file by itself.
                foreach (var names in SearchExpression.NameGroups(alternatives, IsNodeName, term =>
                    term.Row.SearchConditionComparison + "\u0001" + term.Row.ConditionValue))
                {
                    var conditions = names.Select(term => SearchCondition
                        .HasPropertyByName(PropertyCategoryNames.Item, DataPropertyNames.ItemName)
                        .CompareWith(term.Row.SearchConditionComparison, term.Value).IgnoreStringValueCase()).ToList();
                    conditions.Add(SearchCondition.HasCategoryByName(ElementCategoryName).Negate());
                    conditions.Add(SearchCondition.HasCategoryByName(LegacyElementCategoryName).Negate());
                    AddOrGroup(search, conditions);
                }
            }

            // The element name is what a node without element properties is called. A negated name would name
            // nearly every node, so it stays with the elements.
            private static bool IsNodeName(QueryTerm term)
            {
                var comparison = term.Row.SearchConditionComparison;
                return term.Row.SelectedDataPropertyName == ElementNamePropertyName && term.Value.IsDisplayString
                    && (comparison == SearchConditionComparison.Equal || comparison == SearchConditionComparison.DisplayStringContains
                        || comparison == SearchConditionComparison.DisplayStringWildcard);
            }

            private static void Append(Search search, List<List<QueryTerm>> choices, string category, string requiredProperty)
            {
                foreach (var terms in choices)
                {
                    var conditions = terms.Select(term =>
                    {
                        var condition = SearchCondition.HasPropertyByName(category, term.Row.SelectedDataPropertyName)
                            .CompareWith(term.Row.SearchConditionComparison, term.Value);
                        return term.Value.IsDisplayString ? condition.IgnoreStringValueCase() : condition;
                    }).ToList();
                    if (requiredProperty != null) conditions.Add(SearchCondition.HasPropertyByName(category, requiredProperty));

                    AddOrGroup(search, conditions);
                }
            }

            // Every alternative is its own OR group; the very first one needs no mark.
            private static void AddOrGroup(Search search, List<SearchCondition> conditions)
            {
                if (search.SearchConditions.Count > 0) conditions[0] = conditions[0].StartGroup();
                foreach (var condition in conditions) search.SearchConditions.Add(condition);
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

            // Hiding a parent hides its descendants as well.
            using (var search = CreatePresetSearch(presets, pruneBelowMatch: true))
            {
                var matches = search.FindAll(document, false);
                // Preset names name the document sets the hiding is expected to match, so they go into the log.
                LogManager.Info(nameof(NavisSearchHelper),
                    $"Exclusions: presets={presets.Count} [{string.Join("; ", presets.Select(p => p.Name))}], rows={presets.Sum(p => p.Rows.Count)}, matches={matches.Count}, elapsedMs={timer.ElapsedMilliseconds}.");
                return matches;
            }
        }


        // One search for any of the presets. The caller disposes it.
        private static Search CreatePresetSearch(IEnumerable<SearchPreset> presets, bool pruneBelowMatch)
        {
            var search = new Search { PruneBelowMatch = pruneBelowMatch };
            try
            {
                search.Selection.SelectAll();
                using (var query = new ElementQuery())
                {
                    foreach (var (preset, rows) in SearchPreset.RowsPerPreset(presets, p => p.Rows))
                    {
                        var culture = preset.CultureName == null ? CultureInfo.CurrentCulture : CultureInfo.GetCultureInfo(preset.CultureName);
                        if (rows.Any(row => !row.IsValidCondition()))
                            throw new InvalidOperationException($"Неполное условие в заготовке «{preset.Name}».");

                        var formula = SearchExpression.Parse(rows, out string error);
                        if (error != null) throw new InvalidOperationException($"Заготовка «{preset.Name}»: {error}");
                        query.Add(SearchExpression.Map(formula, row =>
                            query.CreateTerm(row, GetVariantData(row.SavedValueType, row.ConditionValue, culture))));
                    }

                    query.Apply(search);
                }

                return search;
            }
            catch
            {
                search.Dispose();
                throw;
            }
        }


        // Changed models are searched again. A pane that is only shown again applies the presets to files it has
        // not seen: hiding once more would undo what the user has shown since.
        internal static bool ShouldApplyPresets(IReadOnlyList<string> appliedFiles, IReadOnlyList<string> currentFiles,
            bool modelsChanged)
        {
            return currentFiles.Count > 0
                && (modelsChanged || currentFiles.Except(appliedFiles, StringComparer.OrdinalIgnoreCase).Any());
        }


        // New and reloaded models: every saved preset gets its search set and its matches are hidden.
        // A set already named as the preset is left alone: it may be the user's own.
        internal static void ApplyPresets(Document document, bool hide = true)
        {
            var timer = Stopwatch.StartNew();
            var taken = new HashSet<string>(ReservedNames(document), StringComparer.OrdinalIgnoreCase);
            int added = 0;
            foreach (SearchPreset preset in SearchPreset.Load())
            {
                if (taken.Contains(preset.Name)) continue;
                using (var search = CreatePresetSearch(new[] { preset }, pruneBelowMatch: false))
                using (var set = new SelectionSet(search) { DisplayName = preset.Name })
                {
                    document.SelectionSets.AddCopy(set);
                    added++;
                }
            }

            int hidden = 0;
            if (hide)
            {
                using (var matches = FindExclusions(document))
                {
                    hidden = matches?.Count ?? 0;
                    if (hidden > 0) document.Models.SetHidden(matches, true);
                }
            }

            LogManager.Info(nameof(NavisSearchHelper),
                $"Presets applied: setsAdded={added}, hidden={hidden}, elapsedMs={timer.ElapsedMilliseconds}.");
        }


        // What must hold together with `target`'s row; null when nothing does or the brackets do not match.
        // Unfilled rows and rows on the same property do not narrow it: «Категория = Оборудование» would leave
        // nothing else to pick.
        internal static ExpressionNode<ConditionModel> GetSuggestionFilter(IList<ConditionModel> conditions, ConditionModel target)
        {
            return SearchExpression.Narrowing(SearchExpression.Parse(conditions, out _), target,
                row => !row.IsValidCondition() || row.SelectedDataPropertyName == target.SelectedDataPropertyName);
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
        // purpose: parts hidden earlier inside a match would otherwise stay hidden. Returns what was hidden before.
        private static List<ModelItem> ApplyIsolation(Document document, ModelItemCollection results)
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

            List<ModelItem> hiddenBefore = FindHidden(document);
            List<ModelItem> previousSelection = document.CurrentSelection.SelectedItems.ToList();
            try
            {
                document.CurrentSelection.CopyFrom(results);
                RestoreVisibility(document, hidden);
            }
            catch
            {
                document.CurrentSelection.CopyFrom(previousSelection);
                RestoreVisibility(document, hiddenBefore);
                throw;
            }

            return hiddenBefore;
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


        // Saves the search as a search set, selects its matches and hides them; undoes all of it if any step fails.
        // Only ever a search set (a SelectionSet of the Search, HasSearch), never a static set of the found items
        // or a folder of them: the set has to find the elements in any file by itself. What it does not find is
        // fixed in the search, not in the way it is saved.
        // `legacyName` is the pre-short-name folder title: folders with it are stale duplicates to remove.
        private static void ApplySearchResults(Document document, string name, Search search, ModelItemCollection results, string legacyName)
        {
            var timer = Stopwatch.StartNew();
            long Lap()
            {
                long ms = timer.ElapsedMilliseconds;
                timer.Restart();
                return ms;
            }

            using (var set = new SelectionSet(search) { DisplayName = name })
            {
                long setMs = Lap();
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
                    SaveSearchSet(document, set, legacyName);
                    LogManager.Info(nameof(NavisSearchHelper),
                        $"Apply search: matches={results.Count}, hidden={visibleMatches.Count}, setMs={setMs}, stateMs={stateMs}, selectMs={selectMs}, hideMs={hideMs}, saveMs={Lap()}.");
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


        // Puts the set where the one of the same name stood; older entries under the legacy name go away.
        private static void SaveSearchSet(Document document, SelectionSet set, string legacyName)
        {
            var items = document.SelectionSets.Value;
            var matches = new List<int>();
            var stale = new List<int>();
            for (int i = 0; i < items.Count; i++)
            {
                if (!IsSavedSearch(items[i])) continue;
                if (items[i].DisplayName == set.DisplayName) matches.Add(i);
                else if (items[i].DisplayName == legacyName) stale.Add(i);
            }

            SelectionSetWriter.Replace(document, set, matches, stale);
        }


        // What a search saved before: a search set, or the folder of static sets, one per model, of older versions.
        private static bool IsSavedSearch(SavedItem item)
        {
            if (item is SelectionSet set) return set.HasSearch;
            return item is FolderItem folder && folder.Children.Count > 0
                && folder.Children.All(child => child is SelectionSet childSet && !childSet.HasSearch);
        }

        // Document names a new preset must avoid: SaveSearchSet replaces same-named sets and must never touch a foreign one.
        internal static IEnumerable<string> ReservedNames(Document document)
        {
            if (document == null) yield break;
            foreach (SavedItem item in document.SelectionSets.Value)
            {
                yield return item.DisplayName;
            }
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
