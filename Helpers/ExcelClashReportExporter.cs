using ClosedXML.Excel;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace ClashManager.Helpers
{
    // The fast, always-complete summary of the clash tests and per-file breakdowns.
    public sealed class ExcelClashReportExporter
    {
        public const string DefaultExtension = ".xlsx";
        private const string SummarySheetName = "Коллизии";
        internal const int MaxWorksheetNameLength = 31;

        private static readonly Regex InvalidSheetCharsPattern = new Regex(@"[\x00-\x1F\\/?*\[\]:]");
        private static readonly Regex EdgeTrimPattern = new Regex(@"^[\s']+|[\s']+$");
        private static readonly Regex NaturalDigitsPattern = new Regex(@"[0-9]+");
        private static readonly string[] SheetHeaders =
        {
            "Clash name",
            "Clash tolerance (mm)",
            "Collisions",
            "Last run date",
            "New",
            "Active",
            "Reviewed",
            "Approved",
            "Resolved"
        };

        public void Export(IReadOnlyList<ClashReportTest> tests, string filePath)
        {
            if (tests == null)
            {
                throw new ArgumentNullException(nameof(tests));
            }

            using (XLWorkbook workbook = new XLWorkbook())
            {
                HashSet<string> usedSheetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    SummarySheetName
                };

                if (ClashOverview.TryWrite(workbook, tests))
                {
                    usedSheetNames.Add(ClashOverview.SheetName);
                }

                BuildClashTableSheet(workbook, SummarySheetName, tests);

                foreach (FileSection section in BuildFileSections(tests))
                {
                    string sheetName = SanitizeWorksheetName(section.FileName, usedSheetNames);
                    BuildClashTableSheet(workbook, sheetName, section.Rows);
                }

                FileWriteHelper.WriteAtomically(filePath, output => workbook.SaveAs(output));
            }
        }

        private static void BuildClashTableSheet(XLWorkbook workbook, string sheetName, IEnumerable<ClashReportTest> rows)
        {
            IXLWorksheet worksheet = workbook.Worksheets.Add(sheetName);

            for (int idx = 0; idx < SheetHeaders.Length; idx++)
            {
                worksheet.Cell(1, idx + 1).Value = SheetHeaders[idx];
            }

            ExcelReportStyle.StyleHeaderRow(worksheet, 1, SheetHeaders.Length);
            worksheet.Range(1, 1, 1, SheetHeaders.Length).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);

            worksheet.Column(2).Width = 23;
            worksheet.Column(3).Width = 15;
            worksheet.Column(4).Width = 15;
            worksheet.Column(5).Width = 12;
            worksheet.Column(6).Width = 12;
            worksheet.Column(7).Width = 12;
            worksheet.Column(8).Width = 12;
            worksheet.Column(9).Width = 12;

            int maxNameLength = 0;
            int row = 2;
            foreach (ClashReportTest item in rows)
            {
                if (item == null)
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(item.Name) && item.Name.Length > maxNameLength)
                {
                    maxNameLength = item.Name.Length;
                }

                worksheet.Row(row).Height = 20;
                IXLRange rowRange = worksheet.Range(row, 1, row, SheetHeaders.Length);
                rowRange.Style.Fill.BackgroundColor = (row % 2 == 0) ? ExcelReportStyle.RowOddFill : ExcelReportStyle.RowEvenFill;
                rowRange.Style.Font.FontColor = ExcelReportStyle.TitleText;

                worksheet.Cell(row, 1).Value = item.Name;
                worksheet.Cell(row, 2).Value = double.IsNaN(item.ToleranceMm) || double.IsInfinity(item.ToleranceMm) ? 0d : item.ToleranceMm;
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

                worksheet.Cell(row, 5).Value = item.NewCount;
                worksheet.Cell(row, 6).Value = item.ActiveCount;
                worksheet.Cell(row, 7).Value = item.ReviewedCount;
                worksheet.Cell(row, 8).Value = item.ApprovedCount;
                worksheet.Cell(row, 9).Value = item.ResolvedCount;

                row++;
            }

            worksheet.Column(1).Width = Math.Min(65, Math.Max(30, maxNameLength + 4));

            int lastRow = row - 1;
            if (lastRow >= 2)
            {
                // Display whole millimeters while preserving the exact test tolerance.
                worksheet.Range(2, 2, lastRow, 2).Style.NumberFormat.Format = "0";
                worksheet.Range(2, 5, lastRow, SheetHeaders.Length).Style.NumberFormat.Format = "#,##0";
                worksheet.Range(2, 2, lastRow, SheetHeaders.Length).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
                worksheet.Range(2, 1, lastRow, SheetHeaders.Length).Style.Alignment.SetVertical(XLAlignmentVerticalValues.Center);
                worksheet.Range(1, 1, lastRow, SheetHeaders.Length).SetAutoFilter();
            }

            ExcelReportStyle.ApplyTableBorders(worksheet, 1, lastRow, SheetHeaders.Length);
            worksheet.SheetView.FreezeRows(1);
        }

        private static IReadOnlyList<FileSection> BuildFileSections(IReadOnlyList<ClashReportTest> tests)
        {
            Dictionary<string, FileSection> sectionsByFile = new Dictionary<string, FileSection>(StringComparer.OrdinalIgnoreCase);

            foreach (ClashReportTest test in tests)
            {
                if (test == null || test.Item1FileSummaries.Count == 0)
                {
                    continue;
                }

                var grouped = test.Item1FileSummaries
                    .Where(s => s != null)
                    .GroupBy(
                        s => string.IsNullOrWhiteSpace(s.FileName) ? ClashReportBuilder.UnknownFileName : s.FileName.Trim(),
                        StringComparer.OrdinalIgnoreCase);

                foreach (IGrouping<string, ClashReportFileSummary> group in grouped)
                {
                    int total = 0, newCount = 0, active = 0, reviewed = 0, approved = 0, resolved = 0;
                    Discipline discipline = Discipline.Undefined;
                    foreach (ClashReportFileSummary s in group)
                    {
                        total += s.TotalCount;
                        newCount += s.NewCount;
                        active += s.ActiveCount;
                        reviewed += s.ReviewedCount;
                        approved += s.ApprovedCount;
                        resolved += s.ResolvedCount;
                        if (discipline == Discipline.Undefined)
                        {
                            discipline = s.Discipline != Discipline.Undefined
                                ? s.Discipline
                                : ProjectStructureHelper.GetDisciplineFromFileName(group.Key);
                        }
                    }

                    if (total <= 0)
                    {
                        continue;
                    }

                    if (!sectionsByFile.TryGetValue(group.Key, out FileSection section))
                    {
                        section = new FileSection(group.Key, discipline);
                        sectionsByFile[group.Key] = section;
                    }
                    else if (section.Discipline == Discipline.Undefined && discipline != Discipline.Undefined)
                    {
                        section.Discipline = discipline;
                    }

                    section.Rows.Add(new ClashReportTest(
                        test.Name,
                        test.ToleranceMm,
                        test.LastRun,
                        total,
                        newCount,
                        active,
                        reviewed,
                        approved,
                        resolved));
                }
            }

            return sectionsByFile.Values
                .OrderBy(section => string.Equals(section.FileName, ClashReportBuilder.UnknownFileName, StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenBy(section => section.Discipline == Discipline.Undefined ? int.MaxValue : (int)section.Discipline)
                .ThenBy(section => NaturalDigitsPattern.Replace(section.FileName, m => m.Value.PadLeft(20, '0')), StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(section => section.FileName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(section => section.FileName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }


        // Reserve suffix space when Excel truncates different file names to the same title.
        private static string SanitizeWorksheetName(string name, ISet<string> usedNames)
        {
            string baseCandidate = EdgeTrimPattern.Replace(InvalidSheetCharsPattern.Replace(name, "_"), string.Empty);
            if (baseCandidate.Length == 0)
            {
                baseCandidate = ClashReportBuilder.UnknownFileName;
            }

            string truncatedBase = TruncateSheetName(baseCandidate, MaxWorksheetNameLength);
            if (usedNames.Add(truncatedBase))
            {
                return truncatedBase;
            }

            int suffixNumber = 2;
            while (true)
            {
                string suffix = $" ({suffixNumber})";
                string uniqueCandidate = TruncateSheetName(baseCandidate, MaxWorksheetNameLength - suffix.Length) + suffix;
                if (usedNames.Add(uniqueCandidate))
                {
                    return uniqueCandidate;
                }

                suffixNumber++;
            }
        }


        // Truncation can expose a trailing space or apostrophe.
        private static string TruncateSheetName(string value, int maxLength)
        {
            return value.Length <= maxLength ? value : EdgeTrimPattern.Replace(value.Substring(0, maxLength), string.Empty);
        }

        private sealed class FileSection
        {
            public FileSection(string fileName, Discipline discipline)
            {
                FileName = fileName;
                Discipline = discipline;
            }

            public string FileName { get; }
            public Discipline Discipline { get; set; }
            public List<ClashReportTest> Rows { get; } = new List<ClashReportTest>();
        }
    }
}
