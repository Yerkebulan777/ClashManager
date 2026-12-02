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
        Duplicate,
        Custom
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
    }


    // Vocabulary of the Navisworks exchange XML: units, test types, comparisons, and <selectionset> conditions.
    // Shared by template import and report export; nothing here touches the document.
    internal static class ClashExchangeXml
    {
        // Properties without a category (e.g. LcOaNodeSourceFile) live in the "Item" category.
        public const string DefaultCategoryName = "LcOaNode";
        public const string SelectionSetTreePrefix = "lcop_selection_set_tree/";


        public static string GetUnitsCode(ExchangeUnits units)
        {
            switch (units)
            {
                case ExchangeUnits.Centimeters: return "cm";
                case ExchangeUnits.Millimeters: return "mm";
                case ExchangeUnits.Inches: return "in";
                case ExchangeUnits.Feet: return "ft";
                case ExchangeUnits.Yards: return "yd";
                case ExchangeUnits.Kilometers: return "km";
                case ExchangeUnits.Miles: return "mi";
                case ExchangeUnits.Micrometers: return "um";
                case ExchangeUnits.Mils: return "mil";
                case ExchangeUnits.Microinches: return "uin";
                default: return "m";
            }
        }


        // Accepts every code GetUnitsCode writes, so an exported report can be used as a template.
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


        public static string GetTestTypeCode(ExchangeTestType testType)
        {
            switch (testType)
            {
                case ExchangeTestType.HardConservative: return "hard_conservative";
                case ExchangeTestType.Clearance: return "clearance";
                case ExchangeTestType.Duplicate: return "duplicate";
                case ExchangeTestType.Custom: return "custom";
                default: return "hard";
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
        /// <paramref name="elementCategoryName" /> become rows; a set is loaded whole or skipped whole,
        /// so a skipped condition never changes what the rest would match.
        /// </summary>
        public static void ReadGridRows(
            IEnumerable<XElement> selectionSets,
            double fileToDocument,
            string elementCategoryName,
            Func<int, bool> isGrouped,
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
                        if (condition.Category != elementCategoryName || condition.Property == null
                            || condition.ValueText == null || isGrouped(condition.Flags))
                        {
                            throw new InvalidOperationException($"условие «{condition.Property ?? "?"}» не поддерживается вкладкой поиска");
                        }

                        setRows.Add(new ExchangeSearchRow
                        {
                            Property = condition.Property,
                            Comparison = ParseComparison(condition.Test, setName),
                            GridValue = ToGridValue(condition, fileToDocument, setName)
                        });
                    }

                    rows.AddRange(setRows);
                }
                catch (Exception ex) when (ex is InvalidOperationException || ex is FormatException || ex is OverflowException)
                {
                    skipped.Add($"набор «{setName}»: {ex.Message}");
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
