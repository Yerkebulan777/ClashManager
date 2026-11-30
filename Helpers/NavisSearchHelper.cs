using Autodesk.Navisworks.Api;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Forms;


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

        public static void SearchByDisplayName(in Document document, string displayName)
        {
            StringBuilder output = new StringBuilder(1000);

            IWin32Window owner = Autodesk.Navisworks.Api.Application.Gui.MainWindow;

            DateTime start = DateTime.Now;

            //Create a new search
            Search search = new Search();

            search.SearchConditions.Add(SearchCondition.HasCategoryByName(PropertyCategoryNames.Geometry));

            //...and not hidden
            search.SearchConditions.Add(SearchCondition.HasPropertyByName(PropertyCategoryNames.Item, DataPropertyNames.ItemHidden).EqualValue(VariantData.FromBoolean(false)));

            //...adding property
            search.SearchConditions.Add(SearchCondition.HasPropertyByName(PropertyCategoryNames.Item, DataPropertyNames.ItemName).DisplayStringContains(displayName).IgnoreStringValueCase());

            //set the selection to everything
            search.Selection.SelectAll();

            search.Locations = SearchLocations.DescendantsAndSelf;

            //get the resulting collection by applying this search
            ModelItemCollection searchResults = search.FindAll(document, false);

            DateTime end = DateTime.Now;
            DateTime taken = new DateTime(end.Ticks - start.Ticks);
            _ = output.AppendLine($"{taken:mm:ss.fff} to find {searchResults.Count}");
            if (MessageBox.Show(owner, output.ToString()) == DialogResult.OK && searchResults.Count > 0)
            {
                Autodesk.Navisworks.Api.Application.ActiveDocument.CurrentSelection.CopyFrom(searchResults);
            }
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

        private static object GetPropertyValue(DataProperty property)
        {
            object obj = null;
            switch (property.Value.DataType)
            {
                case VariantDataType.Boolean:
                    obj = property.Value.ToBoolean();
                    break;
                case VariantDataType.DateTime:
                    obj = property.Value.ToDateTime();
                    break;
                case VariantDataType.DisplayString:
                    obj = property.Value.ToDisplayString();
                    break;
                case VariantDataType.Double:
                    obj = property.Value.ToDouble();
                    break;
                case VariantDataType.DoubleAngle:
                    obj = property.Value.ToDoubleAngle();
                    break;
                case VariantDataType.DoubleArea:
                    obj = property.Value.ToDoubleArea();
                    break;
                case VariantDataType.DoubleLength:
                    obj = property.Value.ToDoubleLength();
                    break;
                case VariantDataType.DoubleVolume:
                    obj = property.Value.ToDoubleVolume();
                    break;
                case VariantDataType.IdentifierString:
                    obj = property.Value.ToIdentifierString();
                    break;
                case VariantDataType.Int32:
                    obj = property.Value.ToInt32();
                    break;
                case VariantDataType.NamedConstant:
                    obj = property.Value.ToNamedConstant();
                    break;
                case VariantDataType.None:
                    obj = property.Value.ToString();
                    break;
                case VariantDataType.Point3D:
                    obj = property.Value.ToString();
                    break;
            }
            return obj;
        }


        public static List<SearchConditionComparison> GetComparisons(VariantData variantData)
        {
            List<SearchConditionComparison> comparisons = new List<SearchConditionComparison>();

            if (variantData.IsBoolean)
            {
                comparisons.Add(SearchConditionComparison.Equal);
                comparisons.Add(SearchConditionComparison.NotEqual);
            }
            else if (variantData.IsDisplayString)
            {
                comparisons.Add(SearchConditionComparison.Equal);
                comparisons.Add(SearchConditionComparison.NotEqual);
                comparisons.Add(SearchConditionComparison.DisplayStringContains);
                comparisons.Add(SearchConditionComparison.DisplayStringWildcard);
            }
            else if (variantData.IsAnyDouble || variantData.IsInt32)
            {
                comparisons.Add(SearchConditionComparison.Equal);
                comparisons.Add(SearchConditionComparison.NotEqual);
                comparisons.Add(SearchConditionComparison.NumericLessThan);
                comparisons.Add(SearchConditionComparison.NumericLessThanOrEqual);
                comparisons.Add(SearchConditionComparison.NumericGreaterThanOrEqual);
                comparisons.Add(SearchConditionComparison.NumericGreaterThan);
            }

            else if (variantData.IsDateTime)
            {
                comparisons.Add(SearchConditionComparison.Equal);
                comparisons.Add(SearchConditionComparison.NotEqual);
                comparisons.Add(SearchConditionComparison.DateTimeWithinDay);
                comparisons.Add(SearchConditionComparison.DateTimeWithinWeek);
            }

            return comparisons;
        }


        public static void ShowPropertyValue(string categoryName, string propertyName, ModelItem item)
        {
            StringBuilder output = new StringBuilder(100);

            IWin32Window owner = Autodesk.Navisworks.Api.Application.Gui.MainWindow;

            PropertyCategory elementCategory = item.PropertyCategories.FindCategoryByDisplayName(categoryName);

            DataPropertyCollection dataProperties = elementCategory.Properties;

            for (int idx = 0; idx < dataProperties.Count; idx++)
            {
                DataProperty dp = dataProperties[idx];
                if (dp.DisplayName.Equals(propertyName))
                {
                    _ = output.AppendLine($"Name:  {item.DisplayName}");
                    _ = output.AppendLine($"Value: {GetPropertyValue(dp)}");
                    if (DialogResult.OK == MessageBox.Show(owner, output.ToString()))
                    {
                        break;
                    }
                }
            }

        }


    }

}
