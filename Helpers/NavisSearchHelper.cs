using Autodesk.Navisworks.Api;
using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;


namespace ClashManager.Helpers
{
    internal static class NavisSearchHelper
    {
        internal const string ElementCategoryName = "LcRevitData_Element";
        internal const string LegacyElementCategoryName = "LcRevitData";

        private static PropertyCategory FindElementCategory(ModelItem item)
        {
            var categories = item.PropertyCategories;
            return categories.FindCategoryByName(ElementCategoryName)
                ?? categories.FindCategoryByName(LegacyElementCategoryName);
        }

        private const int MaxDistinctMatchedSamplesPerContainer = 8;
        private const int MaxHomogeneousSamplesPerContainer = 2;
        private const int MaxMatchedInspectedPerContainer = 32;
        private const int MaxNonMatchingLeavesPerContainer = 8;


        internal sealed class PropertyScanSession : IDisposable
        {
            private sealed class ContainerFrame : IDisposable
            {
                public IEnumerator<ModelItem> Children { get; }
                public bool CanEarlyBreak { get; }
                public int MatchedSamples;
                public int MatchedInspected;
                public int SameNameMatches;
                public int NonMatchingLeaves;
                public string FirstMatchedName;
                public HashSet<string> SeenNames;

                public ContainerFrame(ModelItem container)
                {
                    Children = container.Children.GetEnumerator();
                    CanEarlyBreak = !container.HasModel && !container.IsLayer;
                }

                public void Dispose()
                {
                    Children.Dispose();
                }
            }

            private readonly Stack<ModelItem> pendingContainers = new Stack<ModelItem>();
            private readonly Dictionary<string, DataProperty> properties = new Dictionary<string, DataProperty>(StringComparer.Ordinal);
            private ContainerFrame activeFrame;

            public PropertyScanSession(Document document)
            {
                if (document == null)
                {
                    LogManager.Warn(nameof(NavisSearchHelper), "Property scan: document is null.");
                    return;
                }

                for (int i = document.Models.Count - 1; i >= 0; i--)
                {
                    ModelItem root = document.Models[i].RootItem;
                    if (root == null || root.IsDisposed)
                    {
                        LogManager.Warn(nameof(NavisSearchHelper), $"Property scan: model #{i} has no usable root item.");
                        continue;
                    }

                    PropertyCategory rootCategory = FindElementCategory(root);
                    if (rootCategory != null)
                    {
                        CollectProperties(rootCategory);
                    }
                    else if (root.Children.First != null)
                    {
                        pendingContainers.Push(root);
                    }
                    else
                    {
                        LogManager.Warn(nameof(NavisSearchHelper), $"Property scan: model #{i} '{root.DisplayName}' has no category and no children.");
                    }
                }
            }

            public bool Step(int timeBudgetMs)
            {
                Stopwatch stopwatch = timeBudgetMs > 0 ? Stopwatch.StartNew() : null;
                int itemsChecked = 0;

                while (activeFrame != null || pendingContainers.Count > 0)
                {
                    if (activeFrame == null)
                    {
                        ModelItem container = pendingContainers.Pop();
                        if (container == null || container.IsDisposed)
                        {
                            continue;
                        }

                        activeFrame = new ContainerFrame(container);
                    }

                    if (!AdvanceActiveFrame())
                    {
                        activeFrame.Dispose();
                        activeFrame = null;
                    }

                    if (stopwatch != null && (++itemsChecked & 15) == 0 && stopwatch.ElapsedMilliseconds >= timeBudgetMs)
                    {
                        break;
                    }
                }

                bool finished = activeFrame == null && pendingContainers.Count == 0;
                if (finished)
                {
                    if (properties.Count == 0)
                        LogManager.Warn(nameof(NavisSearchHelper), $"Property scan: no supported properties in {ElementCategoryName} or {LegacyElementCategoryName}.");
                    else
                        LogManager.Info(nameof(NavisSearchHelper), $"Property scan finished: properties={properties.Count}.");
                }

                return finished;
            }

            public ObservableCollection<DataProperty> BuildResult()
            {
                return new ObservableCollection<DataProperty>(properties.Values
                    .OrderBy(property => property.DisplayName, StringComparer.CurrentCulture)
                    .ThenBy(property => property.Name, StringComparer.CurrentCulture));
            }

            public void Dispose()
            {
                activeFrame?.Dispose();
                activeFrame = null;
                pendingContainers.Clear();
            }

            private bool AdvanceActiveFrame()
            {
                if (!activeFrame.Children.MoveNext())
                {
                    return false;
                }

                ModelItem child = activeFrame.Children.Current;
                if (child == null || child.IsDisposed)
                {
                    return true;
                }

                PropertyCategory category = FindElementCategory(child);
                if (category != null)
                {
                    activeFrame.MatchedInspected++;
                    string displayName = child.DisplayName ?? string.Empty;

                    if (activeFrame.MatchedSamples == 0)
                    {
                        CollectProperties(category);
                        activeFrame.FirstMatchedName = displayName;
                        activeFrame.MatchedSamples = 1;
                        activeFrame.SameNameMatches = 1;
                    }
                    else if (activeFrame.SeenNames == null
                        && string.Equals(displayName, activeFrame.FirstMatchedName, StringComparison.Ordinal))
                    {
                        if (activeFrame.SameNameMatches < MaxHomogeneousSamplesPerContainer)
                        {
                            CollectProperties(category);
                            activeFrame.SameNameMatches++;
                        }
                        else if (activeFrame.CanEarlyBreak)
                        {
                            // Homogeneous Revit Type container: sibling instances share the same schema.
                            return false;
                        }
                    }
                    else
                    {
                        if (activeFrame.SeenNames == null)
                        {
                            activeFrame.SeenNames = new HashSet<string>(StringComparer.Ordinal) { activeFrame.FirstMatchedName };
                        }

                        if (activeFrame.SeenNames.Add(displayName))
                        {
                            CollectProperties(category);
                            activeFrame.MatchedSamples++;
                        }
                    }

                    if (activeFrame.CanEarlyBreak
                        && (activeFrame.MatchedSamples >= MaxDistinctMatchedSamplesPerContainer
                            || activeFrame.MatchedInspected >= MaxMatchedInspectedPerContainer))
                    {
                        return false;
                    }

                    return true;
                }

                if (child.Children.First != null)
                {
                    pendingContainers.Push(child);
                }
                else if (activeFrame.CanEarlyBreak
                    && ++activeFrame.NonMatchingLeaves >= MaxNonMatchingLeavesPerContainer
                    && activeFrame.MatchedSamples == 0)
                {
                    // Skip large flat geometry-leaf containers that have no Revit element data.
                    return false;
                }

                return true;
            }

            private void CollectProperties(PropertyCategory category)
            {
                foreach (DataProperty property in category.Properties)
                {
                    string name = property.Name;
                    if (!properties.ContainsKey(name) && SupportsComparison(property.Value))
                    {
                        properties.Add(name, property);
                    }
                }
            }
        }


        public static PropertyScanSession CreatePropertyScan(Document document)
        {
            return new PropertyScanSession(document);
        }


        // One search for all rows, like Find Items: conditions are ANDed, a row with OrWithPrevious starts a new OR group.
        public static (List<ConditionModel> Rows, string FirstProperty, int MatchCount) SearchByConditions(Document document, IList<ConditionModel> conditions,
            Dictionary<string, DataProperty> propertiesByName)
        {
            if (conditions.Count == 0) throw new InvalidOperationException("Добавьте условие поиска.");
            var rows = new List<ConditionModel>(conditions.Count);
            var description = new StringBuilder();
            string firstProperty = null;
            using (var search = new Search())
            {
                search.PruneBelowMatch = false;
                search.Selection.SelectAll();
                var query = new ElementQuery();
                foreach (var condition in conditions)
                {
                    if (!TryReadValue(condition, propertiesByName, out var value, out var property, out var error))
                        throw new InvalidOperationException($"Строка {rows.Count + 1}: {error}");

                    bool startsGroup = rows.Count > 0 && condition.OrWithPrevious;
                    query.Add(condition, value, startsGroup);
                    if (rows.Count == 0) firstProperty = property.DisplayName;
                    else description.Append(startsGroup ? " ИЛИ " : " И ");
                    description.Append(property.DisplayName).Append(' ').Append(condition.SearchConditionComparison)
                        .Append(' ').Append(condition.ConditionValue);

                    var saved = condition.Copy();
                    saved.SavedValueType = property.DataType;
                    rows.Add(saved);
                }

                query.Apply(search);
                string searchName = description.ToString();
                Stopwatch findTime = Stopwatch.StartNew();
                using (ModelItemCollection results = search.FindAll(document, true))
                {
                    long findMs = findTime.ElapsedMilliseconds;
                    if (results.Count > 0)
                    {
                        ApplySearchResults(document, searchName, results);
                    }
                    LogManager.Info(nameof(NavisSearchHelper),
                        $"Property search: rows={rows.Count}, matches={results.Count}, findMs={findMs}, applyMs={findTime.ElapsedMilliseconds - findMs}.");
                    return (rows, firstProperty, results.Count);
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
        private sealed class ElementQuery
        {
            private readonly List<(ConditionModel Row, VariantData Value, bool StartGroup)> terms =
                new List<(ConditionModel, VariantData, bool)>();

            public void Add(ConditionModel row, VariantData value, bool startGroup = false)
            {
                terms.Add((row, value, startGroup));
            }

            public void Apply(Search search, string requiredProperty = null)
            {
                Append(search, ElementCategoryName, false, requiredProperty);
                Append(search, LegacyElementCategoryName, true, requiredProperty);
            }

            private void Append(Search search, string category, bool startGroup, string requiredProperty)
            {
                foreach (var term in terms)
                {
                    var condition = SearchCondition.HasPropertyByName(category, term.Row.SelectedDataPropertyName)
                        .CompareWith(term.Row.SearchConditionComparison, term.Value);
                    if (term.Value.IsDisplayString) condition = condition.IgnoreStringValueCase();
                    search.SearchConditions.Add(startGroup || term.StartGroup ? condition.StartGroup() : condition);
                    startGroup = false;
                }

                if (requiredProperty != null)
                {
                    var condition = SearchCondition.HasPropertyByName(category, requiredProperty);
                    search.SearchConditions.Add(startGroup ? condition.StartGroup() : condition);
                }
            }
        }

        internal static ModelItemCollection FindExclusions(Document document)
        {
            var timer = Stopwatch.StartNew();
            var presets = SearchPreset.Load();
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
                var groups = SearchPreset.Combine(presets, p => p.Rows, r => r.OrWithPrevious);
                foreach (var (preset, row, startGroup) in groups)
                {
                    rowCount++;
                    if (!row.IsValidCondition())
                        throw new InvalidOperationException($"Неполное условие в заготовке «{preset.Name}».");
                    var culture = preset.CultureName == null ? CultureInfo.CurrentCulture : CultureInfo.GetCultureInfo(preset.CultureName);
                    var value = GetVariantData(row.SavedValueType, row.ConditionValue, culture);
                    query.Add(row, value, startGroup);
                }

                query.Apply(search);
                var matches = search.FindAll(document, false);
                LogManager.Info(nameof(NavisSearchHelper),
                    $"Exclusions: presets={presets.Count}, rows={rowCount}, matches={matches.Count}, elapsedMs={timer.ElapsedMilliseconds}.");
                return matches;
            }
        }


        // The other filled rows of `target`'s AND group: a row with OrWithPrevious starts a new group, rows of other groups are alternatives to it.
        internal static List<ConditionModel> GetSuggestionFilters(IList<ConditionModel> conditions, ConditionModel target)
        {
            int first = conditions.IndexOf(target);
            int last = first;
            while (first > 0 && !conditions[first].OrWithPrevious)
            {
                first--;
            }

            while (last + 1 < conditions.Count && !conditions[last + 1].OrWithPrevious)
            {
                last++;
            }

            return conditions.Skip(first).Take(last - first + 1).Where(row => row != target && row.IsValidCondition()).ToList();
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


        // Saves the matches as a selection set, selects them and hides them; undoes all of it if any step fails.
        private static void ApplySearchResults(Document document, string name, ModelItemCollection results)
        {
            using (FolderItem folder = CreateSelectionSet(name, results))
            {
                List<ModelItem> previousSelection = document.CurrentSelection.SelectedItems.ToList();
                List<ModelItem> visibleMatches = results.Where(item => !item.IsHidden).ToList();
                try
                {
                    document.CurrentSelection.CopyFrom(results);
                    if (visibleMatches.Count > 0)
                    {
                        document.Models.SetHidden(visibleMatches, true);
                    }
                    SaveSearchFolder(document, folder);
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


        private static void SaveSearchFolder(Document document, FolderItem folder)
        {
            var sets = document.SelectionSets;
            var items = sets.Value;
            var matches = new List<int>();
            for (int i = 0; i < items.Count; i++)
            {
                // Search results contain only static sets, one per model.
                if (items[i] is FolderItem existing && existing.DisplayName == folder.DisplayName
                    && existing.Children.Count > 0
                    && existing.Children.All(child => child is SelectionSet set && !set.HasSearch))
                    matches.Add(i);
            }

            if (matches.Count == 0)
            {
                sets.AddCopy(folder);
                return;
            }

            // Remove older duplicates from the end so the first folder keeps its position.
            var removed = new Stack<(int Index, SavedItem Copy)>();
            try
            {
                for (int i = matches.Count - 1; i > 0; i--)
                {
                    int index = matches[i];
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
                sets.ReplaceWithCopy(matches[0], folder);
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
#if DEBUG
            private readonly Stopwatch totalTime = Stopwatch.StartNew();
#endif

            // `filters` are the rows above the value box: only items that pass them are scanned. Rows that cannot be built are skipped.
            public ValueScanSession(Document document, DataProperty property, int maxValues,
                IEnumerable<ConditionModel> filters, Dictionary<string, DataProperty> propertiesByName)
            {
                PropertyName = property.Name;
                // A boolean has two values at most: stop as soon as both are seen.
                this.maxValues = property.Value.IsBoolean ? 2 : maxValues;
                search = new Search { PruneBelowMatch = false };
                try
                {
                    search.Selection.SelectAll();
                    var query = new ElementQuery();
                    foreach (ConditionModel filter in filters)
                    {
                        // A half-typed row does not narrow the suggestions.
                        if (TryReadValue(filter, propertiesByName, out var value, out _, out _))
                        {
                            query.Add(filter, value);
                        }
                    }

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
                Stopwatch stopwatch = Stopwatch.StartNew();
                int itemsChecked = 0;
                while (items.MoveNext())
                {
                    var categories = items.Current.PropertyCategories;
                    var property = categories.FindPropertyByName(ElementCategoryName, PropertyName)
                        ?? categories.FindPropertyByName(LegacyElementCategoryName, PropertyName);
                    string text = ToSuggestion(property?.Value);
                    if (!string.IsNullOrEmpty(text) && values.Add(text) && values.Count >= maxValues)
                    {
                        return true;
                    }

                    if ((++itemsChecked & 15) == 0 && stopwatch.ElapsedMilliseconds >= timeBudgetMs)
                    {
                        return false;
                    }
                }

                return true;
            }

            public List<string> BuildResult()
            {
#if DEBUG
                LogManager.Debug(nameof(NavisSearchHelper),
                    $"Property values '{PropertyName}': distinct={values.Count}, capped={values.Count >= maxValues}, elapsedMs={totalTime.ElapsedMilliseconds}.");
#endif
                return values.OrderBy(value => value, StringComparer.CurrentCulture).ToList();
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


        private static FolderItem CreateSelectionSet(string displayName, ModelItemCollection searchResults)
        {
            FolderItem folder = new FolderItem { DisplayName = displayName };
            foreach (var group in searchResults.GroupBy(item => item.Model?.Guid ?? Guid.Empty))
            {
                ModelItem first = group.First();
                using (ModelItemCollection collection = new ModelItemCollection())
                {
                    collection.AddRange(group.Distinct());
                    folder.Children.Add(new SelectionSet(collection)
                    {
                        DisplayName = first.Model?.RootItem?.DisplayName ?? first.DisplayName ?? "Элементы"
                    });
                }
            }

            return folder;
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
