using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Logging;
using ClashManager.Models;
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
    /// The file vocabulary lives in <see cref="ClashExchangeXml" />; this class only builds document objects from it.
    /// </summary>
    internal static class ClashTemplateImporter
    {
        // User-editable folder next to Logs; seeded from the bundle's Templates on first use, never overwritten.
        public static string TemplatesDirectory => Path.Combine(LogManager.AppDataDirectory, "Templates");

        private static string BundledTemplatesDirectory =>
            Path.Combine(Path.GetDirectoryName(typeof(ClashTemplateImporter).Assembly.Location) ?? string.Empty, "Templates");


        public static List<string> GetTemplateFiles()
        {
            SeedMissingTemplates();
            return Directory.Exists(TemplatesDirectory)
                ? Directory.GetFiles(TemplatesDirectory, "*.xml").Where(HasClashTests)
                    .OrderBy(path => path, StringComparer.CurrentCultureIgnoreCase).ToList()
                : new List<string>();
        }


        // Files with only search sets (or broken XML) belong to the search tab, not to the clash template list.
        public static bool HasClashTests(string path)
        {
            try
            {
                // Same rule as Import: tests are looked up below the root element.
                return XDocument.Load(path).Root?.Descendants("clashtest").Any() == true;
            }
            catch (Exception ex) when (ex is System.Xml.XmlException || ex is IOException || ex is UnauthorizedAccessException)
            {
                LogManager.Warn(nameof(ClashTemplateImporter), $"Template '{path}' is not readable: {ex.Message}");
                return false;
            }
        }


        /// <summary>Reads search-tab rows from the &lt;selectionset&gt; conditions of an exchange XML.</summary>
        // shortcut: only plain value comparisons on the Revit element category become rows; negated conditions are skipped; sets and StartGroup conditions become OR rows.
        public static List<ConditionModel> ReadSearchConditions(Units documentUnits, string xmlPath, ISet<string> availableProperties, List<string> skipped)
        {
            XElement root = XDocument.Load(xmlPath).Root ?? throw new InvalidOperationException("Пустой XML-файл.");
            double fileToDocument = UnitConversion.ScaleFactor(ParseUnits((string)root.Attribute("units")), documentUnits);

            List<ExchangeSearchRow> exchangeRows = new List<ExchangeSearchRow>();
            ClashExchangeXml.ReadGridRows(
                root.Descendants("selectionset"),
                fileToDocument,
                NavisSearchHelper.ElementCategoryName,
                IsNegated,
                IsGroupStart,
                availableProperties.Contains,
                exchangeRows,
                skipped);

            return exchangeRows
                .Select(row => new ConditionModel
                {
                    SelectedDataPropertyName = row.Property,
                    SearchConditionComparison = ToSearchComparison(row.Comparison),
                    ConditionValue = row.GridValue,
                    OrWithPrevious = row.StartsGroup
                })
                .ToList();
        }


        public sealed class ImportResult
        {
            public int Sets { get; set; }
            public int RemovedTests { get; set; }
            public List<string> Skipped { get; } = new List<string>();
            public List<string> TestNames { get; } = new List<string>();
        }


        public static ImportResult Import(Document document, string xmlPath, bool clearExistingTests = false)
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

            ImportResult result = new ImportResult();
            List<string> skipped = result.Skipped;
            using (Transaction transaction = document.BeginTransaction("Импорт проверок"))
            {
                try
                {
                    result.Sets = ImportAll(setElements, "Набор", xmlPath, skipped,
                        (element, name) => BuildSelectionSet(element, name, fileToDocument),
                        () => document.SelectionSets.Value,
                        item => document.SelectionSets.Remove(item),
                        (index, item) => document.SelectionSets.InsertCopy(index, item),
                        null);
                    if (clashData != null && testElements.Count > 0)
                    {
                        List<(string Name, SavedItem Test)> builtTests = new List<(string Name, SavedItem Test)>(testElements.Count);
                        try
                        {
                            foreach (XElement element in testElements)
                            {
                                string name = RequiredAttribute(element, "name");
                                builtTests.Add((name, BuildClashTest(document, element, name, fileToDocument)));
                            }

                            if (clearExistingTests)
                            {
                                result.RemovedTests = ClashDetectHelpers.ClearAllClashTests(document, clashData);
                            }

                            foreach ((string Name, SavedItem Test) built in builtTests)
                            {
                                int index = RemoveSameNamed(() => clashData.Tests, built.Name, item => clashData.TestsRemove((ClashTest)item));
                                if (index < 0)
                                {
                                    string message = $"Проверка «{built.Name}»: не удалось удалить существующий дубль";
                                    skipped.Add(message);
                                    LogManager.Warn(nameof(ClashTemplateImporter), $"Skipped on import from '{xmlPath}': {message}");
                                    continue;
                                }

                                clashData.TestsInsertCopy(index, (ClashTest)built.Test);
                                result.TestNames.Add(built.Name);
                            }
                        }
                        finally
                        {
                            for (int i = 0; i < builtTests.Count; i++)
                            {
                                builtTests[i].Test.Dispose();
                            }
                        }
                    }
                }
                finally
                {
                    transaction.Commit();
                }
            }

            return result;
        }


        /// <summary>
        /// For each element: build the replacement first (a bad template throws before anything is deleted),
        /// remove same-named root items, then insert at the old position. Skips and logs the item if a duplicate survives.
        /// </summary>
        private static int ImportAll(
            List<XElement> elements, string label, string xmlPath, List<string> skipped,
            Func<XElement, string, SavedItem> build, Func<SavedItemCollection> getRootItems,
            Action<SavedItem> remove, Action<int, SavedItem> insert, List<string> importedNames)
        {
            int imported = 0;
            foreach (XElement element in elements)
            {
                string name = RequiredAttribute(element, "name");
                using (SavedItem replacement = build(element, name))
                {
                    int index = RemoveSameNamed(getRootItems, name, remove);
                    if (index < 0)
                    {
                        string message = $"{label} «{name}»: не удалось удалить существующий дубль";
                        skipped.Add(message);
                        LogManager.Warn(nameof(ClashTemplateImporter), $"Skipped on import from '{xmlPath}': {message}");
                        continue;
                    }

                    insert(index, replacement);
                    importedNames?.Add(name);
                    imported++;
                }
            }

            return imported;
        }


        private static SavedItem BuildSelectionSet(XElement element, string name, double fileToDocument)
        {
            XElement findSpec = element.Element("findspec");
            using (Search search = new Search())
            {
                if (findSpec != null)
                {
                    search.Selection.SelectAll();
                    search.PruneBelowMatch = (string)findSpec.Attribute("disjoint") == "1";
                    foreach (XElement condition in findSpec.Element("conditions")?.Elements("condition") ?? Enumerable.Empty<XElement>())
                    {
                        search.SearchConditions.Add(ParseCondition(ClashExchangeXml.ReadCondition(condition), fileToDocument, name));
                    }
                }

                // shortcut: explicit-item sets (<selection>) import as empty sets, add item paths if such templates appear.
                return new SelectionSet(search) { DisplayName = name };
            }
        }


        private static SavedItem BuildClashTest(Document document, XElement element, string name, double fileToDocument)
        {
            ClashTest test = new ClashTest();
            try
            {
                test.DisplayName = name;
                test.TestType = ParseTestType((string)element.Attribute("test_type"));
                test.Tolerance = ParseDouble((string)element.Attribute("tolerance") ?? "0") * fileToDocument;
                test.MergeComposites = (string)element.Attribute("merge_composites") == "1";
                FillSelection(document, test.SelectionA, element.Element("left"), name);
                FillSelection(document, test.SelectionB, element.Element("right"), name);
                return test;
            }
            catch
            {
                test.Dispose();
                throw;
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
            if (!locator.StartsWith(ClashExchangeXml.SelectionSetTreePrefix, StringComparison.Ordinal))
            {
                return null;
            }

            SavedItem current = document.SelectionSets.RootItem;
            foreach (string segment in locator.Substring(ClashExchangeXml.SelectionSetTreePrefix.Length).Split('/'))
            {
                current = (current as GroupItem)?.Children.FirstOrDefault(child => child.DisplayName == segment);
                if (current == null)
                {
                    return null;
                }
            }

            return current;
        }


        private static SearchCondition ParseCondition(ExchangeCondition source, double fileToDocument, string setName)
        {
            string propertyName = source.Property
                ?? throw new InvalidOperationException($"Набор «{setName}»: условие без свойства.");

            SearchCondition condition = SearchCondition.HasPropertyByName(source.Category, propertyName);
            if (source.Test == "no_prop")
            {
                condition = condition.Negate();
            }
            else if (source.Test != "prop")
            {
                if (source.ValueText == null)
                {
                    throw new InvalidOperationException($"Набор «{setName}»: условие «{source.Test}» без значения.");
                }

                condition = condition.CompareWith(
                    ToSearchComparison(ClashExchangeXml.ParseComparison(source.Test, setName)),
                    ParseValue(source, fileToDocument, setName));
            }

            // Flags are SearchConditionOptions; names are matched by internal name, so only value/logic options need applying.
            SearchConditionOptions flags = (SearchConditionOptions)source.Flags;
            if (flags.HasFlag(SearchConditionOptions.IgnoreDisplayStringValueCase)) condition = condition.IgnoreStringValueCase();
            if (flags.HasFlag(SearchConditionOptions.IgnoreDisplayStringValueAccents)) condition = condition.IgnoreStringValueAccents();
            if (flags.HasFlag(SearchConditionOptions.IgnoreDisplayStringCharWidths)) condition = condition.IgnoreStringValueCharWidths();
            if (flags.HasFlag(SearchConditionOptions.NegateCondition)) condition = condition.Negate();
            if (flags.HasFlag(SearchConditionOptions.StartGroup)) condition = condition.StartGroup();
            return condition;
        }


        private static SearchConditionComparison ToSearchComparison(ExchangeComparison comparison)
        {
            switch (comparison)
            {
                case ExchangeComparison.Equal: return SearchConditionComparison.Equal;
                case ExchangeComparison.NotEqual: return SearchConditionComparison.NotEqual;
                case ExchangeComparison.DisplayStringContains: return SearchConditionComparison.DisplayStringContains;
                case ExchangeComparison.DisplayStringWildcard: return SearchConditionComparison.DisplayStringWildcard;
                case ExchangeComparison.NumericLessThan: return SearchConditionComparison.NumericLessThan;
                case ExchangeComparison.NumericLessThanOrEqual: return SearchConditionComparison.NumericLessThanOrEqual;
                case ExchangeComparison.NumericGreaterThanOrEqual: return SearchConditionComparison.NumericGreaterThanOrEqual;
                case ExchangeComparison.NumericGreaterThan: return SearchConditionComparison.NumericGreaterThan;
                case ExchangeComparison.DateTimeWithinDay: return SearchConditionComparison.DateTimeWithinDay;
                case ExchangeComparison.DateTimeWithinWeek: return SearchConditionComparison.DateTimeWithinWeek;
                default: throw new ArgumentOutOfRangeException(nameof(comparison), comparison, null);
            }
        }


        private static VariantData ParseValue(ExchangeCondition source, double fileToDocument, string setName)
        {
            string text = source.ValueText;
            switch (source.ValueType)
            {
                case "wstring": return VariantData.FromDisplayString(text);
                case "linear": return VariantData.FromDoubleLength(ParseDouble(text) * fileToDocument);
                case "float":
                case "double": return VariantData.FromDouble(ParseDouble(text));
                case "int32": return VariantData.FromInt32(int.Parse(text, CultureInfo.InvariantCulture));
                case "bool": return VariantData.FromBoolean(text == "1" || text.Equals("true", StringComparison.OrdinalIgnoreCase));
                default: throw new InvalidOperationException($"Набор «{setName}»: неподдерживаемый тип значения «{source.ValueType}».");
            }
        }


        private static ClashTestType ParseTestType(string value)
        {
            switch (ClashExchangeXml.ParseTestType(value))
            {
                case ExchangeTestType.HardConservative: return ClashTestType.HardConservative;
                case ExchangeTestType.Clearance: return ClashTestType.Clearance;
                case ExchangeTestType.Duplicate: return ClashTestType.Duplicate;
                default: return ClashTestType.Hard;
            }
        }


        private static Units ParseUnits(string value)
        {
            if (!ClashExchangeXml.TryParseUnits(value, out ExchangeUnits units))
            {
                throw new InvalidOperationException($"Неподдерживаемые единицы файла «{value}».");
            }

            switch (units)
            {
                case ExchangeUnits.Centimeters: return Units.Centimeters;
                case ExchangeUnits.Millimeters: return Units.Millimeters;
                case ExchangeUnits.Inches: return Units.Inches;
                case ExchangeUnits.Feet: return Units.Feet;
                case ExchangeUnits.Yards: return Units.Yards;
                case ExchangeUnits.Kilometers: return Units.Kilometers;
                case ExchangeUnits.Miles: return Units.Miles;
                case ExchangeUnits.Micrometers: return Units.Micrometers;
                case ExchangeUnits.Mils: return Units.Mils;
                case ExchangeUnits.Microinches: return Units.Microinches;
                default: return Units.Meters;
            }
        }


        private static bool IsNegated(int flags)
        {
            return ((SearchConditionOptions)flags).HasFlag(SearchConditionOptions.NegateCondition);
        }


        private static bool IsGroupStart(int flags)
        {
            return ((SearchConditionOptions)flags).HasFlag(SearchConditionOptions.StartGroup);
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


        /// <summary>
        /// Removes every same-named set/test from the root. Returns the insert position (the first duplicate's
        /// index, or the end if none), or -1 if a duplicate is still there so the caller skips the item.
        /// </summary>
        // shortcut: if only some of several duplicates are removed, the removed ones are not restored; add undo if that is ever seen.
        private static int RemoveSameNamed(Func<SavedItemCollection> getRootItems, string name, Action<SavedItem> remove)
        {
            SavedItemCollection rootItems = getRootItems();
            List<SavedItem> duplicates = rootItems.Where(item => IsSameNamed(item, name)).ToList();
            if (duplicates.Count == 0)
            {
                return rootItems.Count;
            }

            int index = rootItems.IndexOf(duplicates[0]);
            foreach (SavedItem duplicate in duplicates)
            {
                try
                {
                    remove(duplicate);
                }
                catch (Exception ex)
                {
                    LogManager.Error(nameof(ClashTemplateImporter), $"Failed to remove duplicate '{name}'.", ex);
                }
            }

            // Re-read the collection: removal may silently do nothing (e.g. a locked item).
            return getRootItems().Any(item => IsSameNamed(item, name)) ? -1 : index;
        }


        private static void SeedMissingTemplates()
        {
            try
            {
                if (!Directory.Exists(BundledTemplatesDirectory))
                {
                    return;
                }

                Directory.CreateDirectory(TemplatesDirectory);
                foreach (string source in Directory.GetFiles(BundledTemplatesDirectory, "*.xml"))
                {
                    string target = Path.Combine(TemplatesDirectory, Path.GetFileName(source));
                    if (!File.Exists(target))
                    {
                        File.Copy(source, target);
                    }
                }
            }
            catch (Exception ex)
            {
                LogManager.Error(nameof(ClashTemplateImporter), $"Failed to seed templates into '{TemplatesDirectory}'.", ex);
            }
        }


        // ClashTest derives from GroupItem, so match the concrete types; same-named folders are left alone.
        private static bool IsSameNamed(SavedItem item, string name)
        {
            return item.DisplayName == name && (item is SelectionSet || item is ClashTest);
        }
    }
}
