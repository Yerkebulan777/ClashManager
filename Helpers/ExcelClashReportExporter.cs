using ClosedXML.Excel;
using ClashManager.Models;
using System;
using System.Collections.Generic;

namespace ClashManager.Helpers
{
    // The fast, always-complete summary of the clash tests.
    public sealed class ExcelClashReportExporter
    {
        public const string DefaultExtension = ".xlsx";

        public void Export(IReadOnlyList<ClashReportTest> tests, string filePath)
        {
            if (tests == null)
            {
                throw new ArgumentNullException(nameof(tests));
            }

            ClashReportFileWriter.EnsureDirectory(filePath);
            using (XLWorkbook workbook = BuildWorkbook(tests))
            {
                workbook.SaveAs(filePath);
            }
        }

        public static XLWorkbook BuildWorkbook(IReadOnlyList<ClashReportTest> tests)
        {
            if (tests == null)
            {
                throw new ArgumentNullException(nameof(tests));
            }

            XLWorkbook workbook = new XLWorkbook();
            BuildSummarySheet(workbook, tests);
            return workbook;
        }

        private static void BuildSummarySheet(XLWorkbook workbook, IReadOnlyList<ClashReportTest> tests)
        {
            string[] headers = new[]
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

            IXLWorksheet worksheet = workbook.Worksheets.Add("Коллизии");

            for (int idx = 0; idx < headers.Length; idx++)
            {
                worksheet.Cell(1, idx + 1).Value = headers[idx];
            }

            IXLRange headerRange = worksheet.Range(1, 1, 1, headers.Length);
            headerRange.Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
            headerRange.Style.Alignment.SetVertical(XLAlignmentVerticalValues.Center);
            headerRange.Style.Font.Bold = true;

            worksheet.Column(1).Width = 30;
            worksheet.Column(2).Width = 23;
            worksheet.Column(3).Width = 15;
            worksheet.Column(4).Width = 15;
            worksheet.Column(5).Width = 12;
            worksheet.Column(6).Width = 12;
            worksheet.Column(7).Width = 12;
            worksheet.Column(8).Width = 12;
            worksheet.Column(9).Width = 12;

            int row = 2;
            foreach (ClashReportTest test in tests)
            {
                worksheet.Cell(row, 1).Value = test.Name;
                worksheet.Cell(row, 2).Value = double.IsNaN(test.ToleranceMm) || double.IsInfinity(test.ToleranceMm) ? 0d : test.ToleranceMm;
                worksheet.Cell(row, 3).Value = test.TotalCount;
                if (test.LastRun is DateTime lastRun)
                {
                    worksheet.Cell(row, 4).Value = lastRun.Date;
                    worksheet.Cell(row, 4).Style.DateFormat.Format = "yyyy-mm-dd";
                }

                worksheet.Cell(row, 5).Value = test.NewCount;
                worksheet.Cell(row, 6).Value = test.ActiveCount;
                worksheet.Cell(row, 7).Value = test.ReviewedCount;
                worksheet.Cell(row, 8).Value = test.ApprovedCount;
                worksheet.Cell(row, 9).Value = test.ResolvedCount;

                row++;
            }

            if (row > 2)
            {
                IXLRange dataRange = worksheet.Range(2, 2, row - 1, headers.Length);
                dataRange.Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
                dataRange.Style.Alignment.SetVertical(XLAlignmentVerticalValues.Center);
            }
        }
    }
}
