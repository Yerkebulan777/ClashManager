using ClosedXML.Excel;
using ClashManager.Helpers;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml.Linq;
using System.Xml.Xsl;
using Xunit;

namespace ClashManager.Tests
{
    public sealed class ClashExportTests : IDisposable
    {
        private readonly string _tempDir;

        public ClashExportTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "ClashManagerTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_tempDir))
                {
                    Directory.Delete(_tempDir, true);
                }
            }
            catch
            {
            }
        }

        [Fact]
        public void XmlExporter_ProducesStandardNavisworksExchangeSchema_WithInvariantFormatting()
        {
            CultureInfo originalCulture = Thread.CurrentThread.CurrentCulture;
            try
            {
                // Russian culture uses ',' as decimal separator; XML attributes must still use '.'.
                Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");

                ClashReportData report = CreateSampleReport();
                string xmlPath = Path.Combine(_tempDir, "report.xml");

                ExportHelpers.ExportReport(report, ClashExportFormat.Xml, xmlPath);

                Assert.True(File.Exists(xmlPath));
                XDocument doc = XDocument.Load(xmlPath);
                XElement exchange = doc.Root;
                Assert.NotNull(exchange);
                Assert.Equal("exchange", exchange.Name.LocalName);
                Assert.Equal("m", (string)exchange.Attribute("units"));
                Assert.Equal("SampleProject.nwf", (string)exchange.Attribute("filename"));

                XElement clashTest = exchange.Descendants("clashtest").Single();
                Assert.Equal("AR vs KR <Test>", (string)clashTest.Attribute("name"));
                Assert.Equal("0.05", (string)clashTest.Attribute("tolerance"));

                XElement summary = clashTest.Element("summary");
                Assert.NotNull(summary);
                Assert.Equal("3", (string)summary.Attribute("total"));
                Assert.Equal("1", (string)summary.Attribute("new"));
                Assert.Equal("1", (string)summary.Attribute("active"));
                Assert.Equal("1", (string)summary.Attribute("approved"));

                XElement group = clashTest.Element("clashresults")?.Element("clashgroup");
                Assert.NotNull(group);
                Assert.Equal("Group 1", (string)group.Attribute("name"));
                List<XElement> groupedResults = group.Element("clashresults").Elements("clashresult").ToList();
                Assert.Equal(2, groupedResults.Count);
                Assert.Equal("Group 1", (string)groupedResults[0].Element("parentgroup"));

                XElement pos = groupedResults[0].Element("clashpoint")?.Element("pos3f");
                Assert.NotNull(pos);
                Assert.Equal("12.345", (string)pos.Attribute("x"));
                Assert.Equal("-4.5", (string)pos.Attribute("y"));
                Assert.Equal("3.2", (string)pos.Attribute("z"));

                List<XElement> clashObjects = groupedResults[0].Element("clashobjects").Elements("clashobject").ToList();
                Assert.Equal(2, clashObjects.Count);
                Assert.Equal("Wall-01", clashObjects[0].Element("pathlink").Elements("node").Last().Value);
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = originalCulture;
            }
        }

        [Fact]
        public void XmlExporter_OutputTransformsWithNavisworksStandardXslt()
        {
            string xslPath = @"C:\Program Files\Autodesk\Navisworks Manage 2026\en-US\stylesheets\clash_report_html_tabular.xsl";
            if (!File.Exists(xslPath))
            {
                return;
            }

            ClashReportData report = CreateSampleReport();
            string xmlPath = Path.Combine(_tempDir, "navis_xslt_input.xml");
            string transformedHtmlPath = Path.Combine(_tempDir, "navis_xslt_output.html");

            ExportHelpers.ExportReport(report, ClashExportFormat.Xml, xmlPath);

            XslCompiledTransform transform = new XslCompiledTransform();
            transform.Load(xslPath);
            transform.Transform(xmlPath, transformedHtmlPath);

            string html = File.ReadAllText(transformedHtmlPath);
            Assert.Contains("AR vs KR &lt;Test&gt;", html);
            Assert.Contains("Group 1", html);
            Assert.Contains("Clash 1", html);
            Assert.DoesNotContain("width=\"95\" height=\"95\"", html, StringComparison.OrdinalIgnoreCase);

            List<int> rowColumnCounts = GetMainTableRowColumnCounts(html);
            Assert.Equal(6, rowColumnCounts.Count);
            Assert.Single(rowColumnCounts.Distinct());
        }

        [Fact]
        public void XmlExporter_WithAsymmetricSourceFile_EmitsConsistentSmartTagsAndSubMillimeterPrecision()
        {
            ClashReportObject item1WithFile = new ClashReportObject(
                "11111111-1111-1111-1111-111111111111",
                "Wall-01",
                "Walls",
                "AR_01.nwc",
                new[] { "Model", "Wall-01" });

            ClashReportObject item2WithoutFile = new ClashReportObject(
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                Array.Empty<string>());

            ClashReportResult resolved = new ClashReportResult(
                Guid.NewGuid(),
                "Resolved Clash",
                null,
                ClashItemStatus.Resolved,
                -0.0004,
                string.Empty,
                string.Empty,
                2,
                new DateTime(2026, 12, 1, 9, 0, 0),
                string.Empty,
                null,
                string.Empty,
                new DateTime(2026, 12, 1, 10, 0, 0),
                "Reviewer",
                new ClashPoint3D(1.0004, 2, 3),
                item1WithFile,
                item2WithoutFile,
                Array.Empty<ClashReportComment>());

            ClashReportTest test = new ClashReportTest(
                "Precision Test",
                "По пересечению",
                "hard",
                "Выполнена",
                "complete",
                0.0005,
                0.5,
                false,
                false,
                false,
                null,
                1,
                0,
                0,
                0,
                0,
                1,
                new ClashReportEntry[] { resolved });

            ClashReportData report = new ClashReportData(
                "PrecisionDoc",
                "PrecisionDoc.nwf",
                "m",
                new DateTime(2026, 12, 1, 12, 0, 0),
                new[] { test });

            string xmlPath = Path.Combine(_tempDir, "asymmetric.xml");
            ExportHelpers.ExportReport(report, ClashExportFormat.Xml, xmlPath);

            XDocument doc = XDocument.Load(xmlPath);
            XElement clashTest = doc.Descendants("clashtest").Single();
            Assert.Equal("0.0005", (string)clashTest.Attribute("tolerance"));
            XElement result = clashTest.Descendants("clashresult").Single();
            Assert.Null(result.Attribute("href"));
            Assert.Equal("-0.0004", (string)result.Attribute("distance"));
            Assert.Equal("1.0004", (string)result.Element("clashpoint").Element("pos3f").Attribute("x"));

            List<XElement> objects = result.Element("clashobjects").Elements("clashobject").ToList();
            Assert.Equal(2, objects.Count);
            Assert.All(objects, obj => Assert.Single(obj.Element("smarttags").Elements("smarttag")));
            Assert.Equal("AR_01.nwc", objects[0].Element("smarttags").Element("smarttag").Element("value").Value);
            Assert.Equal(string.Empty, objects[1].Element("smarttags").Element("smarttag").Element("value").Value);

            string htmlPath = Path.Combine(_tempDir, "asymmetric.html");
            ExportHelpers.ExportReport(report, ClashExportFormat.Html, htmlPath);
            string html = File.ReadAllText(htmlPath);
            Assert.Contains("Приоритет", html);
            Assert.Contains("Дата решения", html);
            Assert.Contains("Кем решено", html);
            Assert.Contains("Reviewer", html);
            Assert.Contains("Файл-источник", html);
            Assert.Contains("AR_01.nwc", html);
            Assert.Contains("-0.0004", html);
            Assert.DoesNotContain("Расположение сетки", html);
            Assert.DoesNotContain("Описание", html);
        }

        [Fact]
        public void HtmlExporter_ProducesNavisworksTabularHtml_AndEscapesSpecialCharacters()
        {
            ClashReportData report = CreateSampleReport();
            string htmlPath = Path.Combine(_tempDir, "report.html");

            File.WriteAllText(htmlPath, "stale");

            ExportHelpers.ExportReport(report, ClashExportFormat.Html, htmlPath);

            string html = File.ReadAllText(htmlPath);
            Assert.Contains("table.testSummaryTable", html);
            Assert.Contains("table.mainTable", html);
            Assert.Contains("class=\"clashGroupRow\"", html);
            Assert.Contains("class=\"childRow\"", html);
            Assert.Contains("class=\"childRowLast\"", html);

            // Escaped test name & XSS payload in description
            Assert.Contains("AR vs KR &lt;Test&gt;", html);
            Assert.DoesNotContain("<script>alert(1)</script>", html);
            Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html);
            Assert.Contains("X:12.345", html);
            Assert.Contains("Y:-4.5", html);
            Assert.Contains("Z:3.2", html);
            Assert.Contains("Wall-01", html);

            List<int> rowColumnCounts = GetMainTableRowColumnCounts(html);
            Assert.Equal(6, rowColumnCounts.Count);
            Assert.Single(rowColumnCounts.Distinct());
        }

        [Fact]
        public void ExcelExporter_CreatesSummaryAndDetailsSheets()
        {
            ClashReportData report = CreateSampleReport();
            string xlsxPath = Path.Combine(_tempDir, "report.xlsx");

            ExportHelpers.ExportReport(report, ClashExportFormat.Excel, xlsxPath);

            Assert.True(File.Exists(xlsxPath));
            using (XLWorkbook wb = new XLWorkbook(xlsxPath))
            {
                IXLWorksheet summary = wb.Worksheet("Коллизии");
                Assert.Equal("AR vs KR <Test>", summary.Cell(2, 1).GetString());
                Assert.Equal(50.0, summary.Cell(2, 2).GetDouble());
                Assert.Equal(3, summary.Cell(2, 3).GetValue<int>());

                IXLWorksheet details = wb.Worksheet("Детали");
                Assert.Equal("Group 1", details.Cell(2, 2).GetString());
                Assert.Equal("Clash 1", details.Cell(2, 3).GetString());
                Assert.Equal("Clash 3", details.Cell(4, 3).GetString());
            }
        }

        [Fact]
        public void EmptyReport_ExportsValidXmlHtmlAndExcel()
        {
            ClashReportData empty = new ClashReportData(
                "EmptyDoc",
                string.Empty,
                "mm",
                new DateTime(2026, 12, 1, 12, 0, 0),
                Array.Empty<ClashReportTest>());

            string xmlPath = Path.Combine(_tempDir, "empty.xml");
            string htmlPath = Path.Combine(_tempDir, "empty.html");
            string xlsxPath = Path.Combine(_tempDir, "empty.xlsx");

            ExportHelpers.ExportReport(empty, ClashExportFormat.Xml, xmlPath);
            ExportHelpers.ExportReport(empty, ClashExportFormat.Html, htmlPath);
            ExportHelpers.ExportReport(empty, ClashExportFormat.Excel, xlsxPath);

            XDocument doc = XDocument.Load(xmlPath);
            Assert.Empty(doc.Descendants("clashtest"));

            string html = File.ReadAllText(htmlPath);
            Assert.Contains("Отчет о конфликтах", html);

            using (XLWorkbook wb = new XLWorkbook(xlsxPath))
            {
                Assert.True(wb.Worksheets.Contains("Коллизии"));
                Assert.True(wb.Worksheets.Contains("Детали"));
            }
        }

        [Theory]
        [InlineData("report.html", 1, ClashExportFormat.Html)]
        [InlineData("REPORT.HTM", 3, ClashExportFormat.Html)]
        [InlineData("report.xml", 1, ClashExportFormat.Xml)]
        [InlineData("report.xlsx", 1, ClashExportFormat.Excel)]
        [InlineData("report", 2, ClashExportFormat.Xml)]
        [InlineData("report", 3, ClashExportFormat.Excel)]
        public void ResolveExporter_ResolvesByExtensionOrFilterIndex(string fileName, int filterIndex, ClashExportFormat expected)
        {
            IClashReportExporter exporter = ExportHelpers.ResolveExporter(fileName, filterIndex);
            Assert.Equal(expected, exporter.Format);
        }

        [Fact]
        public void ExportReport_ValidatesArguments()
        {
            ClashReportData report = CreateSampleReport();
            Assert.Throws<ArgumentNullException>(() => ExportHelpers.ExportReport((ClashReportData)null, ClashExportFormat.Html, "out.html"));
            Assert.Throws<ArgumentException>(() => ExportHelpers.ExportReport(report, ClashExportFormat.Xml, "   "));
            Assert.Throws<ArgumentOutOfRangeException>(() => ExportHelpers.GetExporter((ClashExportFormat)999));
        }

        [Fact]
        public void XmlExporter_SanitizesIllegalControlCharacters_AndPreservesCustomElementIdLabel()
        {
            ClashReportObject item1 = new ClashReportObject(
                "123456",
                "Wall\u0000-01",
                "Walls\u0001",
                "AR\u000B_01.nwc",
                new[] { "Model\u001F", "Wall-01" },
                "ID объекта");

            ClashReportObject item2 = new ClashReportObject(
                "A1F",
                "Beam-02",
                "Framing",
                "KR_01.nwc",
                new[] { "Model", "Beam-02" },
                "Entity Handle");

            ClashReportComment comment = new ClashReportComment(
                7,
                "User\u0000Name",
                new DateTime(2026, 12, 1, 10, 0, 0),
                "Bad\u000Bchar\u001Fcomment");

            ClashReportResult result = new ClashReportResult(
                Guid.NewGuid(),
                "Clash\u0000Name",
                null,
                ClashItemStatus.New,
                -0.02,
                "A-1\u0001",
                "Desc\u000Ctext",
                1,
                null,
                "Assignee\u0002",
                null,
                string.Empty,
                null,
                string.Empty,
                new ClashPoint3D(1, 2, 3),
                item1,
                item2,
                new[] { comment });

            ClashReportTest test = new ClashReportTest(
                "Test\u0000Name",
                "По пересечению",
                "hard",
                "Выполнена",
                "complete",
                0.05,
                50.0,
                false,
                false,
                false,
                null,
                1,
                1,
                0,
                0,
                0,
                0,
                new ClashReportEntry[] { result });

            ClashReportData report = new ClashReportData(
                "Doc\u0000Title",
                "Doc\u0001.nwf",
                "m",
                new DateTime(2026, 12, 1, 12, 0, 0),
                new[] { test });

            string xmlPath = Path.Combine(_tempDir, "sanitized.xml");
            ExportHelpers.ExportReport(report, ClashExportFormat.Xml, xmlPath);

            XDocument doc = XDocument.Load(xmlPath);
            XElement clashTest = doc.Descendants("clashtest").Single();
            Assert.Equal("TestName", (string)clashTest.Attribute("name"));

            XElement clashResult = clashTest.Descendants("clashresult").Single();
            Assert.Equal("ClashName", (string)clashResult.Attribute("name"));
            Assert.Equal("Desctext", clashResult.Element("description").Value);
            Assert.Equal("Badcharcomment", clashResult.Element("comments").Element("comment").Element("body").Value);

            List<XElement> objects = clashResult.Element("clashobjects").Elements("clashobject").ToList();
            Assert.Equal("ID объекта", objects[0].Element("objectattribute").Element("name").Value);
            Assert.Equal("123456", objects[0].Element("objectattribute").Element("value").Value);
            Assert.Equal("Entity Handle", objects[1].Element("objectattribute").Element("name").Value);

            string htmlPath = Path.Combine(_tempDir, "custom_label.html");
            ExportHelpers.ExportReport(report, ClashExportFormat.Html, htmlPath);
            string html = File.ReadAllText(htmlPath);
            Assert.Matches(@"<i>\s*ID объекта\s*</i>:\s*123456", html);
            Assert.Matches(@"<i>\s*Entity Handle\s*</i>:\s*A1F", html);
        }

        [Fact]
        public void Exporters_WhenAllPrioritiesAreZero_OmitPriorityColumnInXmlAndHtml()
        {
            ClashReportResult result = new ClashReportResult(
                Guid.NewGuid(),
                "Zero Priority Clash",
                null,
                ClashItemStatus.Active,
                -0.01,
                string.Empty,
                string.Empty,
                0,
                null,
                string.Empty,
                null,
                string.Empty,
                null,
                string.Empty,
                null,
                ClashReportObject.Empty,
                ClashReportObject.Empty,
                Array.Empty<ClashReportComment>());

            ClashReportTest test = new ClashReportTest(
                "Zero Priority Test",
                "По пересечению",
                "hard",
                "Выполнена",
                "complete",
                0.05,
                50.0,
                false,
                false,
                false,
                null,
                1,
                0,
                1,
                0,
                0,
                0,
                new ClashReportEntry[] { result });

            ClashReportData report = new ClashReportData(
                "ZeroPriorityDoc",
                "ZeroPriorityDoc.nwf",
                "m",
                new DateTime(2026, 12, 1, 12, 0, 0),
                new[] { test });

            string xmlPath = Path.Combine(_tempDir, "zero_priority.xml");
            ExportHelpers.ExportReport(report, ClashExportFormat.Xml, xmlPath);
            XDocument doc = XDocument.Load(xmlPath);
            Assert.Empty(doc.Descendants("priority"));

            string htmlPath = Path.Combine(_tempDir, "zero_priority.html");
            ExportHelpers.ExportReport(report, ClashExportFormat.Html, htmlPath);
            string html = File.ReadAllText(htmlPath);
            Assert.DoesNotContain("Приоритет", html);
        }

        [Fact]
        public void Exporters_HandleNaNAndInfinityGracefully_AcrossXmlHtmlAndExcel()
        {
            ClashReportResult nonFiniteResult = new ClashReportResult(
                Guid.NewGuid(),
                "NonFinite Clash",
                null,
                ClashItemStatus.New,
                double.NaN,
                string.Empty,
                string.Empty,
                0,
                null,
                string.Empty,
                null,
                string.Empty,
                null,
                string.Empty,
                new ClashPoint3D(double.PositiveInfinity, double.NaN, 1.0004),
                ClashReportObject.Empty,
                ClashReportObject.Empty,
                Array.Empty<ClashReportComment>());

            ClashReportResult subMillimeterPointResult = new ClashReportResult(
                Guid.NewGuid(),
                "SubMm Point Clash",
                null,
                ClashItemStatus.New,
                -0.0004,
                string.Empty,
                string.Empty,
                0,
                null,
                string.Empty,
                null,
                string.Empty,
                null,
                string.Empty,
                new ClashPoint3D(1.0004, 2, 3),
                ClashReportObject.Empty,
                ClashReportObject.Empty,
                Array.Empty<ClashReportComment>());

            ClashReportTest test = new ClashReportTest(
                "NonFinite Test",
                "По пересечению",
                "hard",
                "Выполнена",
                "complete",
                double.NaN,
                double.PositiveInfinity,
                false,
                false,
                false,
                null,
                2,
                2,
                0,
                0,
                0,
                0,
                new ClashReportEntry[] { nonFiniteResult, subMillimeterPointResult });

            ClashReportData report = new ClashReportData(
                "NonFiniteDoc",
                "NonFiniteDoc.nwf",
                "m",
                new DateTime(2026, 12, 1, 12, 0, 0),
                new[] { test });

            string xmlPath = Path.Combine(_tempDir, "nonfinite.xml");
            string htmlPath = Path.Combine(_tempDir, "nonfinite.html");
            string xlsxPath = Path.Combine(_tempDir, "nonfinite.xlsx");

            ExportHelpers.ExportReport(report, ClashExportFormat.Xml, xmlPath);
            ExportHelpers.ExportReport(report, ClashExportFormat.Html, htmlPath);
            ExportHelpers.ExportReport(report, ClashExportFormat.Excel, xlsxPath);

            XDocument doc = XDocument.Load(xmlPath);
            XElement clashTest = doc.Descendants("clashtest").Single();
            Assert.Equal("0", (string)clashTest.Attribute("tolerance"));
            XElement firstResult = clashTest.Descendants("clashresult").First();
            Assert.Equal("0", (string)firstResult.Attribute("distance"));
            Assert.Equal("0", (string)firstResult.Element("clashpoint").Element("pos3f").Attribute("x"));
            Assert.Equal("1.0004", (string)firstResult.Element("clashpoint").Element("pos3f").Attribute("z"));

            string html = File.ReadAllText(htmlPath);
            Assert.Matches(@"X:0,\s*Y:0,\s*Z:1\.0004", html);
            Assert.Matches(@"X:1\.0004,\s*Y:2,\s*Z:3", html);

            using (XLWorkbook wb = new XLWorkbook(xlsxPath))
            {
                IXLWorksheet summary = wb.Worksheet("Коллизии");
                Assert.Equal(0.0, summary.Cell(2, 2).GetDouble());

                IXLWorksheet details = wb.Worksheet("Детали");
                Assert.Equal(0.0, details.Cell(2, 5).GetDouble());
                Assert.True(details.Cell(2, 7).IsEmpty());
                Assert.True(details.Cell(2, 8).IsEmpty());
                Assert.Equal(1.0004, details.Cell(2, 9).GetDouble());
            }
        }

        private static List<int> GetMainTableRowColumnCounts(string html)
        {
            Match tableMatch = Regex.Match(html, "<table\\s+class=\"mainTable\"[^>]*>([\\s\\S]*?)</table>", RegexOptions.IgnoreCase);
            Assert.True(tableMatch.Success, "Expected mainTable in transformed HTML.");

            List<int> counts = new List<int>();
            foreach (Match rowMatch in Regex.Matches(tableMatch.Groups[1].Value, "<tr\\b[^>]*>([\\s\\S]*?)</tr>", RegexOptions.IgnoreCase))
            {
                int cols = 0;
                foreach (Match cellMatch in Regex.Matches(rowMatch.Groups[1].Value, "<td\\b([^>]*)>", RegexOptions.IgnoreCase))
                {
                    Match colspanMatch = Regex.Match(cellMatch.Groups[1].Value, "colspan\\s*=\\s*\"?(\\d+)\"?", RegexOptions.IgnoreCase);
                    cols += colspanMatch.Success ? int.Parse(colspanMatch.Groups[1].Value, CultureInfo.InvariantCulture) : 1;
                }

                counts.Add(cols);
            }

            return counts;
        }

        private static ClashReportData CreateSampleReport()
        {
            ClashReportObject item1 = new ClashReportObject(
                "11111111-1111-1111-1111-111111111111",
                "Wall-01",
                "Walls",
                "AR_01.nwc",
                new[] { "Model", "Level 1", "Wall-01" });

            ClashReportObject item2 = new ClashReportObject(
                "22222222-2222-2222-2222-222222222222",
                "Beam-02",
                "Framing",
                "KR_01.nwc",
                new[] { "Model", "Level 1", "Beam-02" });

            ClashReportComment comment = new ClashReportComment(
                1,
                "Engineer",
                new DateTime(2026, 12, 1, 10, 30, 0),
                "Check clearance & fix");

            ClashReportResult r1 = new ClashReportResult(
                Guid.NewGuid(),
                "Clash 1",
                "Group 1",
                ClashItemStatus.New,
                -0.125,
                "A-1 : Level 1",
                "<script>alert(1)</script>",
                1,
                new DateTime(2026, 12, 1, 9, 0, 0),
                "Ivanov",
                null,
                string.Empty,
                null,
                string.Empty,
                new ClashPoint3D(12.345, -4.5, 3.2),
                item1,
                item2,
                new[] { comment });

            ClashReportResult r2 = new ClashReportResult(
                Guid.NewGuid(),
                "Clash 2",
                "Group 1",
                ClashItemStatus.Active,
                -0.05,
                "A-2 : Level 1",
                "Beam intersects wall",
                0,
                new DateTime(2026, 12, 1, 9, 5, 0),
                "Petrov",
                null,
                string.Empty,
                null,
                string.Empty,
                new ClashPoint3D(1, 2, 3),
                item1,
                item2,
                Array.Empty<ClashReportComment>());

            ClashReportGroup group = new ClashReportGroup(
                Guid.NewGuid(),
                "Group 1",
                ClashItemStatus.Active,
                -0.125,
                "A-1 : Level 1",
                "Grouped clashes",
                1,
                new DateTime(2026, 12, 1, 9, 0, 0),
                "Ivanov",
                null,
                string.Empty,
                null,
                string.Empty,
                new ClashPoint3D(12.345, -4.5, 3.2),
                new[] { r1, r2 },
                Array.Empty<ClashReportComment>());

            ClashReportResult r3 = new ClashReportResult(
                Guid.NewGuid(),
                "Clash 3",
                null,
                ClashItemStatus.Approved,
                -0.01,
                "B-1 : Level 2",
                "Approved opening",
                0,
                new DateTime(2026, 12, 1, 8, 0, 0),
                "Sidorov",
                new DateTime(2026, 12, 1, 11, 0, 0),
                "Lead",
                null,
                string.Empty,
                new ClashPoint3D(5, 6, 7),
                item1,
                item2,
                Array.Empty<ClashReportComment>());

            ClashReportTest test = new ClashReportTest(
                "AR vs KR <Test>",
                "По пересечению",
                "hard",
                "Выполнена",
                "complete",
                0.05,
                50.0,
                false,
                false,
                false,
                new DateTime(2026, 12, 1, 11, 30, 0),
                3,
                1,
                1,
                0,
                1,
                0,
                new ClashReportEntry[] { group, r3 });

            return new ClashReportData(
                "SampleProject",
                @"C:\Projects\SampleProject.nwf",
                "m",
                new DateTime(2026, 12, 1, 12, 0, 0),
                new[] { test });
        }
    }
}
