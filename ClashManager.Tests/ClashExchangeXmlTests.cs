using ClashManager.Helpers;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace ClashManager.Tests
{
    public sealed class ClashExchangeXmlTests
    {
        [Fact]
        public void LegacyAndCurrentElementSetsRemainSeparateAlternatives()
        {
            var rows = new List<ExchangeSearchRow>();
            var skipped = new List<string>();
            Read(new[]
            {
                Set("Old", Condition("Category", "contains", "wstring", "Wall", "LcRevitData"),
                    Condition("Name", "equals", "wstring", "A", "LcRevitData")),
                Set("Current", Condition("Category", "equals", "wstring", "Door")),
                Set("Other", Condition("Name", "equals", "wstring", "B", "LcRevitData_Parameter"))
            }, rows, skipped);

            Assert.Single(skipped);
            Assert.Equal(new[] { "Wall", "A", "Door" }, rows.Select(r => r.GridValue));
            Assert.Equal(new[] { true, false, true }, rows.Select(r => r.StartsGroup));
        }

        [Theory]
        [InlineData("B", "A", "B")]
        [InlineData("A", "B", "A")]
        public void ReadTemplateTests_OnlyExplicitlyIncludedNamesAreReturned(string first, string second, string expected)
        {
            var root = XElement.Parse($"<exchange><clashtest name='{first}'/><clashtest name='{second}'/></exchange>");
            var tests = ClashExchangeXml.ReadTemplateTests(root, new HashSet<string> { first });
            Assert.Equal(expected, (string)Assert.Single(tests).Attribute("name"));
        }


        [Theory]
        [InlineData("<clashtest name='A'/><clashtest name='A'/>")]
        [InlineData("<clashtest/>")]
        [InlineData("<clashtest name='A'/>")]
        [InlineData("")]
        public void ReadTemplateTests_InvalidOrEmptySelectionRejectsImport(string xml)
        {
            var root = XElement.Parse($"<exchange>{xml}</exchange>");
            Assert.Throws<InvalidOperationException>(() => ClashExchangeXml.ReadTemplateTests(root, new HashSet<string>()));
        }


        private const string ElementCategory = "LcRevitData_Element";


        private static XElement Condition(
            string property,
            string test,
            string valueType,
            string valueText,
            string category = ElementCategory,
            string flags = "0")
        {
            return new XElement("condition",
                new XAttribute("test", test),
                new XAttribute("flags", flags),
                category == null
                    ? null
                    : new XElement("category", new XElement("name", new XAttribute("internal", category))),
                property == null
                    ? null
                    : new XElement("property", new XElement("name", new XAttribute("internal", property))),
                valueType == null
                    ? null
                    : new XElement("value", new XElement("data", new XAttribute("type", valueType), valueText)));
        }


        private static XElement Set(string name, params object[] content)
        {
            List<XAttribute> attributes = name == null
                ? new List<XAttribute>()
                : new List<XAttribute> { new XAttribute("name", name) };
            return new XElement("selectionset", attributes, new XElement("findspec", new XElement("conditions", content)));
        }


        private static void Read(
            IEnumerable<XElement> sets,
            List<ExchangeSearchRow> rows,
            List<string> skipped,
            double fileToDocument = 1.0,
            Func<string, bool> isAvailable = null)
        {
            ClashExchangeXml.ReadGridRows(
                sets, fileToDocument, flags => (flags & 1) != 0, flags => (flags & 2) != 0, isAvailable ?? (name => true), rows, skipped);
        }


        [Fact]
        public void SupportedConditions_BecomeRowsInFileOrder()
        {
            List<ExchangeSearchRow> rows = new List<ExchangeSearchRow>();
            List<string> skipped = new List<string>();

            Read(
                new[]
                {
                    Set("Walls", Condition("Walls", "equals", "wstring", "Brick"), Condition("Length", "less_than", "double", "2.5")),
                    Set("Doors", Condition("Doors", "contains", "wstring", "Door"))
                },
                rows,
                skipped);

            Assert.Empty(skipped);
            Assert.Equal(new[] { "Walls", "Length", "Doors" }, rows.Select(row => row.Property).ToArray());
            Assert.Equal(
                new[] { ExchangeComparison.Equal, ExchangeComparison.NumericLessThan, ExchangeComparison.DisplayStringContains },
                rows.Select(row => row.Comparison).ToArray());
            string length = 2.5.ToString("R", CultureInfo.CurrentCulture);
            Assert.Equal(new[] { "Brick", length, "Door" }, rows.Select(row => row.GridValue).ToArray());
        }


        [Fact]
        public void FirstRowOfEachSet_StartsAGroup()
        {
            List<ExchangeSearchRow> rows = new List<ExchangeSearchRow>();
            List<string> skipped = new List<string>();

            Read(
                new[]
                {
                    Set("Walls", Condition("A", "equals", "wstring", "x"), Condition("B", "equals", "wstring", "y")),
                    Set("Doors", Condition("C", "equals", "wstring", "z"))
                },
                rows,
                skipped);

            Assert.Equal(new[] { true, false, true }, rows.Select(row => row.StartsGroup).ToArray());
        }


        [Fact]
        public void StartGroupCondition_StartsAGroupInsideItsSet()
        {
            List<ExchangeSearchRow> rows = new List<ExchangeSearchRow>();
            List<string> skipped = new List<string>();

            Read(
                new[] { Set("Walls", Condition("A", "equals", "wstring", "x"), Condition("B", "equals", "wstring", "y", flags: "2")) },
                rows,
                skipped);

            Assert.Equal(new[] { true, true }, rows.Select(row => row.StartsGroup).ToArray());
        }


        [Fact]
        public void SetWithUnavailableProperty_IsSkippedWhole()
        {
            List<ExchangeSearchRow> rows = new List<ExchangeSearchRow>();
            List<string> skipped = new List<string>();

            Read(
                new[]
                {
                    Set("Walls", Condition("A", "equals", "wstring", "x"), Condition("Missing", "equals", "wstring", "y")),
                    Set("Doors", Condition("C", "equals", "wstring", "z"))
                },
                rows,
                skipped,
                isAvailable: name => name != "Missing");

            Assert.Equal(new[] { "C" }, rows.Select(row => row.Property).ToArray());
            Assert.Contains("свойство «Missing» недоступно", Assert.Single(skipped));
        }


        [Fact]
        public void LinearValues_AreScaledFromFileToDocumentUnits()
        {
            List<ExchangeSearchRow> rows = new List<ExchangeSearchRow>();
            List<string> skipped = new List<string>();

            Read(new[] { Set("A", Condition("L", "equals", "linear", "1000")) }, rows, skipped, fileToDocument: 0.001);

            Assert.Empty(skipped);
            Assert.Equal((1000 * 0.001).ToString("R", CultureInfo.CurrentCulture), Assert.Single(rows).GridValue);
        }


        [Fact]
        public void SetWithOneUnsupportedCondition_IsSkippedWholeWhileOtherSetsLoad()
        {
            List<ExchangeSearchRow> rows = new List<ExchangeSearchRow>();
            List<string> skipped = new List<string>();

            Read(
                new[]
                {
                    Set("Mixed", Condition("A", "equals", "wstring", "x"), Condition("B", "equals", "wstring", "y", category: "Item")),
                    Set("Good", Condition("C", "equals", "wstring", "z"))
                },
                rows,
                skipped);

            Assert.Equal(new[] { "C" }, rows.Select(row => row.Property).ToArray());
            Assert.Single(skipped);
            Assert.Contains("набор «Mixed»", skipped[0]);
            Assert.Contains("условие «B» не поддерживается вкладкой поиска", skipped[0]);
        }


        [Theory]
        [InlineData("otherCategory")]
        [InlineData("noProperty")]
        [InlineData("noValue")]
        [InlineData("negated")]
        public void ConditionUnusableOnTheSearchTab_SkipsItsSet(string reason)
        {
            XElement condition = Condition("P", "equals", "wstring", "v");
            if (reason == "otherCategory")
            {
                condition = Condition("P", "equals", "wstring", "v", category: "Item");
            }
            else if (reason == "noProperty")
            {
                condition = Condition(null, "equals", "wstring", "v");
            }
            else if (reason == "noValue")
            {
                condition = Condition("P", "equals", null, null);
            }
            else if (reason == "negated")
            {
                condition = Condition("P", "equals", "wstring", "v", flags: "1");
            }

            List<ExchangeSearchRow> rows = new List<ExchangeSearchRow>();
            List<string> skipped = new List<string>();

            Read(new[] { Set("A", condition) }, rows, skipped);

            Assert.Empty(rows);
            Assert.Contains("не поддерживается вкладкой поиска", Assert.Single(skipped));
        }


        [Fact]
        public void UnsupportedComparison_SkipsTheSetAndNamesIt()
        {
            List<ExchangeSearchRow> rows = new List<ExchangeSearchRow>();
            List<string> skipped = new List<string>();

            Read(new[] { Set("Walls", Condition("P", "regex", "wstring", "v")) }, rows, skipped);

            Assert.Empty(rows);
            Assert.Contains("неподдерживаемое сравнение «regex»", Assert.Single(skipped));
        }


        [Fact]
        public void MalformedFlags_SkipTheSetInsteadOfFailingTheLoad()
        {
            List<ExchangeSearchRow> rows = new List<ExchangeSearchRow>();
            List<string> skipped = new List<string>();

            Read(new[] { Set("A", Condition("P", "equals", "wstring", "v", flags: "abc")) }, rows, skipped);

            Assert.Empty(rows);
            Assert.Single(skipped);
        }


        [Fact]
        public void SetWithoutAName_IsReportedAsUnknown()
        {
            List<ExchangeSearchRow> rows = new List<ExchangeSearchRow>();
            List<string> skipped = new List<string>();

            Read(new[] { Set(null, Condition("P", "regex", "wstring", "v")) }, rows, skipped);

            Assert.StartsWith("набор «?»", Assert.Single(skipped));
        }


        [Fact]
        public void SetWithoutConditions_GivesNoRowsAndIsNotSkipped()
        {
            List<ExchangeSearchRow> rows = new List<ExchangeSearchRow>();
            List<string> skipped = new List<string>();

            Read(new[] { Set("Empty") }, rows, skipped);

            Assert.Empty(rows);
            Assert.Empty(skipped);
        }


        [Fact]
        public void ValueWithoutAType_SkipsTheSetAsAnUnsupportedType()
        {
            XElement condition = new XElement("condition",
                new XAttribute("test", "equals"),
                new XAttribute("flags", "0"),
                new XElement("category", new XElement("name", new XAttribute("internal", ElementCategory))),
                new XElement("property", new XElement("name", new XAttribute("internal", "P"))),
                new XElement("value", new XElement("data", "text")));
            List<ExchangeSearchRow> rows = new List<ExchangeSearchRow>();
            List<string> skipped = new List<string>();

            Read(new[] { Set("A", condition) }, rows, skipped);

            Assert.Empty(rows);
            Assert.Contains("неподдерживаемый тип значения", Assert.Single(skipped));
        }


        [Theory]
        [InlineData("double", "2.5")]
        [InlineData("float", "0.125")]
        [InlineData("int32", "42")]
        public void GridValue_NumbersUseTheCurrentCulture(string valueType, string valueText)
        {
            ExchangeCondition condition = ClashExchangeXml.ReadCondition(Condition("P", "equals", valueType, valueText));
            double expected = double.Parse(valueText, CultureInfo.InvariantCulture);

            Assert.Equal(expected.ToString("R", CultureInfo.CurrentCulture), ClashExchangeXml.ToGridValue(condition, 1.0, "A"));
        }


        [Theory]
        [InlineData("bool", "1", "True")]
        [InlineData("bool", "TRUE", "True")]
        [InlineData("bool", "0", "False")]
        [InlineData("bool", "false", "False")]
        [InlineData("wstring", "Текст", "Текст")]
        public void GridValue_BoolAndTextAreWrittenAsIs(string valueType, string valueText, string expected)
        {
            ExchangeCondition condition = ClashExchangeXml.ReadCondition(Condition("P", "equals", valueType, valueText));

            Assert.Equal(expected, ClashExchangeXml.ToGridValue(condition, 1.0, "A"));
        }


        [Fact]
        public void GridValue_OfUnrecognizedBool_Throws()
        {
            ExchangeCondition condition = ClashExchangeXml.ReadCondition(Condition("P", "equals", "bool", "yes"));

            Assert.Throws<FormatException>(() => ClashExchangeXml.ToGridValue(condition, 1.0, "A"));
        }


        [Fact]
        public void GridValue_OfUnsupportedType_ThrowsAndNamesTheSet()
        {
            ExchangeCondition condition = ClashExchangeXml.ReadCondition(Condition("P", "equals", "int64", "1"));

            InvalidOperationException error = Assert.Throws<InvalidOperationException>(
                () => ClashExchangeXml.ToGridValue(condition, 1.0, "Walls"));

            Assert.Contains("Walls", error.Message);
            Assert.Contains("int64", error.Message);
        }


        [Fact]
        public void ReadCondition_FillsEveryField()
        {
            XElement element = new XElement("condition",
                new XAttribute("test", "equals"),
                new XAttribute("flags", 5),
                new XElement("category", new XElement("name", new XAttribute("internal", "Cat"))),
                new XElement("property", new XElement("name", new XAttribute("internal", "Prop"))),
                new XElement("value", new XElement("data", new XAttribute("type", "int32"), "7")));

            ExchangeCondition condition = ClashExchangeXml.ReadCondition(element);

            Assert.Equal("Cat", condition.Category);
            Assert.Equal("Prop", condition.Property);
            Assert.Equal("equals", condition.Test);
            Assert.Equal(5, condition.Flags);
            Assert.Equal("int32", condition.ValueType);
            Assert.Equal("7", condition.ValueText);
        }


        [Fact]
        public void ReadCondition_DefaultsCategoryAndFlags_AndLeavesValueEmptyWhenAbsent()
        {
            XElement element = new XElement("condition",
                new XAttribute("test", "prop"),
                new XElement("property", new XElement("name", new XAttribute("internal", "LcOaNodeSourceFile"))));

            ExchangeCondition condition = ClashExchangeXml.ReadCondition(element);

            Assert.Equal(ClashExchangeXml.DefaultCategoryName, condition.Category);
            Assert.Equal(0, condition.Flags);
            Assert.Null(condition.ValueType);
            Assert.Null(condition.ValueText);
        }


        [Theory]
        [InlineData("equals", ExchangeComparison.Equal)]
        [InlineData("not_equals", ExchangeComparison.NotEqual)]
        [InlineData("contains", ExchangeComparison.DisplayStringContains)]
        [InlineData("wildcard", ExchangeComparison.DisplayStringWildcard)]
        [InlineData("less_than", ExchangeComparison.NumericLessThan)]
        [InlineData("less_equal", ExchangeComparison.NumericLessThanOrEqual)]
        [InlineData("greater_equal", ExchangeComparison.NumericGreaterThanOrEqual)]
        [InlineData("greater_than", ExchangeComparison.NumericGreaterThan)]
        [InlineData("within_day", ExchangeComparison.DateTimeWithinDay)]
        [InlineData("within_week", ExchangeComparison.DateTimeWithinWeek)]
        public void ComparisonCodes_AreRecognized(string code, ExchangeComparison expected)
        {
            Assert.Equal(expected, ClashExchangeXml.ParseComparison(code, "A"));
        }


        [Fact]
        public void UnknownComparisonCode_ThrowsAndNamesTheSet()
        {
            InvalidOperationException error = Assert.Throws<InvalidOperationException>(
                () => ClashExchangeXml.ParseComparison("regex", "Walls"));

            Assert.Contains("Walls", error.Message);
            Assert.Contains("regex", error.Message);
        }


        [Theory]
        [InlineData("hard", ExchangeTestType.Hard)]
        [InlineData("hard_conservative", ExchangeTestType.HardConservative)]
        [InlineData("clearance", ExchangeTestType.Clearance)]
        [InlineData("duplicate", ExchangeTestType.Duplicate)]
        public void KnownTestTypeCodes_ImportAsTheirTypes(string code, ExchangeTestType expected)
        {
            Assert.Equal(expected, ClashExchangeXml.ParseTestType(code));
        }


        // Documents current behaviour: a custom test is exported with its own code but comes back as a hard test.
        [Theory]
        [InlineData("custom")]
        [InlineData("hard")]
        [InlineData("something_else")]
        [InlineData(null)]
        public void OtherTestTypeCodes_ImportAsHard(string code)
        {
            Assert.Equal(ExchangeTestType.Hard, ClashExchangeXml.ParseTestType(code));
        }


        [Theory]
        [InlineData("m", ExchangeUnits.Meters)]
        [InlineData("cm", ExchangeUnits.Centimeters)]
        [InlineData("mm", ExchangeUnits.Millimeters)]
        [InlineData("in", ExchangeUnits.Inches)]
        [InlineData("ft", ExchangeUnits.Feet)]
        [InlineData("yd", ExchangeUnits.Yards)]
        [InlineData("km", ExchangeUnits.Kilometers)]
        [InlineData("mi", ExchangeUnits.Miles)]
        [InlineData("um", ExchangeUnits.Micrometers)]
        [InlineData("mil", ExchangeUnits.Mils)]
        [InlineData("uin", ExchangeUnits.Microinches)]
        public void TemplateUnits_AreRecognized(string code, ExchangeUnits expected)
        {
            Assert.True(ClashExchangeXml.TryParseUnits(code, out ExchangeUnits units));
            Assert.Equal(expected, units);
        }


        [Fact]
        public void FileWithoutUnits_IsInFeet()
        {
            Assert.True(ClashExchangeXml.TryParseUnits(null, out ExchangeUnits units));
            Assert.Equal(ExchangeUnits.Feet, units);
        }


        [Theory]
        [InlineData("M")]
        [InlineData("")]
        [InlineData("feet")]
        public void UnknownUnits_AreRejected(string code)
        {
            Assert.False(ClashExchangeXml.TryParseUnits(code, out ExchangeUnits units));
        }


        [Theory]
        [InlineData("0.01", "lcop_selection_set_tree/Template", null)]
        [InlineData("0.01", "lcop_selection_set_tree/Folder/Existing", null)]
        [InlineData("abc", "lcop_selection_set_tree/Template", "неверный допуск «abc»")]
        [InlineData("0.01", "lcop_selection_set_tree/Missing", "Missing» не найден")]
        [InlineData("0.01", "lcop_selection_set_tree/A/B", "A/B» не найден")]
        [InlineData("0.01", null, "не задана сторона выбора")]
        public void ValidateTests_RejectsTestsThatCannotBeImported(string tolerance, string rightLocator, string expectedError)
        {
            XElement Side(string name, string locator) =>
                new XElement(name, new XElement("clashselection", new XElement("locator", locator)));
            XElement test = new XElement("clashtest",
                new XAttribute("name", "T1"),
                new XAttribute("tolerance", tolerance),
                Side("left", "lcop_selection_set_tree/Template"),
                rightLocator == null ? null : Side("right", rightLocator));

            Exception error = Record.Exception(() => ClashExchangeXml.ValidateTests(
                new[] { test },
                new[] { "Template", "A/B" },
                locator => locator == "lcop_selection_set_tree/Folder/Existing"));

            if (expectedError == null)
            {
                Assert.Null(error);
            }
            else
            {
                Assert.Contains(expectedError, Assert.IsType<InvalidOperationException>(error).Message);
            }
        }
    }
}
