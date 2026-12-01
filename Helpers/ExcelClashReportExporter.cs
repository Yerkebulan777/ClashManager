using ClosedXML.Excel;
using ClashManager.Models;
using System;

namespace ClashManager.Helpers
{
    public sealed class ExcelClashReportExporter : IClashReportExporter
    {
        public ClashExportFormat Format => ClashExportFormat.Excel;
        public string Filter => "Excel Workbook (*.xlsx)|*.xlsx";
        public string DefaultExtension => ".xlsx";

        public void Export(ClashReportData report, string filePath)
        {
            if (report == null)
            {
                throw new ArgumentNullException(nameof(report));
            }

            ClashReportFileWriter.EnsureDirectory(filePath);
            using (XLWorkbook workbook = BuildWorkbook(report))
            {
                workbook.SaveAs(filePath);
            }
        }

        public static XLWorkbook BuildWorkbook(ClashReportData report)
        {
            if (report == null)
            {
                throw new ArgumentNullException(nameof(report));
            }

            XLWorkbook workbook = new XLWorkbook();
            BuildSummarySheet(workbook, report);
            BuildDetailsSheet(workbook, report);
            return workbook;
        }

        private static void BuildSummarySheet(XLWorkbook workbook, ClashReportData report)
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
            foreach (ClashReportTest test in report.Tests)
            {
                worksheet.Cell(row, 1).Value = test.Name;
                worksheet.Cell(row, 2).Value = IsFinite(test.ToleranceMm) ? test.ToleranceMm : 0d;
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

                IXLRange dataRange = worksheet.Range(row, 2, row, headers.Length);
                dataRange.Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
                dataRange.Style.Alignment.SetVertical(XLAlignmentVerticalValues.Center);
                row++;
            }
        }

        private static void BuildDetailsSheet(XLWorkbook workbook, ClashReportData report)
        {
            string[] headers = new[]
            {
                "Test Name",
                "Clash Group",
                "Clash Name",
                "Status",
                $"Distance ({report.Units})",
                "Grid Location",
                "X",
                "Y",
                "Z",
                "Item 1 Name",
                "Item 1 GUID",
                "Item 1 Layer",
                "Item 1 File",
                "Item 2 Name",
                "Item 2 GUID",
                "Item 2 Layer",
                "Item 2 File",
                "Assigned To",
                "Approved By",
                "Approved Time",
                "Description"
            };

            IXLWorksheet worksheet = workbook.Worksheets.Add("Детали");
            for (int idx = 0; idx < headers.Length; idx++)
            {
                worksheet.Cell(1, idx + 1).Value = headers[idx];
            }

            IXLRange headerRange = worksheet.Range(1, 1, 1, headers.Length);
            headerRange.Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
            headerRange.Style.Alignment.SetVertical(XLAlignmentVerticalValues.Center);
            headerRange.Style.Font.Bold = true;

            int row = 2;
            foreach (ClashReportTest test in report.Tests)
            {
                foreach (ClashReportEntry entry in test.Entries)
                {
                    if (entry is ClashReportGroup group)
                    {
                        foreach (ClashReportResult child in group.Results)
                        {
                            WriteDetailRow(worksheet, row++, test.Name, child);
                        }
                    }
                    else if (entry is ClashReportResult result)
                    {
                        WriteDetailRow(worksheet, row++, test.Name, result);
                    }
                }
            }

            worksheet.Columns(1, headers.Length).AdjustToContents(1, Math.Max(row - 1, 1), 12, 48);
        }

        private static void WriteDetailRow(IXLWorksheet worksheet, int row, string testName, ClashReportResult result)
        {
            worksheet.Cell(row, 1).Value = testName;
            worksheet.Cell(row, 2).Value = result.ParentGroupName;
            worksheet.Cell(row, 3).Value = result.Name;
            worksheet.Cell(row, 4).Value = result.Status.ToString();
            worksheet.Cell(row, 5).Value = IsFinite(result.Distance) ? result.Distance : 0d;
            worksheet.Cell(row, 6).Value = result.GridLocation;

            if (result.Center.HasValue)
            {
                ClashPoint3D center = result.Center.Value;
                if (IsFinite(center.X))
                {
                    worksheet.Cell(row, 7).Value = center.X;
                }

                if (IsFinite(center.Y))
                {
                    worksheet.Cell(row, 8).Value = center.Y;
                }

                if (IsFinite(center.Z))
                {
                    worksheet.Cell(row, 9).Value = center.Z;
                }
            }

            worksheet.Cell(row, 10).Value = result.Item1.Name;
            worksheet.Cell(row, 11).Value = result.Item1.ElementId;
            worksheet.Cell(row, 12).Value = result.Item1.Layer;
            worksheet.Cell(row, 13).Value = result.Item1.SourceFile;

            worksheet.Cell(row, 14).Value = result.Item2.Name;
            worksheet.Cell(row, 15).Value = result.Item2.ElementId;
            worksheet.Cell(row, 16).Value = result.Item2.Layer;
            worksheet.Cell(row, 17).Value = result.Item2.SourceFile;

            worksheet.Cell(row, 18).Value = result.AssignedTo;
            worksheet.Cell(row, 19).Value = result.ApprovedBy;
            if (result.ApprovedTime is DateTime approvedTime)
            {
                worksheet.Cell(row, 20).Value = approvedTime;
                worksheet.Cell(row, 20).Style.DateFormat.Format = "yyyy-mm-dd hh:mm";
            }

            worksheet.Cell(row, 21).Value = result.Description;
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }
}
