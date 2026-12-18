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
            private readonly Stopwatch totalTime = Stopwatch.StartNew();
            private int itemsVisited;
            private int categoryHits;
            private readonly HashSet<string> unsupportedProperties = new HashSet<string>(StringComparer.Ordinal);

            public PropertyScanSession(Document document)
            {
                if (document == null)
                {
                    LogManager.Warn(nameof(NavisSearchHelper), "Property scan: document is null.");
                    return;
                }

                LogManager.Info(nameof(NavisSearchHelper), $"Property scan start: models={document.Models.Count}, category='{ElementCategoryName}'.");
                for (int i = document.Models.Count - 1; i >= 0; i--)
                {
                    ModelItem root = document.Models[i].RootItem;
                    if (root == null || root.IsDisposed)
                    {
                        LogManager.Warn(nameof(NavisSearchHelper), $"Property scan: model #{i} has no usable root item.");
                        continue;
                    }

                    PropertyCategory rootCategory = root.PropertyCategories.FindCategoryByName(ElementCategoryName);
                    if (rootCategory != null)
                    {
                        LogManager.Info(nameof(NavisSearchHelper), $"Property scan: model #{i} '{root.DisplayName}' root has the category itself.");
                        CollectProperties(rootCategory);
                    }
                    else if (root.Children.First != null)
                    {
                        LogManager.Info(nameof(NavisSearchHelper), $"Property scan: model #{i} '{root.DisplayName}' queued for traversal.");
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
                    LogManager.Info(nameof(NavisSearchHelper),
                        $"Property scan finished: properties={properties.Count}, itemsVisited={itemsVisited}, "
                        + $"itemsWithCategory={categoryHits}, unsupportedValueProperties={unsupportedProperties.Count}, "
                        + $"elapsedMs={totalTime.ElapsedMilliseconds}.");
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

                itemsVisited++;
                PropertyCategory category = child.PropertyCategories.FindCategoryByName(ElementCategoryName);
                if (category != null)
                {
                    categoryHits++;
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
                    if (properties.ContainsKey(property.Name))
                    {
                        continue;
                    }

                    if (SupportsComparison(property.Value))
                    {
                        properties.Add(property.Name, property);
                    }
                    else
                    {
                        unsupportedProperties.Add(property.Name);
                    }
                }
            }
        }


        public static PropertyScanSession CreatePropertyScan(Document document)
        {
            return new PropertyScanSession(document);
        }


        // One search for all rows, like Find Items: conditions are ANDed, a row with OrWithPrevious starts a new OR group.
        public static void SearchByConditions(Document document, IEnumerable<ConditionModel> conditions,
            IEnumerable<DataProperty> properties)
        {
            Dictionary<string, DataProperty> propertiesByName = properties.ToDictionary(property => property.Name);
            LogManager.Info(nameof(NavisSearchHelper),
                $"Search start: availableProperties={propertiesByName.Count}, models={document.Models.Count}.");
            List<SearchCondition> queries = new List<SearchCondition>();
            StringBuilder searchName = new StringBuilder();
            foreach (ConditionModel condition in conditions)
            {
                int row = queries.Count + 1;
                if (!condition.IsValidCondition())
                {
                    throw new InvalidOperationException($"Строка {row}: заполните свойство, сравнение и значение.");
                }

                if (!propertiesByName.TryGetValue(condition.SelectedDataPropertyName, out DataProperty property))
                {
                    throw new InvalidOperationException($"Строка {row}: свойство недоступно в текущем документе.");
                }

                SearchConditionComparison comparison = condition.SearchConditionComparison;
                if (!GetComparisons(property.Value).Contains(comparison))
                {
                    throw new InvalidOperationException($"Строка {row}: сравнение недоступно для этого свойства.");
                }

                VariantData value;
                try
                {
                    value = GetVariantData(property.Value.DataType, condition.ConditionValue);
                }
                catch (Exception ex) when (ex is FormatException || ex is OverflowException)
                {
                    throw new InvalidOperationException($"Строка {row}: неверное значение для свойства «{property.DisplayName}».", ex);
                }

                LogManager.Info(nameof(NavisSearchHelper),
                    $"Search condition #{row}: property='{property.Name}', type={property.Value.DataType}, "
                    + $"comparison={comparison}, value='{condition.ConditionValue}' -> {value.DataType}.");
                SearchCondition query = SearchCondition.HasPropertyByName(ElementCategoryName, property.Name).CompareWith(comparison, value);
                if (value.IsDisplayString || value.IsIdentifierString)
                {
                    query = query.IgnoreStringValueCase();
                }

                bool startsGroup = queries.Count > 0 && condition.OrWithPrevious;
                if (startsGroup)
                {
                    query = query.StartGroup();
                }

                queries.Add(query);
                searchName.Append(queries.Count == 1 ? "" : startsGroup ? " ИЛИ " : " И ")
                    .Append($"{property.DisplayName} {comparison} {condition.ConditionValue}");
            }

            HashSet<ModelItem> allMatches = new HashSet<ModelItem>();
            List<FolderItem> folders = new List<FolderItem>();
            try
            {
                using (Search search = new Search())
                {
                    search.PruneBelowMatch = false;
                    foreach (SearchCondition query in queries)
                    {
                        search.SearchConditions.Add(query);
                    }

                    search.Selection.SelectAll();
                    Stopwatch findTime = Stopwatch.StartNew();
                    using (ModelItemCollection results = search.FindAll(document, true))
                    {
                        LogManager.Info(nameof(NavisSearchHelper),
                            $"Search '{searchName}': matches={results.Count}, elapsedMs={findTime.ElapsedMilliseconds}.");
                        if (results.Count > 0)
                        {
                            folders.Add(CreateSelectionSet(searchName.ToString(), results));
                            allMatches.UnionWith(results);
                        }
                    }
                }

                int previousSetCount = document.SelectionSets.Value.Count;
                List<ModelItem> previousSelection = document.CurrentSelection.SelectedItems.ToList();
                List<ModelItem> visibleMatches = allMatches.Where(item => !item.IsHidden).ToList();
                LogManager.Info(nameof(NavisSearchHelper),
                    $"Search apply: folders={folders.Count}, totalMatches={allMatches.Count}, visibleToHide={visibleMatches.Count}.");
                try
                {
                    foreach (FolderItem folder in folders)
                    {
                        document.SelectionSets.AddCopy(folder);
                    }

                    document.CurrentSelection.CopyFrom(allMatches);
                    if (visibleMatches.Count > 0)
                    {
                        document.Models.SetHidden(visibleMatches, true);
                    }
                }
                catch
                {
                    for (int index = document.SelectionSets.Value.Count - 1; index >= previousSetCount; index--)
                    {
                        document.SelectionSets.RemoveAt(index);
                    }

                    document.CurrentSelection.CopyFrom(previousSelection);
                    if (visibleMatches.Count > 0)
                    {
                        document.Models.SetHidden(visibleMatches, false);
                    }

                    throw;
                }
            }
            finally
            {
                foreach (FolderItem folder in folders)
                {
                    folder.Dispose();
                }
            }
        }


        // Distinct values of one property across the model, for the value box suggestions.
        // Only text, integer and boolean properties get suggestions: exact doubles and dates are not worth picking from a list.
        internal static List<string> GetPropertyValues(Document document, DataProperty property, int maxValues)
        {
            HashSet<string> values = new HashSet<string>(StringComparer.Ordinal);
            if (document == null || property?.Value == null || ToSuggestion(property.Value) == null)
            {
                return new List<string>();
            }

            Stopwatch time = Stopwatch.StartNew();
            int scanned = 0;
            using (Search search = new Search())
            {
                search.PruneBelowMatch = false;
                search.Selection.SelectAll();
                search.SearchConditions.Add(SearchCondition.HasPropertyByName(ElementCategoryName, property.Name));
                using (ModelItemCollection items = search.FindAll(document, false))
                {
                    foreach (ModelItem item in items)
                    {
                        scanned++;
                        string text = ToSuggestion(item.PropertyCategories.FindPropertyByName(ElementCategoryName, property.Name)?.Value);
                        if (!string.IsNullOrEmpty(text) && values.Add(text) && values.Count >= maxValues)
                        {
                            break;
                        }
                    }
                }
            }

            List<string> result = values.OrderBy(value => value, StringComparer.CurrentCulture).ToList();
            LogManager.Info(nameof(NavisSearchHelper),
                $"Property values '{property.Name}': distinct={result.Count}, scanned={scanned}, capped={result.Count >= maxValues}, elapsedMs={time.ElapsedMilliseconds}.");
            return result;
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


        // Which of the model's values to offer while the user has typed `typed` (empty when nothing is typed yet).
        // TODO(human): decide the matching rule: prefix vs contains, case, and how to order the result.
        internal static List<string> FilterSuggestions(IReadOnlyList<string> all, string typed, int maxCount)
        {
            return all.Take(maxCount).ToList();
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

        private static VariantData GetVariantData(VariantDataType dataType, string value)
        {
            switch (dataType)
            {
                case VariantDataType.Boolean:
                    return VariantData.FromBoolean(bool.Parse(value));
                case VariantDataType.Int32:
                    return VariantData.FromInt32(int.Parse(value, CultureInfo.CurrentCulture));
                case VariantDataType.DisplayString:
                    return VariantData.FromDisplayString(value);
                case VariantDataType.DateTime:
                    return VariantData.FromDateTime(DateTime.Parse(value, CultureInfo.CurrentCulture));
                case VariantDataType.Double:
                    return VariantData.FromDouble(ParseNumber(value));
                case VariantDataType.DoubleLength:
                    return VariantData.FromDoubleLength(ParseNumber(value));
                case VariantDataType.DoubleAngle:
                    return VariantData.FromDoubleAngle(ParseNumber(value));
                case VariantDataType.DoubleArea:
                    return VariantData.FromDoubleArea(ParseNumber(value));
                case VariantDataType.DoubleVolume:
                    return VariantData.FromDoubleVolume(ParseNumber(value));
                default:
                    throw new FormatException("Неподдерживаемый тип свойства.");
            }
        }


        private static double ParseNumber(string value)
        {
            double number = double.Parse(value, NumberStyles.Float, CultureInfo.CurrentCulture);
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
