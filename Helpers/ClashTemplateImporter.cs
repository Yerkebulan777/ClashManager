using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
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
        /// <summary>Reads search-tab rows from the &lt;selectionset&gt; conditions of an exchange XML.</summary>
        // shortcut: only plain value comparisons on Revit element properties become rows; negated conditions are skipped; sets and StartGroup conditions become OR rows.
        public static List<ConditionModel> ReadSearchConditions(Units documentUnits, string xmlPath, ISet<string> availableProperties, List<string> skipped)
        {
            XElement root = XDocument.Load(xmlPath).Root ?? throw new InvalidOperationException("Пустой XML-файл.");
            double fileToDocument = UnitConversion.ScaleFactor(ParseUnits((string)root.Attribute("units")), documentUnits);

            List<ExchangeSearchRow> exchangeRows = new List<ExchangeSearchRow>();
            ClashExchangeXml.ReadGridRows(
                root.Descendants("selectionset"),
                fileToDocument,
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


        private sealed class ImportResult
        {
            public int Sets { get; set; }
            public int ExcludedTests { get; set; }
            public int UpdatedTests { get; set; }
            public int RemovedTests { get; set; }
            public HashSet<string> TestNames { get; } = new HashSet<string>(StringComparer.Ordinal);
        }


        /// <summary>Runs the imported tests, preserving unrelated checks in the document.</summary>
        public static ClashRebuildResult ImportAndRun(
            Document document,
            DocumentClashTests clashData,
            string xmlPath,
            XElement exchange,
            IReadOnlyList<ItemFileModel> models,
            bool groupResults,
            ISet<string> includedTests)
        {
            var timer = Stopwatch.StartNew();
            ImportResult imported;
            try
            {
                imported = Import(document, clashData, exchange, includedTests);
            }
            catch (Exception ex)
            {
                // Keep the template and duration for diagnosis.
                LogManager.Warn(nameof(ClashTemplateImporter),
                    $"Template import failed: path='{xmlPath}', error={ex.GetType().Name}, elapsedMs={timer.ElapsedMilliseconds}.");
                throw;
            }

            LogManager.Info(nameof(ClashTemplateImporter),
                $"Template imported: path='{xmlPath}', sets={imported.Sets}, tests={imported.TestNames.Count}, excluded={imported.ExcludedTests}, "
                + $"added={imported.TestNames.Count - imported.UpdatedTests}, updated={imported.UpdatedTests}, "
                + $"removed={imported.RemovedTests}, documentTests={clashData.RootTests().Count}, elapsedMs={timer.ElapsedMilliseconds}.");

            ClashRebuildResult result = ClashDetectHelpers.RunTestsByName(document, clashData, imported.TestNames, models, groupResults);
            result.UpdatedCount = imported.UpdatedTests;
            result.AddedCount = result.PendingRunCount - result.UpdatedCount;
            result.RemovedCount = imported.RemovedTests;
            return result;
        }


        private static ImportResult Import(Document document, DocumentClashTests clashData, XElement exchange,
            ISet<string> includedTests)
        {
            double fileToDocument = UnitConversion.ScaleFactor(ParseUnits((string)exchange.Attribute("units")), document.Units);

            List<XElement> setElements = exchange.Descendants("selectionset").ToList();
            List<XElement> testElements = ClashExchangeXml.ReadTemplateTests(exchange, includedTests);
            ImportResult result = new ImportResult
            {
                Sets = setElements.Count,
                ExcludedTests = exchange.Descendants("clashtest").Count() - testElements.Count
            };
            result.TestNames.UnionWith(testElements.Select(test => (string)test.Attribute("name")));

            var sets = new List<SavedItem>(setElements.Count);
            var tests = new List<ClashTest>(testElements.Count);
            try
            {
                // Navisworks transactions cannot roll back, so everything checkable is checked before the first change.
                foreach (XElement element in setElements)
                {
                    sets.Add(BuildSelectionSet(element, RequiredAttribute(element, "name"), fileToDocument));
                }

                var setNames = new HashSet<string>(sets.Select(set => set.DisplayName), StringComparer.Ordinal);
                ClashExchangeXml.ValidateTests(
                    testElements,
                    setNames,
                    locator => ResolveSetLocator(document, locator) != null);

                using (Transaction transaction = document.BeginTransaction("Импорт проверок"))
                {
                    try
                    {
                        foreach (SavedItem set in sets)
                        {
                            UpdateSelectionSet(document, set);
                        }

                        // Tests reference the inserted sets, so they can only be built now.
                        foreach (XElement element in testElements)
                        {
                            tests.Add(BuildClashTest(document, element, fileToDocument));
                        }

                        MergeTests(clashData, tests, result);
                    }
                    finally
                    {
                        transaction.Commit();
                    }
                }
            }
            finally
            {
                foreach (SavedItem item in sets.Concat(tests))
                {
                    item.Dispose();
                }
            }

            return result;
        }


        // Update the first match in place, remove duplicate copies of imported checks and add the missing ones.
        private static void MergeTests(DocumentClashTests clashData, List<ClashTest> tests, ImportResult result)
        {
            var replacedNames = new HashSet<string>(StringComparer.Ordinal);
            var byName = tests.ToDictionary(test => test.DisplayName, StringComparer.Ordinal);
            for (int i = 0; i < clashData.RootTests().Count; i++)
            {
                if (!(clashData.RootTests()[i] is ClashTest existing))
                {
                    continue;
                }

                string name = existing.DisplayName;
                if (!byName.TryGetValue(name, out ClashTest replacement))
                {
                    continue;
                }

                if (replacedNames.Add(name))
                {
                    UpdateTest(clashData, i, replacement);
                    result.UpdatedTests++;
                }
                else
                {
                    int count = clashData.RootTests().Count;
                    clashData.RemoveRootTestAt(i);
                    if (clashData.RootTests().Count != count - 1)
                    {
                        throw new InvalidOperationException($"Не удалось удалить повторную проверку «{name}».");
                    }

                    result.RemovedTests++;
                    i--;
                }
            }

            foreach (ClashTest test in tests)
            {
                if (!replacedNames.Contains(test.DisplayName))
                {
                    clashData.AddRootTestCopy(test);
                }
            }
        }


        // Editing in place keeps the results with their statuses and comments; a replacement would start empty.
        private static void UpdateTest(DocumentClashTests clashData, int index, ClashTest planned)
        {
            var existing = (ClashTest)clashData.RootTests()[index];
            planned.Status = existing.Status == ClashTestStatus.New ? ClashTestStatus.New : ClashTestStatus.Old;
            // The test's own comments are part of the edited settings, so they are carried over.
            ClashGroupingHelpers.CopyComments(existing, planned);

            // TestsEditTestFromCopy returns early after enabling MergeComposites from false to true.
            bool needsSecondPass = !existing.MergeComposites && planned.MergeComposites;
            clashData.TestsEditTestFromCopy(existing, planned);
            if (needsSecondPass)
            {
                clashData.TestsEditTestFromCopy((ClashTest)clashData.RootTests()[index], planned);
            }
        }


        // Build a search set from the XML conditions before modifying the document.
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


        private static ClashTest BuildClashTest(Document document, XElement element, double fileToDocument)
        {
            string name = (string)element.Attribute("name");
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

                using (VariantData value = ParseValue(source, fileToDocument, setName))
                {
                    condition = condition.CompareWith(
                        ToSearchComparison(ClashExchangeXml.ParseComparison(source.Test, setName)), value);
                }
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


        // Every set of this name is replaced by the template's one.
        private static void UpdateSelectionSet(Document document, SavedItem set)
        {
            var items = document.SelectionSets.Value;
            var matches = new List<int>();
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i] is SelectionSet existing && existing.DisplayName == set.DisplayName)
                {
                    matches.Add(i);
                }
            }

            SelectionSetWriter.Replace(document, set, matches, new List<int>());
        }
    }
}
