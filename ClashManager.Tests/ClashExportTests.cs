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
                string ioTempDir = FileWriteHelper.ToIoPath(_tempDir, forceExtended: true);
                if (Directory.Exists(ioTempDir))
                {
                    Directory.Delete(ioTempDir, true);
                }
            }
            catch
            {
            }
        }

        // A single partner column would duplicate the totals for all files.
        [Fact]
        public void Export_OneDisciplineOmitsRedundantPartnerColumn()
        {
            var test = new ClashReportTest("Test", 0, null, 1);
            test.FilePairs[(("a.nwc", Discipline.Architecture), ("b.nwc", Discipline.Architecture))] = 1;
            string path = Path.Combine(_tempDir, "single.xlsx");
            new ExcelClashReportExporter().Export(new[] { test }, path);

            using (var book = new XLWorkbook(path))
            {
                var sheet = book.Worksheet(1);
                Assert.Equal(3, sheet.LastColumnUsed().ColumnNumber());
                Assert.Equal(1, sheet.Cell("C4").GetValue<int>());
                Assert.Equal(1, sheet.Cell("C7").GetValue<int>());
                Assert.Equal(1, sheet.Cell("C8").GetValue<int>());
            }
        }


        // Round-trip both sides through the actual workbook, including same-file clashes.
        [Fact]
        public void Export_OverviewCountsEachParticipantOnce()
        {
            var test = new ClashReportTest("Проверка", 0, null, 5);
            var a = ("А.nwc", Discipline.Architecture);
            var b = ("Б.nwc", Discipline.StructuralDesign);
            var c = ("В.nwc", Discipline.Architecture);
            test.FilePairs[(a, b)] = 2;
            test.FilePairs[(b, (a.Item1.ToLowerInvariant(), a.Item2))] = 1;
            test.FilePairs[(a, c)] = 1;
            test.FilePairs[(a, a)] = 1;
            string path = Path.Combine(_tempDir, "report.xlsx");

            new ExcelClashReportExporter().Export(new[] { test }, path);

            Assert.Single(Directory.GetFiles(_tempDir));
            using (var book = new XLWorkbook(path))
            {
                var sheet = book.Worksheet(1);
                Assert.Equal("Сводка", sheet.Name);
                Assert.Contains("5", sheet.Cell("A1").GetString());
                Assert.DoesNotContain("статус", sheet.Cell("A1").GetString(), StringComparison.OrdinalIgnoreCase);
                Assert.Equal(5, sheet.Cell("C4").GetValue<int>());
                Assert.Equal(2, sheet.Cell("D4").GetValue<int>());
                Assert.Equal(3, sheet.Cell("E4").GetValue<int>());
                Assert.Equal(XLAlignmentVerticalValues.Center, sheet.Cell("A8").Style.Alignment.Vertical);
                Assert.Equal(XLAlignmentHorizontalValues.Center, sheet.Cell("B8").Style.Alignment.Horizontal);
                Assert.Equal(XLAlignmentHorizontalValues.Center, sheet.Cell("E4").Style.Alignment.Horizontal);
                Assert.Equal(XLAlignmentVerticalValues.Center, sheet.Cell("E4").Style.Alignment.Vertical);
                Assert.Equal(3, sheet.Cell("D5").GetValue<int>());
                Assert.True(sheet.Cell("E5").IsEmpty());
                Assert.Equal(3, sheet.Cell("C5").GetValue<int>());
                Assert.Equal(3, sheet.Cell("D9").GetValue<int>());
                Assert.Equal("А.nwc", sheet.Cell("A8").GetString());
                Assert.Equal(5, sheet.Cell("C8").GetValue<int>());
                Assert.Equal(3, sheet.Cell("C9").GetValue<int>());
                Assert.Equal("В.nwc", sheet.Cell("A10").GetString());
                Assert.Equal(1, sheet.Cell("C10").GetValue<int>());
                Assert.Equal(5, book.Worksheet(ExcelClashReportExporter.TestsSheetName).Cell("C2").GetValue<int>());
                Assert.True(book.Worksheets.Contains(ExcelClashReportExporter.FilesSheetName));
                var filesSheet = book.Worksheet(ExcelClashReportExporter.FilesSheetName);
                Assert.True(filesSheet.AutoFilter.IsEnabled);
                Assert.Equal(5, filesSheet.Cell("E2").GetValue<int>());
                Assert.Equal(1, filesSheet.Cell("E3").GetValue<int>());
                Assert.Equal(3, filesSheet.Cell("E4").GetValue<int>());
            }
        }


        [Fact]
        public void Export_OverviewAppliesMutedPaletteAndVisibleBorders()
        {
            var test = new ClashReportTest("Проверка", 0, null, 5);
            var a = ("А.nwc", Discipline.Architecture);
            var b = ("Б.nwc", Discipline.StructuralDesign);
            test.FilePairs[(a, b)] = 3;
            test.FilePairs[(a, a)] = 2;
            string path = Path.Combine(_tempDir, "overview_style.xlsx");

            new ExcelClashReportExporter().Export(new[] { test }, path);

            using (var book = new XLWorkbook(path))
            {
                var sheet = book.Worksheet("Сводка");

                // Title row uses a medium bottom accent border across the merged range.
                for (int col = 1; col <= 5; col++)
                {
                    var titleBorder = sheet.Cell(1, col).Style.Border;
                    Assert.Equal(XLBorderStyleValues.Medium, titleBorder.BottomBorder);
                    Assert.Equal(ExcelReportStyle.HeaderAccentBorder, titleBorder.BottomBorderColor);
                }

                // Section table header (row 3) and file table header (row 7).
                foreach (int headerRow in new[] { 3, 7 })
                {
                    var headerCell = sheet.Cell(headerRow, 1);
                    Assert.Equal(ExcelReportStyle.HeaderFill, headerCell.Style.Fill.BackgroundColor);
                    Assert.True(headerCell.Style.Font.Bold);
                    Assert.Equal(XLBorderStyleValues.Medium, headerCell.Style.Border.BottomBorder);
                    Assert.Equal(ExcelReportStyle.HeaderAccentBorder, headerCell.Style.Border.BottomBorderColor);
                }

                // Outer table border, inner grid border, and divider after the total column (column 3).
                Assert.Equal(XLBorderStyleValues.Thin, sheet.Cell("A4").Style.Border.LeftBorder);
                Assert.Equal(ExcelReportStyle.TableOuterBorder, sheet.Cell("A4").Style.Border.LeftBorderColor);
                Assert.Equal(XLBorderStyleValues.Thin, sheet.Cell("A4").Style.Border.RightBorder);
                Assert.Equal(ExcelReportStyle.TableInnerBorder, sheet.Cell("A4").Style.Border.RightBorderColor);
                Assert.Equal(XLBorderStyleValues.Thin, sheet.Cell("C4").Style.Border.RightBorder);
                Assert.Equal(ExcelReportStyle.TableOuterBorder, sheet.Cell("C4").Style.Border.RightBorderColor);
                Assert.Equal(XLBorderStyleValues.Thin, sheet.Cell("E5").Style.Border.RightBorder);
                Assert.Equal(ExcelReportStyle.TableOuterBorder, sheet.Cell("E5").Style.Border.RightBorderColor);
                Assert.Equal(XLBorderStyleValues.Thin, sheet.Cell("A5").Style.Border.BottomBorder);
                Assert.Equal(ExcelReportStyle.TableOuterBorder, sheet.Cell("A5").Style.Border.BottomBorderColor);

                // Empty diagonal cell uses a distinct cool slate fill and keeps outer borders.
                var diagonalCell = sheet.Cell("E5");
                Assert.True(diagonalCell.IsEmpty());
                Assert.Equal(ExcelReportStyle.DiagonalCellFill, diagonalCell.Style.Fill.BackgroundColor);
                Assert.Equal(XLBorderStyleValues.Thin, diagonalCell.Style.Border.BottomBorder);
                Assert.Equal(ExcelReportStyle.TableOuterBorder, diagonalCell.Style.Border.BottomBorderColor);
                Assert.Equal(XLBorderStyleValues.Thin, diagonalCell.Style.Border.RightBorder);
                Assert.Equal(ExcelReportStyle.TableOuterBorder, diagonalCell.Style.Border.RightBorderColor);

                // Table max is 3: D4=2 (ratio ~0.67, medium), E4=3 and D5=3 (ratio 1.0, peak).
                var mediumCell = sheet.Cell("D4");
                Assert.Equal(ExcelReportStyle.MediumValueCellFill, mediumCell.Style.Fill.BackgroundColor);
                Assert.False(mediumCell.Style.Font.Bold);

                foreach (string peakAddress in new[] { "E4", "D5" })
                {
                    var peakCell = sheet.Cell(peakAddress);
                    Assert.Equal(ExcelReportStyle.PeakCellFill, peakCell.Style.Fill.BackgroundColor);
                    Assert.Equal(ExcelReportStyle.PeakCellText, peakCell.Style.Font.FontColor);
                    Assert.True(peakCell.Style.Font.Bold);
                }
            }
        }


        [Fact]
        public void Export_OverviewMatrixIsSymmetricAndScalesIntensityAcrossTable()
        {
            var test = new ClashReportTest("Проверка", 0, null, 251);
            var ar = ("AR.nwc", Discipline.Architecture);
            var kr = ("KR.nwc", Discipline.StructuralDesign);
            var ov = ("OV.nwc", Discipline.HeatingVentilation);
            var eom = ("EOM.nwc", Discipline.ElectricalSystems);
            test.FilePairs[(ar, ov)] = 200;
            test.FilePairs[(ov, eom)] = 40;
            test.FilePairs[(kr, eom)] = 10;
            test.FilePairs[(ar, ar)] = 1;
            string path = Path.Combine(_tempDir, "overview_symmetric.xlsx");

            new ExcelClashReportExporter().Export(new[] { test }, path);

            using (var book = new XLWorkbook(path))
            {
                var sheet = book.Worksheet("Сводка");
                // Columns are sorted by code: АР(4), КР(5), ОВ(6), ЭОМ(7); rows: АР(4), КР(5), ОВ(6), ЭОМ(7).
                int[] expectedTotals = { 201, 10, 240, 50 };
                for (int i = 0; i < 4; i++)
                {
                    int row = 4 + i;
                    int rowTotal = sheet.Cell(row, 3).GetValue<int>();
                    Assert.Equal(expectedTotals[i], rowTotal);

                    int rowSum = 0;
                    for (int j = 0; j < 4; j++)
                    {
                        var cell = sheet.Cell(row, 4 + j);
                        var mirrored = sheet.Cell(4 + j, 4 + i);
                        Assert.Equal(cell.IsEmpty(), mirrored.IsEmpty());
                        if (!cell.IsEmpty())
                        {
                            int value = cell.GetValue<int>();
                            Assert.Equal(value, mirrored.GetValue<int>());
                            rowSum += value;
                        }
                    }

                    Assert.Equal(rowTotal, rowSum);
                }

                // Global max is 200: 200 is peak, 40 (0.20) is medium, 10 (0.05) and 1 (0.005) are low.
                foreach (string addr in new[] { "F4", "D6" })
                {
                    var cell = sheet.Cell(addr);
                    Assert.Equal(200, cell.GetValue<int>());
                    Assert.Equal(ExcelReportStyle.PeakCellFill, cell.Style.Fill.BackgroundColor);
                    Assert.Equal(ExcelReportStyle.PeakCellText, cell.Style.Font.FontColor);
                    Assert.True(cell.Style.Font.Bold);
                }

                foreach (string addr in new[] { "G6", "F7" })
                {
                    var cell = sheet.Cell(addr);
                    Assert.Equal(40, cell.GetValue<int>());
                    Assert.Equal(ExcelReportStyle.MediumValueCellFill, cell.Style.Fill.BackgroundColor);
                    Assert.False(cell.Style.Font.Bold);
                }

                // 10 is KR's own row maximum, yet it stays in the low tier under table-wide scaling.
                foreach (string addr in new[] { "G5", "E7", "D4" })
                {
                    var cell = sheet.Cell(addr);
                    Assert.Equal(ExcelReportStyle.ValueCellFill, cell.Style.Fill.BackgroundColor);
                    Assert.False(cell.Style.Font.Bold);
                }

                // Empty diagonal cells use DiagonalCellFill; empty off-diagonal cells stay RowOddFill.
                foreach (string addr in new[] { "E5", "F6", "G7" })
                {
                    var cell = sheet.Cell(addr);
                    Assert.True(cell.IsEmpty());
                    Assert.Equal(ExcelReportStyle.DiagonalCellFill, cell.Style.Fill.BackgroundColor);
                }

                var emptyOffDiagonal = sheet.Cell("E4");
                Assert.True(emptyOffDiagonal.IsEmpty());
                Assert.Equal(ExcelReportStyle.RowOddFill, emptyOffDiagonal.Style.Fill.BackgroundColor);
            }
        }


        [Fact]
        public void Export_OverviewFileTableUsesOwnMaxAndNoDiagonalFill()
        {
            var test = new ClashReportTest("Проверка", 0, null, 280);
            test.FilePairs[(("AR1.nwc", Discipline.Architecture), ("OV1.nwc", Discipline.HeatingVentilation))] = 100;
            test.FilePairs[(("AR2.nwc", Discipline.Architecture), ("OV2.nwc", Discipline.HeatingVentilation))] = 100;
            test.FilePairs[(("OV1.nwc", Discipline.HeatingVentilation), ("EOM.nwc", Discipline.ElectricalSystems))] = 80;
            string path = Path.Combine(_tempDir, "overview_file_scale.xlsx");

            new ExcelClashReportExporter().Export(new[] { test }, path);

            using (var book = new XLWorkbook(path))
            {
                var sheet = book.Worksheet("Сводка");
                // Section columns: АР(4), ОВ(5), ЭОМ(6); rows: АР(4), ОВ(5), ЭОМ(6).
                // Section max is 200 (АР vs ОВ), so ОВ vs ЭОМ (80, ratio 0.40) stays medium.
                Assert.Equal(200, sheet.Cell("E4").GetValue<int>());
                Assert.Equal(80, sheet.Cell("F5").GetValue<int>());
                Assert.Equal(ExcelReportStyle.MediumValueCellFill, sheet.Cell("F5").Style.Fill.BackgroundColor);
                Assert.False(sheet.Cell("F5").Style.Font.Bold);
                Assert.Equal(ExcelReportStyle.DiagonalCellFill, sheet.Cell("D4").Style.Fill.BackgroundColor);

                // File rows start at row 9 sorted by Total desc then Name asc:
                // 9=OV1.nwc(180), 10=AR1.nwc(100), 11=AR2.nwc(100), 12=OV2.nwc(100), 13=EOM.nwc(80).
                // File max is 100, so OV1.nwc vs ЭОМ (80, ratio 0.80) is peak bold.
                Assert.Equal("OV1.nwc", sheet.Cell("A9").GetString());
                Assert.Equal(80, sheet.Cell("F9").GetValue<int>());
                Assert.Equal(ExcelReportStyle.PeakCellFill, sheet.Cell("F9").Style.Fill.BackgroundColor);
                Assert.Equal(ExcelReportStyle.PeakCellText, sheet.Cell("F9").Style.Font.FontColor);
                Assert.True(sheet.Cell("F9").Style.Font.Bold);

                // Empty same-discipline cells in the file table do not receive diagonal styling.
                Assert.Equal("AR1.nwc", sheet.Cell("A10").GetString());
                Assert.True(sheet.Cell("E9").IsEmpty());
                Assert.Equal(ExcelReportStyle.RowOddFill, sheet.Cell("E9").Style.Fill.BackgroundColor);
                Assert.True(sheet.Cell("D10").IsEmpty());
                Assert.Equal(ExcelReportStyle.RowOddFill, sheet.Cell("D10").Style.Fill.BackgroundColor);
            }
        }


        [Fact]
        public void ExcelExporter_UnifiesFileNameCasingAcrossTestsBetweenOverviewAndFilesSheet()
        {
            var check1 = new ClashReportTest("First Check", 10.0, null, 3);
            check1.FilePairs[(("01_AR.nwc", Discipline.Architecture), ("01_EOM.nwc", Discipline.ElectricalSystems))] = 3;

            var check2 = new ClashReportTest("Second Check", 10.0, null, 2);
            check2.FilePairs[(("01_ar.nwc", Discipline.Architecture), ("01_VK.nwc", Discipline.PlumbingSystems))] = 2;

            string xlsxPath = Path.Combine(_tempDir, "casing_consistency.xlsx");
            new ExcelClashReportExporter().Export(new[] { check1, check2 }, xlsxPath);

            using (var wb = new XLWorkbook(xlsxPath))
            {
                var overview = wb.Worksheet("Сводка");
                int row = 4;
                while (!string.Equals(overview.Cell(row, 1).GetString(), "Файл", StringComparison.Ordinal))
                {
                    row++;
                }

                row++;
                Assert.Equal("01_AR.nwc", overview.Cell(row, 1).GetString());
                Assert.Equal(5, overview.Cell(row, 3).GetValue<int>());

                var filesSheet = wb.Worksheet("По файлам");
                var arRows = Enumerable.Range(2, filesSheet.LastRowUsed().RowNumber() - 1)
                    .Where(r => string.Equals(filesSheet.Cell(r, 2).GetString(), "АР", StringComparison.Ordinal))
                    .Select(r => (Name: filesSheet.Cell(r, 1).GetString(), Count: filesSheet.Cell(r, 5).GetValue<int>()))
                    .ToArray();

                Assert.Equal(new[] { ("01_AR.nwc", 3), ("01_AR.nwc", 2) }, arRows);
                Assert.DoesNotContain(arRows, r => string.Equals(r.Name, "01_ar.nwc", StringComparison.Ordinal));
            }
        }


        [Fact]
        public void ExcelExporter_AppliesBordersAndMutedStylingToDetailSheets()
        {
            var check = new ClashReportTest("AR vs KR", 50.0, new DateTime(2026, 12, 1), 4);
            check.FilePairs[(("0671_01_01_S1_AR_01_M3", Discipline.Architecture), ("0671_01_01_S1_KR_01_M3", Discipline.StructuralDesign))] = 4;
            var tests = new[]
            {
                check,
                new ClashReportTest("Empty Check", 25.0, null, 0) { IsSelectionAEmpty = true }
            };
            string path = Path.Combine(_tempDir, "detail_style.xlsx");

            new ExcelClashReportExporter().Export(tests, path);

            using (var book = new XLWorkbook(path))
            {
                Assert.Equal(new[] { "Сводка", "Проверки", "По файлам" }, book.Worksheets.Select(ws => ws.Name).ToArray());

                var testsSheet = book.Worksheet("Проверки");
                Assert.Equal(4, testsSheet.LastColumnUsed().ColumnNumber());
                Assert.Equal(ExcelReportStyle.HeaderFill, testsSheet.Cell(1, 1).Style.Fill.BackgroundColor);
                Assert.True(testsSheet.Cell(1, 1).Style.Font.Bold);
                Assert.Equal(XLBorderStyleValues.Medium, testsSheet.Cell(1, 1).Style.Border.BottomBorder);
                Assert.Equal(ExcelReportStyle.HeaderAccentBorder, testsSheet.Cell(1, 1).Style.Border.BottomBorderColor);

                var dataCell = testsSheet.Cell(2, 1);
                Assert.Equal(XLBorderStyleValues.Thin, dataCell.Style.Border.LeftBorder);
                Assert.Equal(ExcelReportStyle.TableOuterBorder, dataCell.Style.Border.LeftBorderColor);
                Assert.Equal(XLBorderStyleValues.Thin, dataCell.Style.Border.RightBorder);
                Assert.Equal(ExcelReportStyle.TableInnerBorder, dataCell.Style.Border.RightBorderColor);

                var totalCell = testsSheet.Cell(2, 3);
                Assert.True(totalCell.Style.Font.Bold);
                Assert.Equal(ExcelReportStyle.TotalCellFill, totalCell.Style.Fill.BackgroundColor);

                var emptyCell = testsSheet.Cell(3, 3);
                Assert.Equal("Пустой набор", emptyCell.GetString());
                Assert.True(emptyCell.Style.Font.Italic);
                Assert.Equal(ExcelReportStyle.MutedText, emptyCell.Style.Font.FontColor);

                var filesSheet = book.Worksheet("По файлам");
                Assert.Equal(5, filesSheet.LastColumnUsed().ColumnNumber());
                Assert.Equal(ExcelReportStyle.HeaderFill, filesSheet.Cell(1, 1).Style.Fill.BackgroundColor);
                Assert.True(filesSheet.Cell(1, 1).Style.Font.Bold);
                Assert.Equal(XLBorderStyleValues.Medium, filesSheet.Cell(1, 1).Style.Border.BottomBorder);
                Assert.Equal(ExcelReportStyle.HeaderAccentBorder, filesSheet.Cell(1, 1).Style.Border.BottomBorderColor);

                var fileDataCell = filesSheet.Cell(2, 1);
                Assert.Equal(XLBorderStyleValues.Thin, fileDataCell.Style.Border.LeftBorder);
                Assert.Equal(ExcelReportStyle.TableOuterBorder, fileDataCell.Style.Border.LeftBorderColor);
                Assert.Equal(XLBorderStyleValues.Thin, fileDataCell.Style.Border.RightBorder);
                Assert.Equal(ExcelReportStyle.TableInnerBorder, fileDataCell.Style.Border.RightBorderColor);

                var fileCountCell = filesSheet.Cell(2, 5);
                Assert.True(fileCountCell.Style.Font.Bold);
                Assert.Equal(ExcelReportStyle.TotalCellFill, fileCountCell.Style.Fill.BackgroundColor);
            }
        }


        [Fact]
        public void IsOlderThanSource_TrueOnlyWhenCopyPredatesSource()
        {
            string source = Path.Combine(_tempDir, "model.rvt");
            string copy = Path.Combine(_tempDir, "model.nwc");
            File.WriteAllText(source, "s");
            File.WriteAllText(copy, "c");
            File.SetLastWriteTimeUtc(source, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));

            File.SetLastWriteTimeUtc(copy, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            Assert.True(ClashDetectHelpers.IsOlderThanSource(copy, source));
            Assert.False(ClashDetectHelpers.IsOlderThanSource(copy, source + ".missing"));

            File.SetLastWriteTimeUtc(copy, new DateTime(2026, 1, 3, 0, 0, 0, DateTimeKind.Utc));
            Assert.False(ClashDetectHelpers.IsOlderThanSource(copy, source));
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

                IXLWorksheet summary = wb.Worksheet("Проверки");
                Assert.Equal(4, summary.LastColumnUsed().ColumnNumber());
                Assert.Equal("Проверка", summary.Cell(1, 1).GetString());
                Assert.Equal("Допуск (мм)", summary.Cell(1, 2).GetString());
                Assert.Equal("Коллизий", summary.Cell(1, 3).GetString());
                Assert.Equal("Дата", summary.Cell(1, 4).GetString());
                Assert.Equal("AR vs KR <Test>", summary.Cell(2, 1).GetString());
                Assert.Equal(50.0, summary.Cell(2, 2).GetDouble());
                Assert.Equal(3, summary.Cell(2, 3).GetValue<int>());
                Assert.Equal(new DateTime(2026, 12, 1).Date, summary.Cell(2, 4).GetDateTime());
            }
        }

        // Check both the tests list and the unified files sheet after saving.
        [Theory]
        [InlineData(5.2, "5")]
        [InlineData(5.8, "6")]
        public void ExcelExporter_FractionalToleranceDisplaysWholeMillimeters(double tolerance, string expected)
        {
            var test = new ClashReportTest("A", tolerance, null, 1);
            test.FilePairs[(("A.nwc", Discipline.Architecture), ("A.nwc", Discipline.Architecture))] = 1;
            string path = Path.Combine(_tempDir, "tolerance.xlsx");
            new ExcelClashReportExporter().Export(new[] { test }, path);

            using (var book = new XLWorkbook(path))
            {
                Assert.Equal(new[] { "Сводка", "Проверки", "По файлам" }, book.Worksheets.Select(ws => ws.Name).ToArray());

                var testsSheet = book.Worksheet("Проверки");
                Assert.Equal(XLAlignmentVerticalValues.Center, testsSheet.Cell("A2").Style.Alignment.Vertical);
                Assert.Equal(expected, testsSheet.Cell("B2").GetFormattedString());
                Assert.Equal(tolerance, testsSheet.Cell("B2").GetDouble());

                var filesSheet = book.Worksheet("По файлам");
                Assert.Equal(XLAlignmentVerticalValues.Center, filesSheet.Cell("A2").Style.Alignment.Vertical);
                Assert.Equal(expected, filesSheet.Cell("D2").GetFormattedString());
                Assert.Equal(tolerance, filesSheet.Cell("D2").GetDouble());
            }
        }


        [Fact]
        public void ExcelExporter_NonFiniteTolerance_IsWrittenAsZero()
        {
            IReadOnlyList<ClashReportTest> tests = new[]
            {
                new ClashReportTest("NonFinite", double.NaN, null, 2),
                new ClashReportTest("Infinite", double.PositiveInfinity, null, 0)
            };
            string xlsxPath = Path.Combine(_tempDir, "nonfinite.xlsx");

            new ExcelClashReportExporter().Export(tests, xlsxPath);

            using (XLWorkbook wb = new XLWorkbook(xlsxPath))
            {
                IXLWorksheet summary = wb.Worksheet("Проверки");
                Assert.Equal(0.0, summary.Cell(2, 2).GetDouble());
                Assert.Equal(0.0, summary.Cell(3, 2).GetDouble());
            }
        }

        [Fact]
        public void ExcelExporter_EmptySelection_IsNotShownAsZeroClashes()
        {
            string xlsxPath = Path.Combine(_tempDir, "emptyselection.xlsx");
            var tests = new[]
            {
                new ClashReportTest("Empty", 50.0, null, 0) { IsSelectionAEmpty = true },
                new ClashReportTest("Clean", 50.0, null, 0)
            };

            new ExcelClashReportExporter().Export(tests, xlsxPath);

            using (XLWorkbook wb = new XLWorkbook(xlsxPath))
            {
                IXLWorksheet summary = wb.Worksheet("Проверки");
                Assert.Equal("Пустой набор", summary.Cell(2, 3).GetString());
                Assert.Equal(0, summary.Cell(3, 3).GetValue<int>());
            }
        }

        [Theory]
        [InlineData(true, false, "А")]
        [InlineData(false, true, "Б")]
        [InlineData(true, true, "А и Б")]
        public void BackgroundEmptySelectionWarning_ListsAllTestsWithEmptySides(bool emptyA, bool emptyB, string sides)
        {
            var tests = Enumerable.Range(1, 6).Select(i =>
                new ClashReportTest($"Проверка {i}", 50.0, null, 0)
                {
                    IsSelectionAEmpty = emptyA,
                    IsSelectionBEmpty = emptyB
                }).ToList();

            string warning = ClashStatusFormatter.BackgroundEmptySelectionWarning("Средняя критичность", tests);

            string[] lines = warning.Split('\n');
            Assert.Equal(7, lines.Length);
            Assert.Equal("Средняя критичность · пустые наборы (6)", lines[0]);
            for (int i = 1; i <= 6; i++)
            {
                Assert.Equal($"Проверка {i} — {sides}", lines[i]);
            }
        }

        [Fact]
        public void EmptySelectionWarning_NamesTheTests()
        {
            Assert.Null(ClashStatusFormatter.EmptySelectionWarning(Array.Empty<string>()));

            string warning = ClashStatusFormatter.EmptySelectionWarning(new[] { "АР/Трубы", "КЖ/Трубы" });

            Assert.Contains("АР/Трубы", warning);
            Assert.Contains("КЖ/Трубы", warning);
        }

        [Fact]
        public void EmptyReport_ExportsExcelWithHeaderOnly()
        {
            string xlsxPath = Path.Combine(_tempDir, "empty.xlsx");

            new ExcelClashReportExporter().Export(Array.Empty<ClashReportTest>(), xlsxPath);

            using (XLWorkbook wb = new XLWorkbook(xlsxPath))
            {
                Assert.Single(wb.Worksheets);
                Assert.True(wb.Worksheets.Contains("Проверки"));
                Assert.All(wb.Worksheet("Проверки").Column(1).CellsUsed(), cell => Assert.Equal(1, cell.Address.RowNumber));
            }
        }

        [Fact]
        public void SelectReportTests_DropsExcludedAndKeepsOrder()
        {
            var tests = new[] { "A", "B", "C" }
                .Select(name => new ClashReportTest(name, 0.0, null, 0))
                .ToArray();

            Assert.Equal(new[] { "A", "C" },
                ExportHelpers.SelectReportTests(tests, new HashSet<string> { "B", "Gone" }).Select(test => test.Name));
            Assert.Equal(3, ExportHelpers.SelectReportTests(tests, new HashSet<string>()).Count);
        }

        [Fact]
        public void AssignFileStems_KeepsSuffixWhenAnEarlierTestIsExcluded()
        {
            var tests = new[] { "A/B", "A:B" }
                .Select(name => new ClashReportTest(name, 0.0, null, 0))
                .ToArray();

            var stems = ClashReportFileWriter.AssignFileStems(tests);
            var selected = ExportHelpers.SelectReportTests(tests, new HashSet<string> { "A/B" });

            Assert.Equal("A_B (2)", stems[selected.Single()]);
        }

        [Fact]
        public void ExcelExporter_ValidatesArguments()
        {
            Assert.Throws<ArgumentException>(() => new ExcelClashReportExporter().Export(CreateSampleTests(), "   "));
        }

        [Fact]
        public void ExcelExporter_CreatesUnifiedFilesSheetWithBothSidesMatchingOverview()
        {
            var check1 = new ClashReportTest("AR vs MEP", 50.0, new DateTime(2026, 12, 10), 6);
            check1.FilePairs[(("01_AR.nwc", Discipline.Architecture), ("01_EOM.nwc", Discipline.ElectricalSystems))] = 3;
            check1.FilePairs[(("01_AR.nwc", Discipline.Architecture), ("01_PS.nwc", Discipline.FireAlarmSystems))] = 1;
            check1.FilePairs[(("01_AR.nwc", Discipline.Architecture), ("01_AR.nwc", Discipline.Architecture))] = 2;
            check1.FilePairs[(("01_AR.nwc", Discipline.Architecture), ("01_ZERO.nwc", Discipline.PlumbingSystems))] = 0;

            var check2 = new ClashReportTest("Same Name Across Disciplines", double.NaN, new DateTime(2026, 12, 11), 2);
            check2.FilePairs[(("Shared.nwc", Discipline.StructuralDesign), ("Shared.nwc", Discipline.FireAlarmSystems))] = 2;

            string xlsxPath = Path.Combine(_tempDir, "unified_files.xlsx");
            new ExcelClashReportExporter().Export(new[] { check1, check2 }, xlsxPath);

            using (XLWorkbook wb = new XLWorkbook(xlsxPath))
            {
                Assert.Equal(new[] { "Сводка", "Проверки", "По файлам" }, wb.Worksheets.Select(ws => ws.Name).ToArray());

                IXLWorksheet overview = wb.Worksheet("Сводка");
                var overviewTotals = new Dictionary<(string Name, string Code), int>();
                int row = 4;
                while (!string.Equals(overview.Cell(row, 1).GetString(), "Файл", StringComparison.Ordinal))
                {
                    row++;
                }

                for (row++; row <= overview.LastRowUsed().RowNumber(); row++)
                {
                    overviewTotals[(overview.Cell(row, 1).GetString(), overview.Cell(row, 2).GetString())] =
                        overview.Cell(row, 3).GetValue<int>();
                }

                IXLWorksheet filesSheet = wb.Worksheet("По файлам");
                Assert.Equal(new[] { "Файл", "Код", "Проверка", "Допуск (мм)", "Коллизий" },
                    Enumerable.Range(1, 5).Select(col => filesSheet.Cell(1, col).GetString()).ToArray());

                var detailTotals = new Dictionary<(string Name, string Code), int>();
                for (int r = 2; r <= filesSheet.LastRowUsed().RowNumber(); r++)
                {
                    var key = (filesSheet.Cell(r, 1).GetString(), filesSheet.Cell(r, 2).GetString());
                    detailTotals.TryGetValue(key, out int prev);
                    detailTotals[key] = prev + filesSheet.Cell(r, 5).GetValue<int>();
                }

                Assert.Equal(overviewTotals.Count, detailTotals.Count);
                foreach (var entry in overviewTotals)
                {
                    Assert.Equal(entry.Value, detailTotals[entry.Key]);
                }

                Assert.Equal(6, detailTotals[("01_AR.nwc", "АР")]);
                Assert.Equal(3, detailTotals[("01_EOM.nwc", "ЭОМ")]);
                Assert.Equal(1, detailTotals[("01_PS.nwc", "ПС")]);
                Assert.Equal(2, detailTotals[("Shared.nwc", "КР")]);
                Assert.Equal(2, detailTotals[("Shared.nwc", "ПС")]);
                Assert.False(detailTotals.ContainsKey(("01_ZERO.nwc", "ВК")));
            }
        }

        [Fact]
        public void ExcelExporter_SortsFilesSheetByDisciplineNaturalFileNameAndClashes()
        {
            var checkSmall = new ClashReportTest("Small Check", 10.0, null, 4);
            checkSmall.FilePairs[(("0671_S2_AR.nwc", Discipline.Architecture), ("0671_s2_ar.nwc", Discipline.Architecture))] = 1;
            checkSmall.FilePairs[(("0671_S10_AR.nwc", Discipline.Architecture), ("0671_S1_AR.nwc", Discipline.Architecture))] = 1;
            checkSmall.FilePairs[(("Custom.nwc", Discipline.Undefined), (ClashReportBuilder.UnknownFileName, Discipline.Undefined))] = 1;
            checkSmall.FilePairs[(("0671_VK.nwc", Discipline.PlumbingSystems), ("0671_OV.nwc", Discipline.HeatingVentilation))] = 1;

            var checkLarge = new ClashReportTest("Large Check", 20.0, null, 5);
            checkLarge.FilePairs[(("0671_S1_AR.nwc", Discipline.Architecture), ("0671_S2_AR.nwc", Discipline.Architecture))] = 5;

            string xlsxPath = Path.Combine(_tempDir, "sorted_files.xlsx");
            new ExcelClashReportExporter().Export(new[] { checkSmall, checkLarge }, xlsxPath);

            using (XLWorkbook wb = new XLWorkbook(xlsxPath))
            {
                IXLWorksheet filesSheet = wb.Worksheet("По файлам");
                var actual = Enumerable.Range(2, filesSheet.LastRowUsed().RowNumber() - 1)
                    .Select(r => $"{filesSheet.Cell(r, 2).GetString()}|{filesSheet.Cell(r, 1).GetString()}|{filesSheet.Cell(r, 3).GetString()}|{filesSheet.Cell(r, 5).GetValue<int>()}")
                    .ToArray();

                string[] expected =
                {
                    "АР|0671_S1_AR.nwc|Large Check|5",
                    "АР|0671_S1_AR.nwc|Small Check|1",
                    "АР|0671_S2_AR.nwc|Large Check|5",
                    "АР|0671_S2_AR.nwc|Small Check|1",
                    "АР|0671_S10_AR.nwc|Small Check|1",
                    "ВК|0671_VK.nwc|Small Check|1",
                    "ОВ|0671_OV.nwc|Small Check|1",
                    "?|Custom.nwc|Small Check|1",
                    "?|Без файла|Small Check|1"
                };

                Assert.Equal(expected, actual);
            }
        }

        [Fact]
        public void SourceFileCache_DistinguishesSameNameInDifferentSections()
        {
            var cache = new ClashReportBuilder.SourceFileCache();
            const string structural = @"C:\Project\02_KR\05_NWC\CustomModel.nwc";
            const string fireAlarm = @"C:\Project\07_PS\05_NWC\CustomModel.nwc";

            Assert.Equal(("CustomModel", Discipline.StructuralDesign), cache.ResolveSource(structural));
            Assert.Equal(("CustomModel", Discipline.FireAlarmSystems), cache.ResolveSource(fireAlarm));
            Assert.Equal(("CustomModel", Discipline.StructuralDesign), cache.ResolveSource(structural));
            Assert.Null(cache.ResolveSource(null).FileName);
            Assert.Null(cache.ResolveSource("  ").FileName);
        }

        [Theory]
        [InlineData(@"C:\Projects\AR\0671_01_01_S2_AR_01_M3.nwc", "0671_01_01_S2_AR_01_M3")]
        [InlineData(@"\\server\share\models\0671_01_01_S1_KR_01_M3.rvt", "0671_01_01_S1_KR_01_M3")]
        [InlineData("models/sub/0671_01_01_OV_01_M3.nwc", "0671_01_01_OV_01_M3")]
        [InlineData("0671_01_01_VK_01_M3", "0671_01_01_VK_01_M3")]
        [InlineData("Section 1.2.nwc", "Section 1.2")]
        [InlineData(@"C:\Models\AR <Test>.nwc", "AR <Test>")]
        [InlineData(".hidden", ".hidden")]
        [InlineData(null, null)]
        [InlineData("", null)]
        [InlineData("   ", null)]
        [InlineData(@"C:\Models\", null)]
        public void ExtractModelFileName_ExtractsStemSafely(string rawSource, string expected)
        {
            Assert.Equal(expected, ClashReportBuilder.ExtractModelFileName(rawSource));
        }

        [Fact]
        public void Export_OverviewKeepsSingleLineHeightForTypicalLongNamesAndFitsPartnerHeaders()
        {
            string longFileName = "0671_01_01_S1_HVAC_Equipment_Model_VeryLongV1"; // 45 chars
            Assert.Equal(45, longFileName.Length);

            var test = new ClashReportTest("HVAC Check", 10.0, null, 2);
            test.FilePairs[((longFileName, Discipline.HVACSystems), ("0671_01_01_S1_EOM_01_M3", Discipline.ElectricalSystems))] = 2;

            string xlsxPath = Path.Combine(_tempDir, "overview_layout.xlsx");
            new ExcelClashReportExporter().Export(new[] { test }, xlsxPath);

            using (XLWorkbook wb = new XLWorkbook(xlsxPath))
            {
                IXLWorksheet sheet = wb.Worksheet("Сводка");
                // Row 4 is HVACSystems ("Отопление, вентиляция и кондиционирование", 41 chars).
                Assert.Equal(20, sheet.Row(4).Height);
                // Row 9 is the 45-char file name (EOM sorts before HVAC when totals tie).
                Assert.Equal(longFileName, sheet.Cell(9, 1).GetString());
                Assert.Equal(20, sheet.Row(9).Height);
                // Partner columns leave room for AutoFilter dropdown arrows next to "с ОВиК" / "с ЭОМ".
                Assert.Equal(13, sheet.Column(4).Width);
                Assert.Equal(13, sheet.Column(5).Width);
            }
        }

        [Theory]
        [InlineData(@"C:\Project\01_PROJECT\02_KR\05_NWC\CustomModel.nwc", "CustomModel", Discipline.StructuralDesign)]
        [InlineData(@"C:\Project\01_PROJECT\06_SS\05_NWC\CustomModel.nwc", "CustomModel", Discipline.CommunicationSystems)]
        [InlineData(@"C:\Project\01_PROJECT\07_PS\05_NWC\CustomModel.nwc", "CustomModel", Discipline.FireAlarmSystems)]
        [InlineData(@"C:\Project\01_PROJECT\08_APT\05_NWC\CustomModel.nwc", "CustomModel", Discipline.FireSuppressionSystems)]
        [InlineData(@"C:\Project\01_PROJECT\08_АПТ\05_NWC\CustomModel.nwc", "CustomModel", Discipline.FireSuppressionSystems)]
        [InlineData(@"C:\Project\01_PROJECT\06_СС\05_NWC\CustomModel.nwc", "CustomModel", Discipline.CommunicationSystems)]
        [InlineData(@"C:\Project\01_PROJECT\07_ПС\05_NWC\CustomModel.nwc", "CustomModel", Discipline.FireAlarmSystems)]
        [InlineData(@"C:\Project\01_PROJECT\01_АР\05_NWC\CustomModel.nwc", "CustomModel", Discipline.Architecture)]
        [InlineData(@"C:\Project\01_PROJECT\01_АС\05_NWC\CustomModel.nwc", "CustomModel", Discipline.Architecture)]
        [InlineData(@"C:\Project\01_PROJECT\02_КЖ\05_NWC\CustomModel.nwc", "CustomModel", Discipline.StructuralDesign)]
        [InlineData(@"C:\Project\01_PROJECT\02_КР\05_NWC\CustomModel.nwc", "CustomModel", Discipline.StructuralDesign)]
        [InlineData(@"C:\Project\01_PROJECT\02_КГ\05_NWC\CustomModel.nwc", "CustomModel", Discipline.StructuralDesign)]
        [InlineData(@"C:\Project\01_PROJECT\03_ЭМ\05_NWC\CustomModel.nwc", "CustomModel", Discipline.ElectricalSystems)]
        [InlineData(@"C:\Project\01_PROJECT\03_ЭОМ\05_NWC\CustomModel.nwc", "CustomModel", Discipline.ElectricalSystems)]
        [InlineData(@"C:\Project\01_PROJECT\04_ОВ\05_NWC\CustomModel.nwc", "CustomModel", Discipline.HeatingVentilation)]
        [InlineData(@"C:\Project\01_PROJECT\05_ВК\05_NWC\CustomModel.nwc", "CustomModel", Discipline.PlumbingSystems)]
        [InlineData(@"C:\Project\01_PROJECT\06_ОВиК\05_NWC\CustomModel.nwc", "CustomModel", Discipline.HVACSystems)]
        [InlineData(@"C:\Project\0671_SS01.nwc", "0671_SS01.nwc", Discipline.CommunicationSystems)]
        [InlineData(@"C:\Project\0671_PS01.nwc", "0671_PS01.nwc", Discipline.FireAlarmSystems)]
        [InlineData(@"C:\Project\0671_APT01.nwc", "0671_APT01.nwc", Discipline.FireSuppressionSystems)]
        [InlineData(@"C:\Project\0671_АПТ01.nwc", "0671_АПТ01.nwc", Discipline.FireSuppressionSystems)]
        [InlineData(@"C:\Project\0671_СС01.nwc", "0671_СС01.nwc", Discipline.CommunicationSystems)]
        [InlineData(@"C:\Project\0671_ПС01.nwc", "0671_ПС01.nwc", Discipline.FireAlarmSystems)]
        [InlineData(@"C:\Project\0671_01_01_S2_EM01_01_M3.nwc", "0671_01_01_S2_EM01_01_M3", Discipline.ElectricalSystems)]
        [InlineData(@"C:\Project\3240_01_03_S1_ОВ2_01_M3.nwc", "3240_01_03_S1_ОВ2_01_M3", Discipline.HeatingVentilation)]
        [InlineData(@"C:\Project\3240_01_03_S1_ОВиК_01_M3.nwc", "3240_01_03_S1_ОВиК_01_M3", Discipline.HVACSystems)]
        [InlineData(@"<bad>\01_AR.nwc", "01_AR", Discipline.Architecture)]
        [InlineData(@"C:\Project\0322_00_01_00_FM_01_M3.nwc", "0322_00_01_00_FM_01_M3", Discipline.Undefined)]
        public void ProjectStructureHelper_ResolvesDisciplineFromPathAndFileName(
            string rawSourcePath,
            string fileName,
            Discipline expected)
        {
            Assert.Equal(expected, ProjectStructureHelper.ResolveModelDiscipline(rawSourcePath, fileName));
        }

        [Fact]
        public void EscapeRelativeReportLink_EscapesSpecialCharactersAndPreservesPathSeparators()
        {
            string link = ClashReportFileWriter.EscapeRelativeReportLink("../Model # 100% & O'Brien Images/XML/Check 1/image.jpg");

            Assert.Equal("../Model%20%23%20100%25%20%26%20O%27Brien%20Images/XML/Check%201/image.jpg", link);
            Assert.Equal("/a//b%27c/", ClashReportFileWriter.EscapeRelativeReportLink("/a//b'c/"));
            Assert.Equal(string.Empty, ClashReportFileWriter.EscapeRelativeReportLink(string.Empty));
        }


        [Fact]
        public void RelinkedReport_StreamsLinksAndItemPathsAcrossInterleavedMatches()
        {
            string work = Directory.CreateDirectory(Path.Combine(_tempDir, "interleaved_work")).FullName;
            string image = Path.Combine(work, "view.jpg");
            string report = Path.Combine(work, "report.html");
            string target = Path.Combine(_tempDir, "interleaved.html");
            File.WriteAllText(image, "image");
            File.WriteAllText(report, "<img src='unknown.jpg'><img src='view.jpg'><node>A.nwc</node><img src='view.jpg'><node>B.nwc</node>");

            ClashReportFileWriter.WriteRelinkedReport(
                report,
                target,
                work,
                new[] { image },
                Path.Combine(_tempDir, "Images"),
                "Images/",
                new Dictionary<string, string> { ["A.nwc"] = "A.rvt" });

            Assert.Equal(
                "<img src='unknown.jpg'><img src='Images/view.jpg'><node>A.rvt</node><img src='Images/view.jpg'><node>B.nwc</node>",
                File.ReadAllText(target));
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
        public void IsLocked_ReportsOnlyFilesHeldOpenByAnotherHandle()
        {
            string target = Path.Combine(_tempDir, "report.html");
            Assert.False(FileWriteHelper.IsLocked(target));

            File.WriteAllText(target, "old");
            Assert.False(FileWriteHelper.IsLocked(target));

            using (File.Open(target, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.True(FileWriteHelper.IsLocked(target));
            }

            Assert.Equal("old", File.ReadAllText(target));
        }

        [Fact]
        public void ProcessWithRetry_WaitsForARealLockToBeReleased()
        {
            string target = Path.Combine(_tempDir, "report.html");
            File.WriteAllText(target, "old");

            using (FileStream holder = File.Open(target, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.Single(Wait(TimeSpan.Zero));

                using (new System.Threading.Timer(_ => holder.Dispose(), null, 200, System.Threading.Timeout.Infinite))
                {
                    Assert.Empty(Wait(TimeSpan.FromSeconds(30)));
                }
            }

            IReadOnlyCollection<string> Wait(TimeSpan timeout) =>
                FileWriteHelper.ProcessWithRetry(new[] { target }, path => !FileWriteHelper.IsLocked(path), _ => true, timeout);
        }

        [Fact]
        public void ExcelReport_WhenTargetIsOpen_KeepsOldFileAndNamesIt()
        {
            DocumentReportTarget target = new DocumentReportTarget(_tempDir, "Model");
            string filePath = target.ExcelFilePath;
            File.WriteAllText(filePath, "old");
            List<string> savedFiles = new List<string>();
            List<string> errors = new List<string>();

            using (File.Open(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.False(ExportHelpers.TryExportExcelReport(CreateSampleTests(), target, savedFiles, errors));
                Assert.Empty(errors);
                ExportHelpers.RetryExcelReport(CreateSampleTests(), target, savedFiles, errors, TimeSpan.Zero);
            }

            Assert.Empty(savedFiles);
            string error = Assert.Single(errors);
            Assert.Contains(Path.GetFileName(filePath), error);
            Assert.Contains("файл открыт в другой программе", error);
            Assert.Equal("old", File.ReadAllText(filePath));

            errors.Clear();
            ExportHelpers.RetryExcelReport(CreateSampleTests(), target, savedFiles, errors, TimeSpan.Zero);
            Assert.Empty(errors);
            Assert.Equal(filePath, Assert.Single(savedFiles));
        }

        [Fact]
        public void ExcelReport_WhenHolderAllowsReplacing_IsSavedAtOnce()
        {
            DocumentReportTarget target = new DocumentReportTarget(_tempDir, "Model");
            string filePath = Path.Combine(_tempDir, "Model Total ClashData.xlsx");
            File.WriteAllText(filePath, "old");
            List<string> savedFiles = new List<string>();
            List<string> errors = new List<string>();

            using (File.Open(filePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                Assert.True(ExportHelpers.TryExportExcelReport(CreateSampleTests(), target, savedFiles, errors));
            }

            Assert.Empty(errors);
            Assert.Equal(filePath, Assert.Single(savedFiles));
        }

        [Fact]
        public void ProcessWithRetry_MovesBusyItemToTheTailAndWaitsForIt()
        {
            List<string> calls = new List<string>();
            int busyChecks = 0;

            var left = FileWriteHelper.ProcessWithRetry(
                new[] { "busy", "a", "b" },
                item => { calls.Add(item); return item != "busy" || ++busyChecks == 3; },
                _ => true,
                TimeSpan.FromSeconds(30));

            Assert.Empty(left);
            Assert.Equal(new[] { "busy", "a", "b", "busy", "busy" }, calls);
        }

        [Fact]
        public void ProcessWithRetry_SharesOneTimeoutBetweenBusyItems()
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var left = FileWriteHelper.ProcessWithRetry(Enumerable.Range(0, 50), _ => false, _ => true, TimeSpan.FromMilliseconds(500));

            Assert.Equal(50, left.Count);
            // Waiting for each item in turn would take at least 25 s.
            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(10), timer.Elapsed.ToString());
        }

        [Fact]
        public void ProcessWithRetry_CancelStopsTheWait()
        {
            int checks = 0;
            var left = FileWriteHelper.ProcessWithRetry(new[] { "busy" }, _ => false, _ => ++checks < 3, TimeSpan.FromMinutes(5));

            Assert.Equal("busy", Assert.Single(left));
            Assert.Equal(3, checks);
        }

        [Fact]
        public void IsLocked_ReadOnlyFileThrowsBeforeExport()
        {
            string target = Path.Combine(_tempDir, "report.html");
            File.WriteAllText(target, "old");
            File.SetAttributes(target, FileAttributes.ReadOnly);
            try
            {
                Assert.Throws<UnauthorizedAccessException>(() => FileWriteHelper.IsLocked(target));
            }
            finally
            {
                File.SetAttributes(target, FileAttributes.Normal);
            }
        }

        [Fact]
        public void RelinkedReport_PreservesUtf16AndRewritesLinksAndModelsAcrossBufferBoundary()
        {
            string work = Directory.CreateDirectory(Path.Combine(_tempDir, "work")).FullName;
            string image = Path.Combine(work, "view.jpg");
            string report = Path.Combine(work, "report.html");
            string target = Path.Combine(_tempDir, "report.html");
            string prefix = new string('а', 8191) + "😀";
            File.WriteAllText(image, "image");
            File.WriteAllText(report, prefix + "<node>A.nwc</node><img src='view.jpg'>", System.Text.Encoding.Unicode);

            ClashReportFileWriter.WriteRelinkedReport(report, target, work, new[] { image },
                Path.Combine(_tempDir, "Images"), "Images/", new Dictionary<string, string> { ["A.nwc"] = "A.rvt" });

            string expected = prefix + "<node>A.rvt</node><img src='Images/view.jpg'>";
            Assert.Equal(expected, File.ReadAllText(target));
            Assert.Equal(0xFF, File.ReadAllBytes(target)[0]);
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
        public void RelinkedReport_WritesTheSourceRvtInsteadOfTheNwcInItemPaths()
        {
            string work = Directory.CreateDirectory(Path.Combine(_tempDir, "work")).FullName;
            string report = Path.Combine(work, "report.html");
            string target = Path.Combine(_tempDir, "report.html");
            File.WriteAllText(report,
                "<td>Файл\n  &gt;\n  Файл\n  &gt;\n  A &amp; B.nwc\n  &gt;\n  01 Этаж</td>"
                + "<td>Файл &gt; Old.nwc &gt; Стены</td><td>A &amp; B.nwc</td>"
                + "<pathlink>\n <node>Файл</node>\n <node>Файл</node>\n <node>A &amp; B.nwc</node>\n <node>01 Этаж</node></pathlink>");

            ClashReportFileWriter.WriteRelinkedReport(
                report, target, work, new string[0], Path.Combine(_tempDir, "Images"), "Images/",
                new Dictionary<string, string> { ["A & B.nwc"] = @"\\server\A & B.rvt" });

            // The absolute path replaces the "Файл > Файл" nodes before the model. A model without
            // a known source and a cell that is not a path keep the native text.
            Assert.Equal(
                "<td>\\\\server\\A &amp; B.rvt\n  &gt;\n  01 Этаж</td>"
                + "<td>Файл &gt; Old.nwc &gt; Стены</td><td>A &amp; B.nwc</td>"
                + "<pathlink>\n <node>\\\\server\\A &amp; B.rvt</node>\n <node>01 Этаж</node></pathlink>",
                File.ReadAllText(target));
        }

        [Theory]
        // A model without a known source before the known one.
        [InlineData("<td>Файл &gt; Fed.nwc &gt; A.nwc &gt; L1</td>", "<td>a.rvt &gt; L1</td>")]
        [InlineData("<pathlink><node>Файл</node><node>Fed.nwc</node><node>A.nwc</node><node>L1</node></pathlink>",
            "<pathlink><node>a.rvt</node><node>L1</node></pathlink>")]
        // Two known models: the deeper one is the source of the element.
        [InlineData("<td>Файл &gt; B.nwc &gt; A.nwc &gt; L1</td>", "<td>a.rvt &gt; L1</td>")]
        // A model without a known source after the known one.
        [InlineData("<td>Файл &gt; A.nwc &gt; Fed.nwc &gt; L1</td>", "<td>a.rvt &gt; Fed.nwc &gt; L1</td>")]
        public void RelinkedReport_PicksTheDeepestModelWithAKnownSource(string native, string expected)
        {
            string work = Directory.CreateDirectory(Path.Combine(_tempDir, "work")).FullName;
            string report = Path.Combine(work, "report.html");
            string target = Path.Combine(_tempDir, "report.html");
            File.WriteAllText(report, native);

            ClashReportFileWriter.WriteRelinkedReport(
                report, target, work, new string[0], Path.Combine(_tempDir, "Images"), "Images/",
                new Dictionary<string, string> { ["A.nwc"] = "a.rvt", ["B.nwc"] = "b.rvt" });

            Assert.Equal(expected, File.ReadAllText(target));
        }

        [Fact]
        public void RelinkedReport_FailedImageCopyReportsTheIoErrorAndKeepsTheOldReport()
        {
            string work = Directory.CreateDirectory(Path.Combine(_tempDir, "work")).FullName;
            string report = Path.Combine(work, "report.html");
            File.WriteAllText(report, "new");
            string target = Path.Combine(_tempDir, "report.html");
            File.WriteAllText(target, "old");

            Assert.Throws<FileNotFoundException>(() => ClashReportFileWriter.WriteRelinkedReport(
                report, target, work, new[] { Path.Combine(work, "missing.jpg") }, Path.Combine(_tempDir, "Images"), "Images/"));

            Assert.Equal("old", File.ReadAllText(target));
        }

        [Fact]
        public void RelinkedReport_BusyImageIsReportedAsBusyAndSucceedsOnRetry()
        {
            string work = Directory.CreateDirectory(Path.Combine(_tempDir, "work")).FullName;
            string report = Path.Combine(work, "report.html");
            string image = Path.Combine(work, "view.jpg");
            File.WriteAllText(report, "new");
            File.WriteAllText(image, "new image");
            string target = Path.Combine(_tempDir, "report.html");
            string images = Directory.CreateDirectory(Path.Combine(_tempDir, "Images")).FullName;
            string targetImage = Path.Combine(images, "view.jpg");
            File.WriteAllText(target, "old");
            File.WriteAllText(targetImage, "old image");

            using (File.Open(targetImage, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                // The exporter retries a report only on this kind of error.
                Assert.True(FileWriteHelper.IsSharingViolation(Assert.Throws<IOException>(Write)));
                Assert.Equal("old", File.ReadAllText(target));
            }

            Write();
            Assert.Equal("new", File.ReadAllText(target));
            Assert.Equal("new image", File.ReadAllText(targetImage));

            void Write() => ClashReportFileWriter.WriteRelinkedReport(report, target, work, new[] { image }, images, "Images/");
        }

        [Fact]
        public void RelinkedReport_FlattensNativeReportFilesFolderIntoSiblingTestFilesFolder()
        {
            string stem = ClashReportFileWriter.SanitizeFileName("AR vs КР #1 & 'Test'", FreshNames());
            string assetsFolderName = stem + ClashReportFileWriter.AssetsFolderSuffix;
            string escapedFolder = ClashReportFileWriter.EscapeRelativeReportLink(assetsFolderName) + "/";

            string htmlWork = Directory.CreateDirectory(Path.Combine(_tempDir, "html_work")).FullName;
            string htmlAssetsDir = Directory.CreateDirectory(Path.Combine(htmlWork, "report_files")).FullName;
            string htmlNestedDir = Directory.CreateDirectory(Path.Combine(htmlAssetsDir, "sub")).FullName;
            string htmlImg = Path.Combine(htmlAssetsDir, "cd000001.jpg");
            string htmlNestedImg = Path.Combine(htmlNestedDir, "detail.png");
            File.WriteAllText(htmlImg, "html image");
            File.WriteAllText(htmlNestedImg, "nested image");
            string htmlReport = Path.Combine(htmlWork, "report.html");
            File.WriteAllText(htmlReport, "<img src=\"report_files/cd000001.jpg\"><img src=\"report_files/sub/detail.png\">");

            string htmlOutDir = Directory.CreateDirectory(Path.Combine(_tempDir, "HTML Reports")).FullName;
            string htmlTarget = Path.Combine(htmlOutDir, stem + ".html");
            string htmlTargetAssets = Path.Combine(htmlOutDir, assetsFolderName);
            ClashReportFileWriter.WriteRelinkedReport(
                htmlReport,
                htmlTarget,
                htmlWork,
                new[] { htmlImg, htmlNestedImg },
                htmlTargetAssets,
                assetsFolderName + "/");

            string htmlContent = File.ReadAllText(htmlTarget);
            Assert.Equal($"<img src=\"{escapedFolder}cd000001.jpg\"><img src=\"{escapedFolder}sub/detail.png\">", htmlContent);
            Assert.DoesNotContain("../", htmlContent);
            Assert.Equal("html image", File.ReadAllText(Path.Combine(htmlTargetAssets, "cd000001.jpg")));
            Assert.Equal("nested image", File.ReadAllText(Path.Combine(htmlTargetAssets, "sub", "detail.png")));
            Assert.False(Directory.Exists(Path.Combine(htmlTargetAssets, "report_files")));

            string xmlWork = Directory.CreateDirectory(Path.Combine(_tempDir, "xml_work")).FullName;
            string xmlAssetsDir = Directory.CreateDirectory(Path.Combine(xmlWork, "report_files")).FullName;
            string xmlImg = Path.Combine(xmlAssetsDir, "cd000001.jpg");
            File.WriteAllText(xmlImg, "xml image");
            string xmlReport = Path.Combine(xmlWork, "report.xml");
            File.WriteAllText(xmlReport, "<clashresult image=\"report_files\\cd000001.jpg\" />");

            string xmlOutDir = Directory.CreateDirectory(Path.Combine(_tempDir, "XML Reports")).FullName;
            string xmlTarget = Path.Combine(xmlOutDir, stem + ".xml");
            string xmlTargetAssets = Path.Combine(xmlOutDir, assetsFolderName);
            ClashReportFileWriter.WriteRelinkedReport(
                xmlReport,
                xmlTarget,
                xmlWork,
                new[] { xmlImg },
                xmlTargetAssets,
                assetsFolderName + "/");

            string xmlContent = File.ReadAllText(xmlTarget);
            Assert.Equal($"<clashresult image=\"{escapedFolder}cd000001.jpg\" />", xmlContent);
            Assert.DoesNotContain("../", xmlContent);
            Assert.Equal("xml image", File.ReadAllText(Path.Combine(xmlTargetAssets, "cd000001.jpg")));
            Assert.False(Directory.Exists(Path.Combine(xmlTargetAssets, "report_files")));
        }

        [Fact]
        public void RelinkedReport_RemovesStaleAssetsAfterSuccessfulWrite()
        {
            string stem = "Check 1";
            string assetsFolderName = stem + ClashReportFileWriter.AssetsFolderSuffix;
            string outDir = Directory.CreateDirectory(Path.Combine(_tempDir, "out")).FullName;
            string targetFile = Path.Combine(outDir, stem + ".html");
            string targetAssets = Directory.CreateDirectory(Path.Combine(outDir, assetsFolderName)).FullName;

            string staleRootFile = Path.Combine(targetAssets, "stale.jpg");
            string staleNestedDir = Directory.CreateDirectory(Path.Combine(targetAssets, "report_files", "old")).FullName;
            string staleNestedFile = Path.Combine(staleNestedDir, "old.jpg");
            File.WriteAllText(staleRootFile, "old root");
            File.WriteAllText(staleNestedFile, "old nested");

            string work = Directory.CreateDirectory(Path.Combine(_tempDir, "work_stale")).FullName;
            string workAssets = Directory.CreateDirectory(Path.Combine(work, "report_files")).FullName;
            string freshImg = Path.Combine(workAssets, "fresh.jpg");
            File.WriteAllText(freshImg, "fresh image");
            string report = Path.Combine(work, "report.html");
            File.WriteAllText(report, "<img src=\"report_files/fresh.jpg\">");

            ClashReportFileWriter.WriteRelinkedReport(
                report,
                targetFile,
                work,
                new[] { freshImg },
                targetAssets,
                assetsFolderName + "/");

            Assert.True(File.Exists(Path.Combine(targetAssets, "fresh.jpg")));
            Assert.False(File.Exists(staleRootFile));
            Assert.False(File.Exists(staleNestedFile));
            Assert.False(Directory.Exists(Path.Combine(targetAssets, "report_files")));
        }

        [Fact]
        public void CleanupStaleAssets_RemovesEmptySiblingAssetsFolderWhenReportHasNoAssets()
        {
            string outDir = Directory.CreateDirectory(Path.Combine(_tempDir, "no_assets")).FullName;
            string targetFile = Path.Combine(outDir, "Check 1.html");
            File.WriteAllText(targetFile, "report without images");
            string assetsDir = Directory.CreateDirectory(Path.Combine(outDir, "Check 1_files")).FullName;
            File.WriteAllText(Path.Combine(assetsDir, "old.jpg"), "stale");

            ClashReportFileWriter.CleanupStaleAssets(assetsDir, new HashSet<string>());

            Assert.False(Directory.Exists(assetsDir));
            Assert.True(File.Exists(targetFile));
        }

        [Fact]
        public void RelinkedReport_PreservesReportFilesPrefixWhenRootAssetHasSameName()
        {
            string work = Directory.CreateDirectory(Path.Combine(_tempDir, "collision_work")).FullName;
            string prefixedImg = Path.Combine(Directory.CreateDirectory(Path.Combine(work, "report_files")).FullName, "view.jpg");
            string doublePrefixedImg = Path.Combine(Directory.CreateDirectory(Path.Combine(work, "report_files", "report_files")).FullName, "view.jpg");
            string rootImg = Path.Combine(work, "view.jpg");
            File.WriteAllText(prefixedImg, "prefixed image");
            File.WriteAllText(doublePrefixedImg, "double prefixed image");
            File.WriteAllText(rootImg, "root image");
            string report = Path.Combine(work, "report.html");
            File.WriteAllText(report, "<img src=\"report_files/view.jpg\"><img src=\"report_files/report_files/view.jpg\"><img src=\"view.jpg\">");

            string outDir = Directory.CreateDirectory(Path.Combine(_tempDir, "collision_out")).FullName;
            string target = Path.Combine(outDir, "Test.html");
            string targetAssets = Path.Combine(outDir, "Test_files");

            ClashReportFileWriter.WriteRelinkedReport(
                report,
                target,
                work,
                new[] { prefixedImg, doublePrefixedImg, rootImg },
                targetAssets,
                "Test_files/");

            Assert.Equal(
                "<img src=\"Test_files/report_files/view.jpg\"><img src=\"Test_files/report_files/report_files/view.jpg\"><img src=\"Test_files/view.jpg\">",
                File.ReadAllText(target));
            Assert.Equal("prefixed image", File.ReadAllText(Path.Combine(targetAssets, "report_files", "view.jpg")));
            Assert.Equal("double prefixed image", File.ReadAllText(Path.Combine(targetAssets, "report_files", "report_files", "view.jpg")));
            Assert.Equal("root image", File.ReadAllText(Path.Combine(targetAssets, "view.jpg")));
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
        [InlineData(@"C:\Projects\Sub\Model.nwf", @"C:\Projects\Sub\По умолчанию", "Model Total ClashData")]
        [InlineData(@"C:\Model.nwf", @"C:\По умолчанию", "Model Total ClashData")]
        [InlineData(@"\\server\share\dir\Model.nwf", @"\\server\share\dir\По умолчанию", "Model Total ClashData")]
        [InlineData(@"C:\Projects\.nwf", @"C:\Projects\По умолчанию", "ClashManager Total ClashData")]
        public void TryResolveDocumentReportTarget_AcceptsValidFullyQualifiedPaths(
            string documentPath,
            string expectedDirectory,
            string expectedBaseName)
        {
            bool resolved = ExportHelpers.TryResolveDocumentReportTarget(documentPath, out DocumentReportTarget target, out string error);

            Assert.True(resolved);
            Assert.Equal(expectedDirectory, target.DirectoryPath);
            Assert.Equal(Path.Combine(expectedDirectory, expectedBaseName + ".xlsx"), target.ExcelFilePath);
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
        [InlineData(@"C:\Projects\Sub\Model.nwf", @"C:\Projects\Sub\По умолчанию\HTML", @"C:\Projects\Sub\По умолчанию\XML")]
        [InlineData(@"\\server\share\dir\Model.nwf", @"\\server\share\dir\По умолчанию\HTML", @"\\server\share\dir\По умолчанию\XML")]
        public void TryResolveDocumentReportTarget_ResolvesReportSubdirectories(
            string documentPath,
            string expectedHtmlDirectory,
            string expectedXmlDirectory)
        {
            bool resolved = ExportHelpers.TryResolveDocumentReportTarget(documentPath, out DocumentReportTarget target, out string error);

            Assert.True(resolved);
            Assert.Equal(expectedHtmlDirectory, target.HtmlDirectoryPath);
            Assert.Equal(expectedXmlDirectory, target.XmlDirectoryPath);
        }

        [Theory]
        [InlineData(
            @"C:\Projects\Sub\3240_00_M3.nwf",
            "ClashDetectiveSettings_Высокая_критичность_Navisworks_28062022",
            @"C:\Projects\Sub\3240 Высокая критичность",
            @"C:\Projects\Sub\3240 Высокая критичность\HTML",
            @"C:\Projects\Sub\3240 Высокая критичность\XML")]
        [InlineData(
            @"C:\Projects\Sub\ЖК-А_Б12_00_M3.nwf",
            "ClashDetectiveSettings_Высокая_критичность_Navisworks_28062022",
            @"C:\Projects\Sub\ЖК-А_Б12 Высокая критичность",
            @"C:\Projects\Sub\ЖК-А_Б12 Высокая критичность\HTML",
            @"C:\Projects\Sub\ЖК-А_Б12 Высокая критичность\XML")]
        [InlineData(
            @"C:\Projects\Sub\012А_00_M3.nwf",
            "ClashDetectiveSettings_Высокая_критичность_Navisworks_28062022",
            @"C:\Projects\Sub\012А Высокая критичность",
            @"C:\Projects\Sub\012А Высокая критичность\HTML",
            @"C:\Projects\Sub\012А Высокая критичность\XML")]
        [InlineData(
            @"C:\Projects\Sub\0123_00_M3.nwf",
            "ClashDetectiveSettings_Средняя_критичность_Navisworks_28062022",
            @"C:\Projects\Sub\0123 Средняя критичность",
            @"C:\Projects\Sub\0123 Средняя критичность\HTML",
            @"C:\Projects\Sub\0123 Средняя критичность\XML")]
        [InlineData(
            @"C:\Projects\Sub\Model.nwf",
            "ClashDetectiveSettings_Высокая_критичность_Navisworks_28062022",
            @"C:\Projects\Sub\Model Высокая критичность",
            @"C:\Projects\Sub\Model Высокая критичность\HTML",
            @"C:\Projects\Sub\Model Высокая критичность\XML")]
        [InlineData(
            @"C:\Model.nwf",
            "MediumChecks",
            @"C:\MediumChecks",
            @"C:\MediumChecks\HTML",
            @"C:\MediumChecks\XML")]
        [InlineData(
            @"\\server\share\dir\Model.nwd",
            "Средняя критичность",
            @"\\server\share\dir\Средняя критичность",
            @"\\server\share\dir\Средняя критичность\HTML",
            @"\\server\share\dir\Средняя критичность\XML")]
        [InlineData(
            @"C:\012А.nwf",
            "ВЫСОКАЯ критичность",
            @"C:\012А ВЫСОКАЯ критичность",
            @"C:\012А ВЫСОКАЯ критичность\HTML",
            @"C:\012А ВЫСОКАЯ критичность\XML")]
        public void TryResolveDocumentReportTarget_CreatesSeparateFolderPerTemplate(
            string documentPath,
            string templateName,
            string expectedDirectory,
            string expectedHtmlDirectory,
            string expectedXmlDirectory)
        {
            bool resolved = ExportHelpers.TryResolveDocumentReportTarget(documentPath, templateName, out DocumentReportTarget target, out string error);

            Assert.True(resolved);
            Assert.Null(error);
            Assert.Equal(expectedDirectory, target.DirectoryPath);
            Assert.Equal(expectedHtmlDirectory, target.HtmlDirectoryPath);
            Assert.Equal(expectedXmlDirectory, target.XmlDirectoryPath);
        }

        [Theory]
        [InlineData("Высокая критичность")]
        [InlineData("Средняя критичность")]
        public void TryResolveDocumentReportTarget_SeparatesSiblingDocumentsWithSamePrefix(string severity)
        {
            string manual = Path.Combine(_tempDir, "012А.nwf");
            string assembly = Path.Combine(_tempDir, "012А_00_M3.nwf");
            File.WriteAllText(manual, "");
            File.WriteAllText(assembly, "");

            Assert.True(ExportHelpers.TryResolveDocumentReportTarget(manual, severity, out var first, out _));
            Assert.True(ExportHelpers.TryResolveDocumentReportTarget(assembly, severity, out var second, out _));

            string shared = Path.Combine(_tempDir, "012А " + severity);
            Assert.Equal(shared + " (NWF)", first.DirectoryPath);
            Assert.Equal(shared + " (сборка)", second.DirectoryPath);
        }


        [Theory]
        [InlineData("Template: A/B*?", "Template_ A_B__")]
        [InlineData("CON", "_CON")]
        [InlineData("NUL.1", "_NUL.1")]
        [InlineData("Name . ", "Name")]
        [InlineData("...", ExportHelpers.DefaultTemplateFolderName)]
        [InlineData("..", ExportHelpers.DefaultTemplateFolderName)]
        [InlineData(@"..\..\Other", ".._.._Other")]
        [InlineData(@"C:\Other", "C__Other")]
        [InlineData("   ", ExportHelpers.DefaultTemplateFolderName)]
        [InlineData("Template.v1.2", "Template.v1.2")]
        public void TryResolveDocumentReportTarget_SanitizesTemplateFolderName(
            string templateName,
            string expectedFolderName)
        {
            bool resolved = ExportHelpers.TryResolveDocumentReportTarget(@"C:\Projects\Model.nwf", templateName, out DocumentReportTarget target, out string error);

            Assert.True(resolved);
            Assert.Null(error);
            Assert.Equal(Path.Combine(@"C:\Projects", expectedFolderName), target.DirectoryPath);
        }

        [Fact]
        public void SanitizeFileName_WithNullUsedNames_ReturnsSanitizedNameWithoutTracking()
        {
            Assert.Equal("A_B", ClashReportFileWriter.SanitizeFileName("A/B", null));
            Assert.Equal("Default", ClashReportFileWriter.SanitizeFileName("   ", null, "Default"));
        }

        [Fact]
        public void ExcelExporter_CreatesMissingTemplateSubfolderFromResolvedTarget()
        {
            string documentPath = Path.Combine(_tempDir, "Model.nwf");
            bool resolved = ExportHelpers.TryResolveDocumentReportTarget(documentPath, "Высокая критичность", out DocumentReportTarget target, out string error);

            Assert.True(resolved);
            Assert.Null(error);
            Assert.False(Directory.Exists(target.DirectoryPath));

            string xlsxPath = target.ExcelFilePath;
            new ExcelClashReportExporter().Export(CreateSampleTests(), xlsxPath);

            Assert.True(Directory.Exists(target.DirectoryPath));
            Assert.True(File.Exists(xlsxPath));
        }

        [Theory]
        [InlineData(@"C:\Short\report.xlsx", false, @"C:\Short\report.xlsx")]
        [InlineData(@"\\server\share\report.xlsx", false, @"\\server\share\report.xlsx")]
        [InlineData(@"C:\Short\report.xlsx", true, @"\\?\C:\Short\report.xlsx")]
        [InlineData(@"\\server\share\report.xlsx", true, @"\\?\UNC\server\share\report.xlsx")]
        [InlineData(@"\\?\C:\Already\Prefixed.xlsx", false, @"\\?\C:\Already\Prefixed.xlsx")]
        [InlineData(@"\\?\UNC\server\share\Prefixed.xlsx", true, @"\\?\UNC\server\share\Prefixed.xlsx")]
        public void FileWriteHelper_ToIoPath_AddsAndStripsExtendedPrefix(
            string inputPath,
            bool forceExtended,
            string expectedIoPath)
        {
            string ioPath = FileWriteHelper.ToIoPath(inputPath, forceExtended);
            Assert.Equal(expectedIoPath, ioPath);

            string roundTripped = FileWriteHelper.StripExtendedPrefix(ioPath);
            Assert.Equal(FileWriteHelper.StripExtendedPrefix(inputPath), roundTripped);
        }

        [Fact]
        public void FileWriteHelper_ToIoPath_AutomaticallyPrefixesPathsAtOrAboveThreshold()
        {
            string longDrive = @"C:\Projects\" + new string('a', 240) + @"\report.xlsx";
            string longUnc = @"\\server\share\" + new string('b', 240) + @"\report.xlsx";

            Assert.Equal(@"\\?\" + longDrive, FileWriteHelper.ToIoPath(longDrive));
            Assert.Equal(@"\\?\UNC\" + longUnc.Substring(2), FileWriteHelper.ToIoPath(longUnc));
        }

        [Fact]
        public void FileWriteHelper_SupportsLongPathsPastMaxPath()
        {
            string deepFolder = Path.Combine(_tempDir, new string('p', 90), new string('q', 90));
            string documentPath = Path.Combine(deepFolder, "ProjectAssembly.nwf");
            string longTemplate = "ClashDetectiveSettings_Высокая_критичность_Navisworks_28062022";

            bool resolved = ExportHelpers.TryResolveDocumentReportTarget(documentPath, longTemplate, out DocumentReportTarget target, out string error);
            Assert.True(resolved);
            Assert.Null(error);

            string xlsxPath = target.ExcelFilePath;
            Assert.True(xlsxPath.Length > 270, $"Expected path > 270 chars, got {xlsxPath.Length}");

            ExcelClashReportExporter exporter = new ExcelClashReportExporter();
            exporter.Export(CreateSampleTests(), xlsxPath);
            Assert.True(File.Exists(FileWriteHelper.ToIoPath(xlsxPath)));

            // Overwrite via File.Replace on long path as well.
            exporter.Export(CreateSampleTests(), xlsxPath);
            string ioXlsxPath = FileWriteHelper.ToIoPath(xlsxPath);
            Assert.False(FileWriteHelper.IsLocked(xlsxPath));
            using (File.Open(ioXlsxPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.True(FileWriteHelper.IsLocked(xlsxPath));
            }

            string work = Directory.CreateDirectory(Path.Combine(_tempDir, "long_work")).FullName;
            string workAssets = Directory.CreateDirectory(Path.Combine(work, "report_files")).FullName;
            string freshImg = Path.Combine(workAssets, "cd000001.jpg");
            File.WriteAllText(freshImg, "fresh image");
            string report = Path.Combine(work, "report.html");
            File.WriteAllText(report, "<img src=\"report_files/cd000001.jpg\">");

            string stem = "Check 1";
            string assetsFolderName = stem + ClashReportFileWriter.AssetsFolderSuffix;
            string htmlTarget = Path.Combine(target.HtmlDirectoryPath, stem + ".html");
            string htmlAssets = Path.Combine(target.HtmlDirectoryPath, assetsFolderName);
            Assert.True(htmlAssets.Length > 270);

            string staleDir = Path.Combine(htmlAssets, "stale");
            Directory.CreateDirectory(FileWriteHelper.ToIoPath(staleDir, forceExtended: true));
            string staleFile = Path.Combine(staleDir, "old.jpg");
            File.WriteAllText(FileWriteHelper.ToIoPath(staleFile, forceExtended: true), "stale");

            ClashReportFileWriter.WriteRelinkedReport(
                report,
                htmlTarget,
                work,
                new[] { freshImg },
                htmlAssets,
                assetsFolderName + "/");

            Assert.True(File.Exists(FileWriteHelper.ToIoPath(htmlTarget)));
            Assert.True(File.Exists(FileWriteHelper.ToIoPath(Path.Combine(htmlAssets, "cd000001.jpg"))));
            Assert.False(File.Exists(FileWriteHelper.ToIoPath(staleFile)));
        }

        [Fact]
        public void ClearDirectory_RemovesAllFilesAndSubdirectoriesAndKeepsRoot()
        {
            string reportDir = Directory.CreateDirectory(Path.Combine(_tempDir, "ReportDir")).FullName;
            File.WriteAllText(Path.Combine(reportDir, "Model Total ClashData.xlsx"), "excel");
            File.WriteAllText(Path.Combine(reportDir, "stray.txt"), "stray");
            string htmlDir = Directory.CreateDirectory(Path.Combine(reportDir, "Model HTML Reports")).FullName;
            File.WriteAllText(Path.Combine(htmlDir, "Check 1.html"), "html");
            string assetsDir = Directory.CreateDirectory(Path.Combine(htmlDir, "Check 1_files")).FullName;
            File.WriteAllText(Path.Combine(assetsDir, "cd000001.jpg"), "img");
            string xmlDir = Directory.CreateDirectory(Path.Combine(reportDir, "Model XML Reports")).FullName;
            File.WriteAllText(Path.Combine(xmlDir, "Old.xml"), "xml");

            IReadOnlyList<string> failed = DirectoryCleanupHelper.ClearDirectory(reportDir, TimeSpan.Zero);

            Assert.Empty(failed);
            Assert.True(Directory.Exists(reportDir));
            Assert.Empty(Directory.EnumerateFileSystemEntries(reportDir));
        }

        [Fact]
        public void ClearDirectory_MissingDirectory_DoesNothing()
        {
            string missingDir = Path.Combine(_tempDir, "DoesNotExist");

            IReadOnlyList<string> failed = DirectoryCleanupHelper.ClearDirectory(missingDir, TimeSpan.Zero);

            Assert.Empty(failed);
            Assert.False(Directory.Exists(missingDir));
        }

        [Fact]
        public void ClearDirectory_LockedFile_DeletesOtherFilesAndReportsLockedFile()
        {
            string reportDir = Directory.CreateDirectory(Path.Combine(_tempDir, "LockedCleanup")).FullName;
            string lockedFile = Path.Combine(reportDir, "locked.xlsx");
            string staleFile = Path.Combine(reportDir, "stale.html");
            string subDir = Directory.CreateDirectory(Path.Combine(reportDir, "sub")).FullName;
            string subFile = Path.Combine(subDir, "img.jpg");
            File.WriteAllText(lockedFile, "locked");
            File.WriteAllText(staleFile, "stale");
            File.WriteAllText(subFile, "img");

            IReadOnlyList<string> failed;
            using (File.Open(lockedFile, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                failed = DirectoryCleanupHelper.ClearDirectory(reportDir, TimeSpan.Zero);
            }

            Assert.False(File.Exists(staleFile));
            Assert.False(File.Exists(subFile));
            Assert.False(Directory.Exists(subDir));
            Assert.True(File.Exists(lockedFile));
            Assert.Contains(failed, path => string.Equals(path, lockedFile, StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void ClearDirectory_WaitsForTransientLockToRelease()
        {
            string reportDir = Directory.CreateDirectory(Path.Combine(_tempDir, "TransientLock")).FullName;
            string targetFile = Path.Combine(reportDir, "temp.xlsx");
            File.WriteAllText(targetFile, "temp");

            IReadOnlyList<string> failed;
            using (FileStream holder = File.Open(targetFile, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (new System.Threading.Timer(_ => holder.Dispose(), null, 200, System.Threading.Timeout.Infinite))
            {
                failed = DirectoryCleanupHelper.ClearDirectory(reportDir, TimeSpan.FromSeconds(30));
            }

            Assert.Empty(failed);
            Assert.False(File.Exists(targetFile));
        }

        [Fact]
        public void ClearDirectory_ReadOnlyFile_ClearsAttributeAndDeletesFile()
        {
            string reportDir = Directory.CreateDirectory(Path.Combine(_tempDir, "ReadOnlyCleanup")).FullName;
            string readOnlyFile = Path.Combine(reportDir, "readonly.xlsx");
            string normalFile = Path.Combine(reportDir, "normal.html");
            File.WriteAllText(readOnlyFile, "ro");
            File.WriteAllText(normalFile, "normal");
            File.SetAttributes(readOnlyFile, FileAttributes.ReadOnly);
            try
            {
                IReadOnlyList<string> failed = DirectoryCleanupHelper.ClearDirectory(reportDir, TimeSpan.Zero);

                Assert.Empty(failed);
                Assert.False(File.Exists(normalFile));
                Assert.False(File.Exists(readOnlyFile));
            }
            finally
            {
                if (File.Exists(readOnlyFile))
                {
                    File.SetAttributes(readOnlyFile, FileAttributes.Normal);
                }
            }
        }

        [Fact]
        public void ClearDirectory_FileOpenedWithShareDelete_RetriesWithoutLeavingDeletePending()
        {
            string reportDir = Directory.CreateDirectory(Path.Combine(_tempDir, "ShareDeleteCleanup")).FullName;
            string subDir = Directory.CreateDirectory(Path.Combine(reportDir, "sub")).FullName;
            string tempFile = Path.Combine(subDir, "temp.xlsx");
            File.WriteAllText(tempFile, "old");

            using (File.Open(tempFile, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                IReadOnlyList<string> failed = DirectoryCleanupHelper.ClearDirectory(reportDir, TimeSpan.Zero);

                Assert.Contains(failed, path => string.Equals(path, tempFile, StringComparison.OrdinalIgnoreCase));
                Assert.True(File.Exists(tempFile));

                FileWriteHelper.WriteAtomically(tempFile, stream =>
                {
                    byte[] bytes = System.Text.Encoding.UTF8.GetBytes("replaced");
                    stream.Write(bytes, 0, bytes.Length);
                });
                Assert.Equal("replaced", File.ReadAllText(tempFile));
            }

            IReadOnlyList<string> releasedFailed;
            using (FileStream holder = File.Open(tempFile, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            using (new System.Threading.Timer(_ => holder.Dispose(), null, 200, System.Threading.Timeout.Infinite))
            {
                releasedFailed = DirectoryCleanupHelper.ClearDirectory(reportDir, TimeSpan.FromSeconds(30));
            }

            Assert.Empty(releasedFailed);
            Assert.False(File.Exists(tempFile));
            Assert.False(Directory.Exists(subDir));
        }

        [Fact]
        public void ReportUnresolvedCleanupFailures_ReportsOnlyRemainingStaleEntries()
        {
            string reportDir = Directory.CreateDirectory(Path.Combine(_tempDir, "CleanupErrors")).FullName;
            string staleFile = Path.Combine(reportDir, "OldTest.html");
            string goneFile = Path.Combine(reportDir, "Gone.html");
            string excelFile = Path.Combine(reportDir, "Model Total ClashData.xlsx");
            string htmlDir = Directory.CreateDirectory(Path.Combine(reportDir, "Model HTML Reports")).FullName;
            string savedHtml = Path.Combine(htmlDir, "Saved.html");
            string failedHtml = Path.Combine(htmlDir, "Failed.html");
            string failedAssetsDir = Directory.CreateDirectory(Path.Combine(htmlDir, "Failed_files")).FullName;
            string failedImage = Path.Combine(failedAssetsDir, "img.jpg");

            File.WriteAllText(staleFile, "stale");
            File.WriteAllText(excelFile, "excel");
            File.WriteAllText(savedHtml, "saved");
            File.WriteAllText(failedHtml, "failed");
            File.WriteAllText(failedImage, "img");

            List<string> errors = new List<string>();
            ExportHelpers.ReportUnresolvedCleanupFailures(
                reportDir,
                excelFile,
                new[] { savedHtml, failedHtml },
                wasCanceled: false,
                new[] { staleFile, goneFile, excelFile, savedHtml, failedHtml, failedImage },
                new[] { savedHtml },
                errors);

            string error = Assert.Single(errors);
            Assert.Contains("OldTest.html", error);
            Assert.DoesNotContain("Gone.html", error);
            Assert.DoesNotContain("Model Total ClashData.xlsx", error);
            Assert.DoesNotContain("Saved.html", error);
            Assert.DoesNotContain("Failed.html", error);
            Assert.DoesNotContain("img.jpg", error);
        }

        [Fact]
        public void ClearDirectory_SupportsLongPathsPastMaxPath()
        {
            string reportDir = Directory.CreateDirectory(Path.Combine(_tempDir, "LongCleanup")).FullName;
            string deepDir = Path.Combine(reportDir, new string('a', 90), new string('b', 90), new string('c', 90));
            string deepFile = Path.Combine(deepDir, "report.html");
            Assert.True(deepFile.Length > 270, $"Expected path > 270 chars, got {deepFile.Length}");

            Directory.CreateDirectory(FileWriteHelper.ToIoPath(deepDir, forceExtended: true));
            File.WriteAllText(FileWriteHelper.ToIoPath(deepFile, forceExtended: true), "long");

            IReadOnlyList<string> failed = DirectoryCleanupHelper.ClearDirectory(reportDir, TimeSpan.Zero);

            Assert.Empty(failed);
            Assert.True(Directory.Exists(reportDir));
            Assert.Empty(Directory.EnumerateFileSystemEntries(FileWriteHelper.ToIoPath(reportDir, forceExtended: true)));
        }

        [Theory]
        [InlineData(@"C:\")]
        [InlineData(@"\\server\share")]
        public void ClearDirectory_RejectsRootDirectory(string rootPath)
        {
            Assert.Throws<ArgumentException>(() => DirectoryCleanupHelper.ClearDirectory(rootPath, TimeSpan.Zero));
        }

        [Theory]
        [InlineData(null, ExportHelpers.DefaultTemplateFolderName)]
        [InlineData("", ExportHelpers.DefaultTemplateFolderName)]
        [InlineData("   ", ExportHelpers.DefaultTemplateFolderName)]
        [InlineData("...", ExportHelpers.DefaultTemplateFolderName)]
        [InlineData("CON", "_CON")]
        [InlineData("Template.v1", "Template.v1")]
        [InlineData("ClashDetectiveSettings_Средняя_критичность_Navisworks_28062022", "Средняя критичность")]
        [InlineData("Настройки_критичность_1", "Настройки критичность")]
        [InlineData("ClashDetectiveSettings_Высокая_критичность_Navisworks_28062022 (1)", "Высокая критичность")]
        [InlineData("Высокая_критичность_28.06.2022", "Высокая критичность")]
        [InlineData("Высокая/критичность", "Высокая_критичность")]
        public void GetTemplateFolderName_NormalizesAndFallsBackToDefault(
            string templateName,
            string expectedFolderName)
        {
            Assert.Equal(expectedFolderName, ExportHelpers.GetTemplateFolderName(templateName));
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
                    totalCount: 3),
                new ClashReportTest(
                    "Empty",
                    50.0,
                    null,
                    totalCount: 0)
            };
        }
    }
}
