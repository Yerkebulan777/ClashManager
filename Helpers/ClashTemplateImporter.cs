using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using GroupItem = Autodesk.Navisworks.Api.GroupItem;


namespace ClashManager.Helpers
{
    /// <summary>
    /// Imports search sets and clash tests from a Navisworks exchange XML
    /// (the same format as Clash Detective "Import Clash Tests" / Sets "Import Search Sets").
    /// </summary>
    internal static class ClashTemplateImporter
    {
        private const string SetTreePrefix = "lcop_selection_set_tree/";
        // Properties without a category (e.g. LcOaNodeSourceFile) live in the "Item" category.
        private const string DefaultCategoryName = "LcOaNode";


        public static string TemplatesDirectory =>
            Path.Combine(Path.GetDirectoryName(typeof(ClashTemplateImporter).Assembly.Location) ?? string.Empty, "Templates");


        public static List<string> GetTemplateFiles()
        {
            return Directory.Exists(TemplatesDirectory)
                ? Directory.GetFiles(TemplatesDirectory, "*.xml").OrderBy(path => path, StringComparer.CurrentCultureIgnoreCase).ToList()
                : new List<string>();
        }


        public static (int Sets, int Tests) Import(Document document, string xmlPath)
        {
            XElement exchange = XDocument.Load(xmlPath).Root
                ?? throw new InvalidOperationException("Пустой XML-файл.");
            double fileToDocument = UnitConversion.ScaleFactor(ParseUnits((string)exchange.Attribute("units")), document.Units);

            List<XElement> setElements = exchange.Descendants("selectionset").ToList();
            List<XElement> testElements = exchange.Descendants("clashtest").ToList();
            if (setElements.Count == 0 && testElements.Count == 0)
            {
                throw new InvalidOperationException("В файле нет наборов поиска и проверок коллизий.");
            }

            DocumentClashTests clashData = document.GetClash()?.TestsData;
            if (testElements.Count > 0 && clashData == null)
            {
                throw new InvalidOperationException("Clash Detective недоступен для текущего документа.");
            }

            using (Transaction transaction = document.BeginTransaction("Импорт проверок"))
            {
                foreach (XElement element in setElements)
                {
                    ImportSelectionSet(document, element, fileToDocument);
                }

                foreach (XElement element in testElements)
                {
                    ImportClashTest(document, clashData, element, fileToDocument);
                }

                transaction.Commit();
            }

            return (setElements.Count, testElements.Count);
        }


        private static void ImportSelectionSet(Document document, XElement element, double fileToDocument)
        {
            string name = RequiredAttribute(element, "name");
            XElement findSpec = element.Element("findspec");
            using (Search search = new Search())
            {
                if (findSpec != null)
                {
                    search.Selection.SelectAll();
                    search.PruneBelowMatch = (string)findSpec.Attribute("disjoint") == "1";
                    foreach (XElement condition in findSpec.Element("conditions")?.Elements("condition") ?? Enumerable.Empty<XElement>())
                    {
                        search.SearchConditions.Add(ParseCondition(condition, fileToDocument, name));
                    }
                }

                // shortcut: explicit-item sets (<selection>) import as empty sets, add item paths if such templates appear.
                using (SelectionSet set = new SelectionSet(search) { DisplayName = name })
                {
                    SavedItemCollection rootItems = document.SelectionSets.Value;
                    int index = FindReplaceIndex(rootItems, name);
                    if (index >= 0)
                    {
                        document.SelectionSets.ReplaceWithCopy(index, set);
                    }
                    else
                    {
                        document.SelectionSets.AddCopy(set);
                    }
                }
            }
        }


        private static void ImportClashTest(Document document, DocumentClashTests clashData, XElement element, double fileToDocument)
        {
            string name = RequiredAttribute(element, "name");
            using (ClashTest test = new ClashTest())
            {
                test.DisplayName = name;
                test.TestType = ParseTestType((string)element.Attribute("test_type"));
                test.Tolerance = ParseDouble((string)element.Attribute("tolerance") ?? "0") * fileToDocument;
                test.MergeComposites = (string)element.Attribute("merge_composites") == "1";
                FillSelection(document, test.SelectionA, element.Element("left"), name);
                FillSelection(document, test.SelectionB, element.Element("right"), name);

                SavedItemCollection rootTests = clashData.Tests;
                int index = FindReplaceIndex(rootTests, name);
                if (index >= 0 && rootTests[index] is ClashTest existing)
                {
                    clashData.TestsEditTestFromCopy(existing, test);
                }
                else
                {
                    clashData.TestsAddCopy(test);
                }
            }
        }


        private static void FillSelection(Document document, ClashSelection target, XElement side, string testName)
        {
            XElement clashSelection = side?.Element("clashselection")
                ?? throw new InvalidOperationException($"Проверка «{testName}»: не задана сторона выбора.");
            target.SelfIntersect = (string)clashSelection.Attribute("selfintersect") == "1";
            if (int.TryParse((string)clashSelection.Attribute("primtypes"), out int primitiveTypes))
            {
                target.PrimitiveTypes = (PrimitiveTypes)primitiveTypes;
            }

            using (SelectionSourceCollection sources = new SelectionSourceCollection())
            {
                foreach (XElement locator in clashSelection.Elements("locator"))
                {
                    SavedItem set = ResolveSetLocator(document, locator.Value)
                        ?? throw new InvalidOperationException($"Проверка «{testName}»: набор «{locator.Value}» не найден.");
                    sources.Add(document.SelectionSets.CreateSelectionSource(set));
                }

                target.Selection.CopyFrom(sources);
            }
        }


        private static SavedItem ResolveSetLocator(Document document, string locator)
        {
            if (!locator.StartsWith(SetTreePrefix, StringComparison.Ordinal))
            {
                return null;
            }

            SavedItem current = document.SelectionSets.RootItem;
            foreach (string segment in locator.Substring(SetTreePrefix.Length).Split('/'))
            {
                current = (current as GroupItem)?.Children.FirstOrDefault(child => child.DisplayName == segment);
                if (current == null)
                {
                    return null;
                }
            }

            return current;
        }


        private static SearchCondition ParseCondition(XElement element, double fileToDocument, string setName)
        {
            string categoryName = (string)element.Element("category")?.Element("name")?.Attribute("internal") ?? DefaultCategoryName;
            string propertyName = (string)element.Element("property")?.Element("name")?.Attribute("internal")
                ?? throw new InvalidOperationException($"Набор «{setName}»: условие без свойства.");
            string test = (string)element.Attribute("test");
            SearchConditionOptions flags = (SearchConditionOptions)int.Parse((string)element.Attribute("flags") ?? "0", CultureInfo.InvariantCulture);

            SearchCondition condition = SearchCondition.HasPropertyByName(categoryName, propertyName);
            if (test == "no_prop")
            {
                condition = condition.Negate();
            }
            else if (test != "prop")
            {
                XElement data = element.Element("value")?.Element("data")
                    ?? throw new InvalidOperationException($"Набор «{setName}»: условие «{test}» без значения.");
                condition = condition.CompareWith(ParseComparison(test, setName), ParseValue(data, fileToDocument, setName));
            }

            // Flags are SearchConditionOptions; names are matched by internal name, so only value/logic options need applying.
            if (flags.HasFlag(SearchConditionOptions.IgnoreDisplayStringValueCase)) condition = condition.IgnoreStringValueCase();
            if (flags.HasFlag(SearchConditionOptions.IgnoreDisplayStringValueAccents)) condition = condition.IgnoreStringValueAccents();
            if (flags.HasFlag(SearchConditionOptions.IgnoreDisplayStringCharWidths)) condition = condition.IgnoreStringValueCharWidths();
            if (flags.HasFlag(SearchConditionOptions.NegateCondition)) condition = condition.Negate();
            if (flags.HasFlag(SearchConditionOptions.StartGroup)) condition = condition.StartGroup();
            return condition;
        }


        private static SearchConditionComparison ParseComparison(string test, string setName)
        {
            switch (test)
            {
                case "equals": return SearchConditionComparison.Equal;
                case "not_equals": return SearchConditionComparison.NotEqual;
                case "contains": return SearchConditionComparison.DisplayStringContains;
                case "wildcard": return SearchConditionComparison.DisplayStringWildcard;
                case "less_than": return SearchConditionComparison.NumericLessThan;
                case "less_equal": return SearchConditionComparison.NumericLessThanOrEqual;
                case "greater_equal": return SearchConditionComparison.NumericGreaterThanOrEqual;
                case "greater_than": return SearchConditionComparison.NumericGreaterThan;
                case "within_day": return SearchConditionComparison.DateTimeWithinDay;
                case "within_week": return SearchConditionComparison.DateTimeWithinWeek;
                default: throw new InvalidOperationException($"Набор «{setName}»: неподдерживаемое сравнение «{test}».");
            }
        }


        private static VariantData ParseValue(XElement data, double fileToDocument, string setName)
        {
            string text = data.Value;
            switch ((string)data.Attribute("type"))
            {
                case "wstring": return VariantData.FromDisplayString(text);
                case "linear": return VariantData.FromDoubleLength(ParseDouble(text) * fileToDocument);
                case "float":
                case "double": return VariantData.FromDouble(ParseDouble(text));
                case "int32": return VariantData.FromInt32(int.Parse(text, CultureInfo.InvariantCulture));
                case "bool": return VariantData.FromBoolean(text == "1" || text.Equals("true", StringComparison.OrdinalIgnoreCase));
                default: throw new InvalidOperationException($"Набор «{setName}»: неподдерживаемый тип значения «{(string)data.Attribute("type")}».");
            }
        }


        private static ClashTestType ParseTestType(string value)
        {
            switch (value)
            {
                case "hard_conservative": return ClashTestType.HardConservative;
                case "clearance": return ClashTestType.Clearance;
                case "duplicate": return ClashTestType.Duplicate;
                default: return ClashTestType.Hard;
            }
        }


        private static Units ParseUnits(string value)
        {
            switch (value)
            {
                case "m": return Units.Meters;
                case "cm": return Units.Centimeters;
                case "mm": return Units.Millimeters;
                case "in": return Units.Inches;
                case "ft":
                case null: return Units.Feet;
                default: throw new InvalidOperationException($"Неподдерживаемые единицы файла «{value}».");
            }
        }


        private static double ParseDouble(string value)
        {
            return double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
        }


        private static string RequiredAttribute(XElement element, string name)
        {
            string value = (string)element.Attribute(name);
            return string.IsNullOrWhiteSpace(value)
                ? throw new InvalidOperationException($"Элемент <{element.Name}> без атрибута «{name}».")
                : value;
        }


        /// <summary>Index of a root item to replace on re-import, or -1 to append a new one.</summary>
        private static int FindReplaceIndex(SavedItemCollection rootItems, string name)
        {
            // Re-import replaces same-named items instead of duplicating them; folders are never replaced.
            // ClashTest derives from GroupItem, so match the concrete types rather than excluding GroupItem.
            for (int i = 0; i < rootItems.Count; i++)
            {
                if (rootItems[i].DisplayName == name && (rootItems[i] is SelectionSet || rootItems[i] is ClashTest))
                {
                    return i;
                }
            }

            return -1;
        }
    }
}
