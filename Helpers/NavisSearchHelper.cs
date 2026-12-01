using Autodesk.Navisworks.Api;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;


namespace ClashManager.Helpers
{
    internal static class NavisSearchHelper
    {
        private const string ElementCategoryName = "LcRevitData_Element";


        public static ObservableCollection<DataProperty> GetPropertyData(Document document)
        {
            if (document == null || document.Models.Count == 0)
            {
                return new ObservableCollection<DataProperty>();
            }

            Dictionary<string, DataProperty> properties = new Dictionary<string, DataProperty>(StringComparer.Ordinal);
            using (Search search = new Search())
            {
                search.PruneBelowMatch = false;
                search.SearchConditions.Add(SearchCondition.HasCategoryByName(ElementCategoryName));
                search.Selection.SelectAll();

                using (ModelItemCollection matches = search.FindAll(document, false))
                {
                    foreach (ModelItem item in matches)
                    {
                        PropertyCategory category = item.PropertyCategories.FindCategoryByName(ElementCategoryName);
                        if (category == null)
                        {
                            continue;
                        }

                        foreach (DataProperty property in category.Properties)
                        {
                            if (!properties.ContainsKey(property.Name) && SupportsComparison(property.Value))
                            {
                                properties.Add(property.Name, property);
                            }
                        }
                    }
                }
            }

            return new ObservableCollection<DataProperty>(properties.Values
                .OrderBy(property => property.DisplayName).ThenBy(property => property.Name));
        }


        public static void SearchByConditions(Document document, IEnumerable<ConditionModel> conditions,
            IEnumerable<DataProperty> properties)
        {
            Dictionary<string, DataProperty> propertiesByName = properties.ToDictionary(property => property.Name);
            List<(SearchCondition Condition, string Name)> queries = new List<(SearchCondition, string)>();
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

                queries.Add((SearchCondition.HasPropertyByName(ElementCategoryName, property.Name).CompareWith(comparison, value),
                    $"{property.DisplayName} {comparison} {condition.ConditionValue}"));
            }

            HashSet<ModelItem> allMatches = new HashSet<ModelItem>();
            List<FolderItem> folders = new List<FolderItem>();
            try
            {
                foreach (var query in queries)
                {
                    using (Search search = new Search())
                    {
                        search.PruneBelowMatch = false;
                        search.SearchConditions.Add(query.Condition);
                        search.Selection.SelectAll();
                        using (ModelItemCollection results = search.FindAll(document, false))
                        {
                            if (results.Count > 0)
                            {
                                folders.Add(CreateSelectionSet(query.Name, results));
                                allMatches.UnionWith(results);
                            }
                        }
                    }
                }

                int previousSetCount = document.SelectionSets.Value.Count;
                List<ModelItem> previousSelection = document.CurrentSelection.SelectedItems.ToList();
                List<ModelItem> visibleMatches = allMatches.Where(item => !item.IsHidden).ToList();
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
