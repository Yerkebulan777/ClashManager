using Autodesk.Navisworks.Api;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Windows.Forms;


namespace ClashManager.Helpers
{
    internal static class NavisSearchHelper
    {
        private static PropertyCategory propertyCategory { get; set; }


        public static ObservableCollection<DataProperty> GetPropertyData(List<ItemFileModel> modelList)
        {
            ObservableCollection<DataProperty> outputData = new ObservableCollection<DataProperty>();

            if (modelList != null && modelList.Count > 0)
            {
                HashSet<string> nameSet = new HashSet<string>();

                List<ItemFileModel> largestModels = modelList.GroupBy(vm => vm.ProjectDiscipline)
                .Select(group => group.OrderByDescending(vm => vm.FileSize).First()).ToList();

                foreach (ItemFileModel itemModel in largestModels)
                {
                    ModelItem modelItem = itemModel.GetModelItem();

                    if (modelItem != null && !modelItem.IsDisposed)
                    {
                        ModelItemCollection children = GetCompositeChildren(modelItem);

                        if (children != null && children.First is ModelItem targetItem)
                        {
                            PropertyCategoryCollection propertyCatCollection = targetItem.PropertyCategories;
                            propertyCategory = propertyCatCollection.FindCategoryByName("LcRevitData_Element");

                            if (propertyCategory != null && propertyCategory.Properties.Any())
                            {
                                foreach (DataProperty property in propertyCategory.Properties)
                                {
                                    if (property.Value is VariantData variant && nameSet.Add(property.Name))
                                    {
                                        if (variant.IsBoolean || variant.IsDisplayString || variant.IsDoubleLength)
                                        {
                                            outputData.Add(property);
                                        }
                                    }
                                }
                            }
                        }
                    }

                }
            }

            return outputData;
        }


        public static ModelItemCollection GetCompositeChildren(ModelItem item, bool first = true)
        {
            ModelItemCollection result = new ModelItemCollection();
            Stack<ModelItem> stack = new Stack<ModelItem>();

            stack.Push(item);

            while (stack.Count > 0)
            {
                ModelItem currentItem = stack.Pop();
                foreach (ModelItem child in currentItem.Children)
                {
                    if (child.IsCollection || child.IsLayer)
                    {
                        stack.Push(child);
                    }
                    else if (child.IsComposite)
                    {
                        result.Add(child);

                        if (first)
                        {
                            break;
                        }
                    }
                }
            }

            return result;
        }


        public static void SearchByPropertyValue(Document doc, ConditionModel condition, List<ItemFileModel> itemModelList)
        {
            if (propertyCategory != null && condition.IsValidCondition())
            {
                ObservableCollection<DataProperty> properties = GetPropertyData(itemModelList);
                DataProperty property = condition.GetDataProperty(properties.ToList());

                if (property != null)
                {
                    try
                    {
                        using (Search search = new Search())
                        {
                            string valueString = condition.ConditionValue;

                            SearchConditionComparison comparison = condition.SearchConditionComparison;

                            VariantData variantData = GetVariantData(property.Value.DataType, valueString);

                            search.SearchConditions.Add(SearchCondition.HasPropertyByName(propertyCategory.Name, property.Name).CompareWith(comparison, variantData));

                            search.Selection.SelectAll();

                            search.Locations = SearchLocations.DescendantsAndSelf;

                            ModelItemCollection searchResults = search.FindAll(doc, false);

                            if (searchResults.Count > 0)
                            {
                                doc.Models.SetHidden(searchResults, true);
                                doc.CurrentSelection.CopyFrom(searchResults);
                                string displayName = $"{property.DisplayName} {comparison} {valueString}";
                                CreateSelectionSet(doc, displayName, searchResults);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException(ex.Message);
                    }
                }

            }
        }


        private static void CreateSelectionSet(Document doc, string displayName, ModelItemCollection searchResults)
        {
            ModelItemCollection collection = new ModelItemCollection();

            FolderItem oFolder = new FolderItem { DisplayName = displayName };

            Dictionary<string, HashSet<ModelItem>> modelGroupData = new Dictionary<string, HashSet<ModelItem>>();

            foreach (ModelItem moditem in searchResults)
            {
                string key = moditem.Ancestors.First.DisplayName;

                if (!modelGroupData.ContainsKey(key))
                {
                    modelGroupData[key] = new HashSet<ModelItem>();
                }

                _ = modelGroupData[key].Add(moditem);
            }

            foreach (KeyValuePair<string, HashSet<ModelItem>> item in modelGroupData)
            {
                collection.Clear();
                collection.AddRange(item.Value);
                oFolder.Children.Add(new SelectionSet(collection) { DisplayName = item.Key });
            }

            doc.SelectionSets.AddCopy(oFolder);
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
            VariantData variantData = null;
            switch (dataType)
            {
                case VariantDataType.Boolean:
                    variantData = VariantData.FromBoolean(Convert.ToBoolean(value));
                    break;
                case VariantDataType.Double:
                    variantData = VariantData.FromDouble(Convert.ToDouble(value));
                    break;
                case VariantDataType.Int32:
                    variantData = VariantData.FromInt32(Convert.ToInt32(value));
                    break;
                case VariantDataType.DisplayString:
                    variantData = VariantData.FromDisplayString(value);
                    break;
                case VariantDataType.DateTime:
                    variantData = VariantData.FromDateTime(Convert.ToDateTime(value));
                    break;
                case VariantDataType.DoubleLength:
                    variantData = VariantData.FromDoubleLength(Convert.ToDouble(value));
                    break;
                case VariantDataType.DoubleAngle:
                    variantData = VariantData.FromDoubleAngle(Convert.ToDouble(value));
                    break;
                case VariantDataType.NamedConstant:
                    variantData = VariantData.FromNamedConstant(new NamedConstant(value));
                    break;
                case VariantDataType.IdentifierString:
                    variantData = VariantData.FromIdentifierString(value);
                    break;
                case VariantDataType.DoubleArea:
                    variantData = VariantData.FromDoubleArea(Convert.ToDouble(value));
                    break;
                case VariantDataType.DoubleVolume:
                    variantData = VariantData.FromDoubleArea(Convert.ToDouble(value));
                    break;
                default:
                    break;
            }
            return variantData;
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
            else if (variantData.IsAnyDouble || variantData.IsDoubleLength)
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
