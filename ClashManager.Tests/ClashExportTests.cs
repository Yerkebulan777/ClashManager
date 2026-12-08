using ClosedXML.Excel;
using ClashManager.Helpers;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        public void ExcelExporter_CreatesSummarySheetOnly()
        {
            string xlsxPath = Path.Combine(_tempDir, "report.xlsx");

            new ExcelClashReportExporter().Export(CreateSampleTests(), xlsxPath);

            Assert.True(File.Exists(xlsxPath));
            using (XLWorkbook wb = new XLWorkbook(xlsxPath))
            {
                Assert.Single(wb.Worksheets);

                IXLWorksheet summary = wb.Worksheet("Коллизии");
                Assert.Equal("AR vs KR <Test>", summary.Cell(2, 1).GetString());
                Assert.Equal(50.0, summary.Cell(2, 2).GetDouble());
                Assert.Equal(3, summary.Cell(2, 3).GetValue<int>());
                Assert.Equal(new DateTime(2026, 12, 1).Date, summary.Cell(2, 4).GetDateTime());
                Assert.Equal(1, summary.Cell(2, 5).GetValue<int>());
                Assert.Equal(1, summary.Cell(2, 6).GetValue<int>());
                Assert.Equal(0, summary.Cell(2, 7).GetValue<int>());
                Assert.Equal(1, summary.Cell(2, 8).GetValue<int>());
                Assert.Equal(0, summary.Cell(2, 9).GetValue<int>());
            }
        }

        [Fact]
        public void ExcelExporter_NonFiniteTolerance_IsWrittenAsZero()
        {
            IReadOnlyList<ClashReportTest> tests = new[]
            {
                new ClashReportTest("NonFinite", double.NaN, null, 2, 2, 0, 0, 0, 0),
                new ClashReportTest("Infinite", double.PositiveInfinity, null, 0, 0, 0, 0, 0, 0)
            };
            string xlsxPath = Path.Combine(_tempDir, "nonfinite.xlsx");

            new ExcelClashReportExporter().Export(tests, xlsxPath);

            using (XLWorkbook wb = new XLWorkbook(xlsxPath))
            {
                IXLWorksheet summary = wb.Worksheet("Коллизии");
                Assert.Equal(0.0, summary.Cell(2, 2).GetDouble());
                Assert.Equal(0.0, summary.Cell(3, 2).GetDouble());
            }
        }

        [Fact]
        public void EmptyReport_ExportsExcelWithHeaderOnly()
        {
            string xlsxPath = Path.Combine(_tempDir, "empty.xlsx");

            new ExcelClashReportExporter().Export(Array.Empty<ClashReportTest>(), xlsxPath);

            using (XLWorkbook wb = new XLWorkbook(xlsxPath))
            {
                Assert.Single(wb.Worksheets);
                Assert.True(wb.Worksheets.Contains("Коллизии"));
                Assert.All(wb.Worksheet("Коллизии").Column(1).CellsUsed(), cell => Assert.Equal(1, cell.Address.RowNumber));
            }
        }

        [Fact]
        public void ExcelExporter_ValidatesArguments()
        {
            Assert.Throws<ArgumentException>(() => new ExcelClashReportExporter().Export(CreateSampleTests(), "   "));
        }

        [Fact]
        public void EscapeRelativeReportLink_EscapesSpecialCharactersAndPreservesPathSeparators()
        {
            string link = ClashReportFileWriter.EscapeRelativeReportLink("../Model # 100% & O'Brien Images/XML/Check 1/image.jpg");

            Assert.Equal("../Model%20%23%20100%25%20%26%20O%27Brien%20Images/XML/Check%201/image.jpg", link);
        }

        [Fact]
        public void ReportCopy_WhenSourceCannotBeRead_KeepsPreviousReport()
        {
            string source = Path.Combine(_tempDir, "new.html");
            string target = Path.Combine(_tempDir, "report.html");
            File.WriteAllText(source, "new report");
            File.WriteAllText(target, "previous report");
            using (File.Open(source, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.ThrowsAny<IOException>(() => FileWriteHelper.CopyAtomically(source, target));
            }

            Assert.Equal("previous report", File.ReadAllText(target));
            Assert.Equal(2, Directory.GetFiles(_tempDir).Length);
        }

        [Fact]
        public void RelinkedReport_PreservesImagesWithSameNameInDifferentFolders()
        {
            string work = Directory.CreateDirectory(Path.Combine(_tempDir, "work")).FullName;
            string first = Path.Combine(Directory.CreateDirectory(Path.Combine(work, "a")).FullName, "view.jpg");
            string second = Path.Combine(Directory.CreateDirectory(Path.Combine(work, "b")).FullName, "view.jpg");
            File.WriteAllText(first, "first image");
            File.WriteAllText(second, "second image");
            string report = Path.Combine(work, "report.html");
            File.WriteAllText(report, "<img src=\"a/view.jpg\"><img src=\"b/view.jpg\">");
            string target = Path.Combine(_tempDir, "report.html");
            string images = Path.Combine(_tempDir, "Images");
            ClashReportFileWriter.WriteRelinkedReport(report, target, work, new[] { first, second }, images, "Images/");

            Assert.Equal("<img src=\"Images/a/view.jpg\"><img src=\"Images/b/view.jpg\">", File.ReadAllText(target));
            Assert.Equal("first image", File.ReadAllText(Path.Combine(images, "a", "view.jpg")));
            Assert.Equal("second image", File.ReadAllText(Path.Combine(images, "b", "view.jpg")));
        }

        [Fact]
        public void SanitizeFileName_SanitizesReservedDeviceNamesAndTrailingDotsSpaces()
        {
            Assert.Equal("_CON", ClashReportFileWriter.SanitizeFileName("CON", FreshNames()));
            Assert.Equal("_NUL.1", ClashReportFileWriter.SanitizeFileName("NUL.1", FreshNames()));
            Assert.Equal("Name", ClashReportFileWriter.SanitizeFileName("Name . ", FreshNames()));
            Assert.Equal("A_B", ClashReportFileWriter.SanitizeFileName("A/B", FreshNames()));
            Assert.Equal("ClashTest", ClashReportFileWriter.SanitizeFileName("  ", FreshNames()));
        }

        [Fact]
        public void SanitizeFileName_UniquifiesDuplicateNamesWithoutClobbering()
        {
            HashSet<string> usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Assert.Equal("A_B", ClashReportFileWriter.SanitizeFileName("A/B", usedNames));
            Assert.Equal("A_B (2)", ClashReportFileWriter.SanitizeFileName("A:B", usedNames));
        }

        [Theory]
        [InlineData(@"C:\Projects\Sub\Model.nwf", @"C:\Projects\Sub", "Model Total ClashData")]
        [InlineData(@"C:\Model.nwf", @"C:\", "Model Total ClashData")]
        [InlineData(@"\\server\share\dir\Model.nwf", @"\\server\share\dir", "Model Total ClashData")]
        [InlineData(@"C:\Projects\.nwf", @"C:\Projects", "ClashManager Total ClashData")]
        public void TryResolveDocumentReportTarget_AcceptsValidFullyQualifiedPaths(
            string documentPath,
            string expectedDirectory,
            string expectedBaseName)
        {
            bool resolved = ExportHelpers.TryResolveDocumentReportTarget(documentPath, out DocumentReportTarget target, out string error);

            Assert.True(resolved);
            Assert.Equal(expectedDirectory, target.DirectoryPath);
            Assert.Equal(expectedBaseName, target.BaseFileName);
            Assert.Null(error);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("Untitled.nwf")]
        [InlineData("http://example.com/model.nwf")]
        [InlineData(@"\Untitled.nwf")]
        [InlineData("/folder/model.nwf")]
        [InlineData(@"C:sub\Model.nwf")]
        [InlineData(@"C:\Projects\.")]
        [InlineData(@"C:\Projects\..")]
        [InlineData(@"C:\Projects\a:b.nwf")]
        [InlineData(@"C:\Projects\a*.nwf")]
        [InlineData(@"C:\Projects\a?.nwf")]
        [InlineData(@"\\server\share")]
        public void TryResolveDocumentReportTarget_RejectsUnsavedOrInvalidPaths(string documentPath)
        {
            bool resolved = ExportHelpers.TryResolveDocumentReportTarget(documentPath, out DocumentReportTarget target, out string error);

            Assert.False(resolved);
            Assert.Null(target);
            Assert.NotNull(error);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TryResolveDocumentReportTarget_RejectsExistingDirectory(bool withTrailingSeparator)
        {
            string directoryOnlyPath = withTrailingSeparator
                ? _tempDir + Path.DirectorySeparatorChar
                : _tempDir;

            bool resolved = ExportHelpers.TryResolveDocumentReportTarget(directoryOnlyPath, out DocumentReportTarget target, out string error);

            Assert.False(resolved);
            Assert.Null(target);
            Assert.NotNull(error);
        }

        [Theory]
        [InlineData(@"C:\Projects\Sub\Model.nwf", @"C:\Projects\Sub\Model HTML Reports", @"C:\Projects\Sub\Model XML Reports", @"C:\Projects\Sub\Model Images")]
        [InlineData(@"\\server\share\dir\Model.nwf", @"\\server\share\dir\Model HTML Reports", @"\\server\share\dir\Model XML Reports", @"\\server\share\dir\Model Images")]
        public void TryResolveDocumentReportTarget_ResolvesReportSubdirectories(
            string documentPath,
            string expectedHtmlDirectory,
            string expectedXmlDirectory,
            string expectedImagesDirectory)
        {
            bool resolved = ExportHelpers.TryResolveDocumentReportTarget(documentPath, out DocumentReportTarget target, out string error);

            Assert.True(resolved);
            Assert.Equal(expectedHtmlDirectory, target.HtmlDirectoryPath);
            Assert.Equal(expectedXmlDirectory, target.XmlDirectoryPath);
            Assert.Equal(expectedImagesDirectory, target.ImagesDirectoryPath);
        }

        private static HashSet<string> FreshNames()
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        private static IReadOnlyList<ClashReportTest> CreateSampleTests()
        {
            return new[]
            {
                new ClashReportTest(
                    "AR vs KR <Test>",
                    50.0,
                    new DateTime(2026, 12, 1, 11, 30, 0),
                    totalCount: 3,
                    newCount: 1,
                    activeCount: 1,
                    reviewedCount: 0,
                    approvedCount: 1,
                    resolvedCount: 0),
                new ClashReportTest(
                    "Empty",
                    50.0,
                    null,
                    totalCount: 0,
                    newCount: 0,
                    activeCount: 0,
                    reviewedCount: 0,
                    approvedCount: 0,
                    resolvedCount: 0)
            };
        }
    }
}
