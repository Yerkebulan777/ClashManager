using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace ClashManager.Helpers
{
    public enum ExchangeComparison
    {
        Equal,
        NotEqual,
        DisplayStringContains,
        DisplayStringWildcard,
        NumericLessThan,
        NumericLessThanOrEqual,
        NumericGreaterThanOrEqual,
        NumericGreaterThan,
        DateTimeWithinDay,
        DateTimeWithinWeek
    }


    public enum ExchangeTestType
    {
        Hard,
        HardConservative,
        Clearance,
        Duplicate
    }


    public enum ExchangeUnits
    {
        Meters,
        Centimeters,
        Millimeters,
        Inches,
        Feet,
        Yards,
        Kilometers,
        Miles,
        Micrometers,
        Mils,
        Microinches
    }


    // One <condition> of a <selectionset>, as written in the file.
    internal sealed class ExchangeCondition
    {
        public string Category { get; set; }
        public string Property { get; set; }
        // "prop" and "no_prop" test for the property itself and carry no value.
        public string Test { get; set; }
        public int Flags { get; set; }
        // Null when the condition has no <value> or the value has no type.
        public string ValueType { get; set; }
        // Null only when the condition has no <value>.
        public string ValueText { get; set; }
    }


    // A search-tab row read from an exchange file.
    internal sealed class ExchangeSearchRow
    {
        public string Property { get; set; }
        public ExchangeComparison Comparison { get; set; }
        public string GridValue { get; set; }
        // Alternative to the rows before it: first row of its <selectionset> (sets are alternatives, rows inside a set must all match)
        // or a condition with the StartGroup flag.
        public bool StartsGroup { get; set; }
    }


    // Vocabulary of the Navisworks exchange XML: units, test types, comparisons, and <selectionset> conditions.
    // Shared by template import and report export; nothing here touches the document.
    internal static class ClashExchangeXml
    {
        // Properties without a category (e.g. LcOaNodeSourceFile) live in the "Item" category.
        public const string DefaultCategoryName = "LcOaNode";
        public const string SelectionSetTreePrefix = "lcop_selection_set_tree/";


        // A file without a units attribute is in feet.
        public static bool TryParseUnits(string value, out ExchangeUnits units)
        {
            switch (value)
            {
                case "m": units = ExchangeUnits.Meters; return true;
                case "cm": units = ExchangeUnits.Centimeters; return true;
                case "mm": units = ExchangeUnits.Millimeters; return true;
                case "in": units = ExchangeUnits.Inches; return true;
                case "ft":
                case null: units = ExchangeUnits.Feet; return true;
                case "yd": units = ExchangeUnits.Yards; return true;
                case "km": units = ExchangeUnits.Kilometers; return true;
                case "mi": units = ExchangeUnits.Miles; return true;
                case "um": units = ExchangeUnits.Micrometers; return true;
                case "mil": units = ExchangeUnits.Mils; return true;
                case "uin": units = ExchangeUnits.Microinches; return true;
                default: units = ExchangeUnits.Feet; return false;
            }
        }


        // "hard", "custom", and anything unknown import as a plain hard test.
        public static ExchangeTestType ParseTestType(string value)
        {
            switch (value)
            {
                case "hard_conservative": return ExchangeTestType.HardConservative;
                case "clearance": return ExchangeTestType.Clearance;
                case "duplicate": return ExchangeTestType.Duplicate;
                default: return ExchangeTestType.Hard;
            }
        }


        public static ExchangeComparison ParseComparison(string test, string setName)
        {
            switch (test)
            {
                case "equals": return ExchangeComparison.Equal;
                case "not_equals": return ExchangeComparison.NotEqual;
                case "contains": return ExchangeComparison.DisplayStringContains;
                case "wildcard": return ExchangeComparison.DisplayStringWildcard;
                case "less_than": return ExchangeComparison.NumericLessThan;
                case "less_equal": return ExchangeComparison.NumericLessThanOrEqual;
                case "greater_equal": return ExchangeComparison.NumericGreaterThanOrEqual;
                case "greater_than": return ExchangeComparison.NumericGreaterThan;
                case "within_day": return ExchangeComparison.DateTimeWithinDay;
                case "within_week": return ExchangeComparison.DateTimeWithinWeek;
                default: throw new InvalidOperationException($"Набор «{setName}»: неподдерживаемое сравнение «{test}».");
            }
        }


        public static ExchangeCondition ReadCondition(XElement element)
        {
            XElement data = element.Element("value")?.Element("data");
            return new ExchangeCondition
            {
                Category = (string)element.Element("category")?.Element("name")?.Attribute("internal") ?? DefaultCategoryName,
                Property = (string)element.Element("property")?.Element("name")?.Attribute("internal"),
                Test = (string)element.Attribute("test"),
                Flags = int.Parse((string)element.Attribute("flags") ?? "0", CultureInfo.InvariantCulture),
                ValueType = (string)data?.Attribute("type"),
                ValueText = data?.Value
            };
        }


        // The search grid parses values with the current culture, so numbers and booleans are written the way it reads them.
        public static string ToGridValue(ExchangeCondition condition, double fileToDocument, string setName)
        {
            switch (condition.ValueType)
            {
                case "linear": return (ParseDouble(condition.ValueText) * fileToDocument).ToString("R", CultureInfo.CurrentCulture);
                case "float":
                case "double": return ParseDouble(condition.ValueText).ToString("R", CultureInfo.CurrentCulture);
                case "bool": return ParseBool(condition.ValueText).ToString();
                case "int32": return int.Parse(condition.ValueText, CultureInfo.InvariantCulture).ToString(CultureInfo.CurrentCulture);
                case "wstring": return condition.ValueText;
                default: throw new InvalidOperationException($"Набор «{setName}»: неподдерживаемый тип значения «{condition.ValueType}».");
            }
        }


        /// <summary>
        /// Search-tab rows from the given <selectionset> elements. Only plain value comparisons on
        /// the current or legacy Revit element category become rows; a set is loaded whole or skipped whole,
        /// so a skipped condition never changes what the rest would match.
        /// </summary>
        public static void ReadGridRows(
            IEnumerable<XElement> selectionSets,
            double fileToDocument,
            Func<int, bool> isUnsupportedFlags,
            Func<int, bool> startsGroup,
            Func<string, bool> isPropertyAvailable,
            List<ExchangeSearchRow> rows,
            List<string> skipped)
        {
            foreach (XElement set in selectionSets)
            {
                string setName = (string)set.Attribute("name") ?? "?";
                List<ExchangeSearchRow> setRows = new List<ExchangeSearchRow>();
                try
                {
                    foreach (XElement element in set.Element("findspec")?.Element("conditions")?.Elements("condition") ?? Enumerable.Empty<XElement>())
                    {
                        ExchangeCondition condition = ReadCondition(element);
                        if ((condition.Category != NavisSearchHelper.ElementCategoryName
                            && condition.Category != NavisSearchHelper.LegacyElementCategoryName) || condition.Property == null
                            || condition.ValueText == null || isUnsupportedFlags(condition.Flags))
                        {
                            throw new InvalidOperationException($"условие «{condition.Property ?? "?"}» не поддерживается вкладкой поиска");
                        }

                        if (!isPropertyAvailable(condition.Property))
                        {
                            throw new InvalidOperationException($"свойство «{condition.Property}» недоступно в текущей модели");
                        }

                        setRows.Add(new ExchangeSearchRow
                        {
                            Property = condition.Property,
                            Comparison = ParseComparison(condition.Test, setName),
                            GridValue = ToGridValue(condition, fileToDocument, setName),
                            StartsGroup = startsGroup(condition.Flags)
                        });
                    }

                    if (setRows.Count > 0)
                    {
                        setRows[0].StartsGroup = true;
                    }

                    rows.AddRange(setRows);
                }
                catch (Exception ex) when (ex is InvalidOperationException || ex is FormatException || ex is OverflowException)
                {
                    skipped.Add($"набор «{setName}»: {ex.Message}");
                }
            }
        }


        public const string NothingSelectedMessage = "Отметьте хотя бы одну проверку для запуска и отчёта.";


        // Validate the same test list for preview, replacement and import.
        public static List<XElement> ReadTemplateTests(XElement root, ISet<string> included = null)
        {
            if (!TryParseUnits((string)root.Attribute("units"), out _))
            {
                throw new InvalidOperationException("Неизвестные единицы измерения XML-шаблона.");
            }

            var names = new HashSet<string>(StringComparer.Ordinal);
            var tests = new List<XElement>();
            foreach (XElement test in root.Descendants("clashtest"))
            {
                string name = (string)test.Attribute("name");
                if (string.IsNullOrWhiteSpace(name))
                {
                    throw new InvalidOperationException("В XML-шаблоне есть проверка без имени.");
                }

                if (!names.Add(name))
                {
                    throw new InvalidOperationException($"В XML-шаблоне повторяется имя проверки «{name}».");
                }

                if (included == null || included.Contains(name))
                {
                    tests.Add(test);
                }
            }

            if (names.Count == 0)
            {
                throw new InvalidOperationException("В XML-шаблоне нет проверок коллизий.");
            }

            if (tests.Count == 0)
            {
                throw new InvalidOperationException(NothingSelectedMessage);
            }

            return tests;
        }


        /// <summary>Finds broken tests before the import starts changing the document.</summary>
        public static void ValidateTests(IEnumerable<XElement> tests, ICollection<string> templateSetNames, Func<string, bool> existsInDocument)
        {
            foreach (XElement test in tests)
            {
                string testName = (string)test.Attribute("name");
                string tolerance = (string)test.Attribute("tolerance") ?? "0";
                if (!double.TryParse(tolerance, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                    || double.IsNaN(value) || double.IsInfinity(value))
                {
                    throw new InvalidOperationException($"Проверка «{testName}»: неверный допуск «{tolerance}».");
                }

                foreach (string side in new[] { "left", "right" })
                {
                    XElement selection = test.Element(side)?.Element("clashselection")
                        ?? throw new InvalidOperationException($"Проверка «{testName}»: не задана сторона выбора.");
                    foreach (XElement locator in selection.Elements("locator"))
                    {
                        // Template sets are inserted at the root; a "/" in a locator always means a folder.
                        bool isTemplateSet = locator.Value.StartsWith(SelectionSetTreePrefix, StringComparison.Ordinal)
                            && locator.Value.IndexOf('/', SelectionSetTreePrefix.Length) < 0
                            && templateSetNames.Contains(locator.Value.Substring(SelectionSetTreePrefix.Length));
                        if (!isTemplateSet && !existsInDocument(locator.Value))
                        {
                            throw new InvalidOperationException($"Проверка «{testName}»: набор «{locator.Value}» не найден.");
                        }
                    }
                }
            }
        }


        private static bool ParseBool(string text)
        {
            if (text == "1" || text.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
            if (text == "0" || text.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;
            throw new FormatException($"неверное логическое значение «{text}»");
        }


        private static double ParseDouble(string value)
        {
            return double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
        }
    }
}
