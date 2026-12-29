using ClosedXML.Excel;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace ClashManager.Helpers
{
    // Exports clash tests to Excel, adding overview and both-side file breakdown sheets when clash pairs exist.
    public sealed class ExcelClashReportExporter
    {
        public const string DefaultExtension = ".xlsx";
        internal const string TestsSheetName = "Проверки";
        internal const string FilesSheetName = "По файлам";

        private static readonly Regex NaturalDigitsPattern = new Regex(@"[0-9]+");
        private static readonly string[] TestHeaders =
        {
            "Проверка",
            "Допуск (мм)",
            "Коллизий",
            "Дата"
        };
        private static readonly string[] FileHeaders =
        {
            "Файл",
            "Код",
            "Проверка",
            "Допуск (мм)",
            "Коллизий"
        };


        public void Export(IReadOnlyList<ClashReportTest> tests, string filePath)
        {
            if (tests == null)
            {
                throw new ArgumentNullException(nameof(tests));
            }

            using (XLWorkbook workbook = new XLWorkbook())
            {
                ClashOverview.TryWrite(workbook, tests);
                BuildTestsSheet(workbook, tests);

                IReadOnlyList<FileTestRow> fileRows = BuildFileTestRows(tests);
                if (fileRows.Count > 0)
                {
                    BuildFilesSheet(workbook, fileRows);
                }

                FileWriteHelper.WriteAtomically(filePath, output => workbook.SaveAs(output));
            }
        }


        // Build the tests summary sheet with tolerance, total clash count, and last run date.
        private static void BuildTestsSheet(XLWorkbook workbook, IEnumerable<ClashReportTest> tests)
        {
            IXLWorksheet worksheet = workbook.Worksheets.Add(TestsSheetName);
            WriteHeaderRow(worksheet, TestHeaders);
            worksheet.Cell(1, 1).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Left);
            worksheet.Range(1, 2, 1, TestHeaders.Length).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);

            List<ClashReportTest> rows = tests.Where(item => item != null).ToList();
            int maxNameLength = rows.Count == 0 ? 0 : rows.Max(item => item.Name.Length);
            double nameColWidth = ExcelReportStyle.FitTextColumnWidth(maxNameLength, 30, 70);
            worksheet.Column(1).Width = nameColWidth;
            worksheet.Column(2).Width = 16;
            worksheet.Column(3).Width = 15;
            worksheet.Column(4).Width = 15;

            int row = 2;
            foreach (ClashReportTest item in rows)
            {
                worksheet.Row(row).Height = ExcelReportStyle.EstimateRowHeight(item.Name, nameColWidth);
                IXLRange rowRange = worksheet.Range(row, 1, row, TestHeaders.Length);
                rowRange.Style.Fill.BackgroundColor = (row % 2 == 0) ? ExcelReportStyle.RowOddFill : ExcelReportStyle.RowEvenFill;
                rowRange.Style.Font.FontColor = ExcelReportStyle.TitleText;

                IXLCell nameCell = worksheet.Cell(row, 1);
                nameCell.Value = item.Name;
                nameCell.Style.Alignment.WrapText = true;
                worksheet.Cell(row, 2).Value = NormalizeTolerance(item.ToleranceMm);

                IXLCell totalCell = worksheet.Cell(row, 3);
                if (item.HasEmptySelection)
                {
                    totalCell.Value = "Пустой набор";
                    totalCell.Style.Font.FontColor = ExcelReportStyle.MutedText;
                    totalCell.Style.Font.Italic = true;
                }
                else
                {
                    totalCell.Value = item.TotalCount;
                    totalCell.Style.NumberFormat.Format = "#,##0";
                    totalCell.Style.Font.Bold = true;
                    totalCell.Style.Fill.BackgroundColor = ExcelReportStyle.TotalCellFill;
                }

                if (item.LastRun is DateTime lastRun)
                {
                    worksheet.Cell(row, 4).Value = lastRun.Date;
                    worksheet.Cell(row, 4).Style.DateFormat.Format = "yyyy-mm-dd";
                }

                row++;
            }

            int lastRow = row - 1;
            if (lastRow >= 2)
            {
                worksheet.Range(2, 1, lastRow, 1).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Left);
                worksheet.Range(2, 2, lastRow, TestHeaders.Length).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
            }

            FinalizeTableSheet(worksheet, lastRow, TestHeaders.Length, toleranceColumn: 2);
        }


        // Build the filterable per-file breakdown sheet counting both sides of each clash pair.
        private static void BuildFilesSheet(XLWorkbook workbook, IReadOnlyList<FileTestRow> rows)
        {
            IXLWorksheet worksheet = workbook.Worksheets.Add(FilesSheetName);
            WriteHeaderRow(worksheet, FileHeaders);
            worksheet.Cell(1, 1).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Left);
            worksheet.Cell(1, 2).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
            worksheet.Cell(1, 3).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Left);
            worksheet.Range(1, 4, 1, 5).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);

            double fileColWidth = ExcelReportStyle.FitTextColumnWidth(rows.Max(r => r.FileName.Length), 30, 70);
            double testColWidth = ExcelReportStyle.FitTextColumnWidth(rows.Max(r => r.TestName.Length), 30, 65);
            worksheet.Column(1).Width = fileColWidth;
            worksheet.Column(2).Width = 12;
            worksheet.Column(3).Width = testColWidth;
            worksheet.Column(4).Width = 16;
            worksheet.Column(5).Width = 15;

            int row = 2;
            foreach (FileTestRow item in rows)
            {
                worksheet.Row(row).Height = Math.Max(
                    ExcelReportStyle.EstimateRowHeight(item.FileName, fileColWidth),
                    ExcelReportStyle.EstimateRowHeight(item.TestName, testColWidth));

                IXLRange rowRange = worksheet.Range(row, 1, row, 4);
                rowRange.Style.Fill.BackgroundColor = (row % 2 == 0) ? ExcelReportStyle.RowOddFill : ExcelReportStyle.RowEvenFill;
                worksheet.Range(row, 1, row, FileHeaders.Length).Style.Font.FontColor = ExcelReportStyle.TitleText;

                IXLCell fileCell = worksheet.Cell(row, 1);
                fileCell.Value = item.FileName;
                fileCell.Style.Alignment.WrapText = true;

                IXLCell codeCell = worksheet.Cell(row, 2);
                codeCell.Value = DisciplineNames.GetCode(item.Discipline);
                codeCell.Style.Font.FontColor = ExcelReportStyle.MutedText;

                IXLCell testCell = worksheet.Cell(row, 3);
                testCell.Value = item.TestName;
                testCell.Style.Alignment.WrapText = true;

                worksheet.Cell(row, 4).Value = NormalizeTolerance(item.ToleranceMm);

                IXLCell countCell = worksheet.Cell(row, 5);
                countCell.Value = item.ClashCount;
                countCell.Style.NumberFormat.Format = "#,##0";
                countCell.Style.Font.Bold = true;
                countCell.Style.Fill.BackgroundColor = ExcelReportStyle.TotalCellFill;

                row++;
            }

            int lastRow = row - 1;
            if (lastRow >= 2)
            {
                worksheet.Range(2, 1, lastRow, 1).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Left);
                worksheet.Range(2, 2, lastRow, 2).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
                worksheet.Range(2, 3, lastRow, 3).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Left);
                worksheet.Range(2, 4, lastRow, 5).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
            }

            FinalizeTableSheet(worksheet, lastRow, FileHeaders.Length, toleranceColumn: 4);
        }


        // Populate row 1 with column headers and apply the shared header styling.
        private static void WriteHeaderRow(IXLWorksheet worksheet, string[] headers)
        {
            for (int idx = 0; idx < headers.Length; idx++)
            {
                worksheet.Cell(1, idx + 1).Value = headers[idx];
            }

            ExcelReportStyle.StyleHeaderRow(worksheet, 1, headers.Length);
        }


        // Apply shared number formatting, vertical centering, autofilter, borders, and frozen header row.
        private static void FinalizeTableSheet(IXLWorksheet worksheet, int lastRow, int columnCount, int toleranceColumn)
        {
            if (lastRow >= 2)
            {
                // Display whole millimeters while preserving the exact test tolerance.
                worksheet.Range(2, toleranceColumn, lastRow, toleranceColumn).Style.NumberFormat.Format = "0";
                worksheet.Range(2, 1, lastRow, columnCount).Style.Alignment.SetVertical(XLAlignmentVerticalValues.Center);
                worksheet.Range(1, 1, lastRow, columnCount).SetAutoFilter();
            }

            ExcelReportStyle.ApplyTableBorders(worksheet, 1, lastRow, columnCount);
            worksheet.SheetView.FreezeRows(1);
        }


        // Count both sides of each clash pair so per-file totals match the overview sheet exactly.
        private static IReadOnlyList<FileTestRow> BuildFileTestRows(IReadOnlyList<ClashReportTest> tests)
        {
            List<FileTestRow> rows = new List<FileTestRow>();
            // Preserve the first-seen file name casing across all tests to match the overview dictionary.
            var canonicalNames = new Dictionary<ClashOverview.ClashFileParticipant, string>();
            var naturalSortKeys = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (ClashReportTest test in tests)
            {
                if (test == null || test.FilePairs.Count == 0)
                {
                    continue;
                }

                var countsByFile = new Dictionary<ClashOverview.ClashFileParticipant, int>();

                foreach (var pair in ClashOverview.EnumerateNormalizedPairs(test))
                {
                    RegisterCanonicalName(canonicalNames, pair.First);
                    AddCount(countsByFile, pair.First, pair.Count);
                    if (pair.First != pair.Second)
                    {
                        RegisterCanonicalName(canonicalNames, pair.Second);
                        AddCount(countsByFile, pair.Second, pair.Count);
                    }
                }

                foreach (var entry in countsByFile)
                {
                    if (entry.Value > 0)
                    {
                        rows.Add(new FileTestRow(canonicalNames[entry.Key], entry.Key.Discipline, test.Name, test.ToleranceMm, entry.Value));
                    }
                }
            }

            return rows
                .OrderBy(row => string.Equals(row.FileName, ClashReportBuilder.UnknownFileName, StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenBy(row => row.Discipline == Discipline.Undefined ? 1 : 0)
                .ThenBy(row => DisciplineNames.GetCode(row.Discipline), StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(row => GetNaturalSortKey(naturalSortKeys, row.FileName), StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(row => row.FileName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(row => row.FileName, StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(row => row.ClashCount)
                .ThenBy(row => row.TestName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }


        // Compute padded natural sort keys once per unique file name rather than per (file, test) row.
        private static string GetNaturalSortKey(Dictionary<string, string> cache, string fileName)
        {
            if (!cache.TryGetValue(fileName, out string key))
            {
                key = NaturalDigitsPattern.Replace(fileName, m => m.Value.PadLeft(20, '0'));
                cache.Add(fileName, key);
            }

            return key;
        }


        // Keep the first-seen spelling of each case-insensitive participant key across tests.
        private static void RegisterCanonicalName(
            Dictionary<ClashOverview.ClashFileParticipant, string> canonicalNames,
            ClashOverview.ClashFileParticipant participant)
        {
            if (!canonicalNames.ContainsKey(participant))
            {
                canonicalNames[participant] = participant.FileName;
            }
        }


        // Accumulate clash counts for a participant within a single test.
        private static void AddCount(
            Dictionary<ClashOverview.ClashFileParticipant, int> countsByFile,
            ClashOverview.ClashFileParticipant key,
            int delta)
        {
            countsByFile.TryGetValue(key, out int previous);
            countsByFile[key] = previous + delta;
        }


        // Replace NaN or infinite tolerances so Excel receives a valid numeric cell value.
        private static double NormalizeTolerance(double toleranceMm)
        {
            return double.IsNaN(toleranceMm) || double.IsInfinity(toleranceMm) ? 0d : toleranceMm;
        }


        private sealed class FileTestRow
        {
            public FileTestRow(string fileName, Discipline discipline, string testName, double toleranceMm, int clashCount)
            {
                FileName = fileName;
                Discipline = discipline;
                TestName = testName;
                ToleranceMm = toleranceMm;
                ClashCount = clashCount;
            }

            public string FileName { get; }
            public Discipline Discipline { get; }
            public string TestName { get; }
            public double ToleranceMm { get; }
            public int ClashCount { get; }
        }
    }
}
