using Autodesk.Navisworks.Api;
using ClosedXML.Excel;
using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.IO;
using System.Windows.Forms;


namespace ClashManager.Helpers
{
    internal static class ExportHelpers
    {
        public static void ExportToExcel(Document doc, out string output)
        {
            string[] headers = new[] { "Clash name", "Clash tolerance (mm)", "Collisions", "Last run date" };

            string title = Path.GetFileNameWithoutExtension(doc.CurrentFileName);
            if (string.IsNullOrEmpty(title))
            {
                title = "ClashManager";
            }

            try
            {
                output = "Экспорт отменён.";

                using (XLWorkbook workbook = new XLWorkbook())
                {
                    IXLWorksheet worksheet = workbook.Worksheets.Add("Коллизии");

                    // Сell formatting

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

                    int row = 2;
                    foreach (ClashTestModel model in ClashDetectHelpers.GetClashTestModelCollection(doc))
                    {
                        worksheet.Cell(row, 1).Value = model.DisplayName;
                        worksheet.Cell(row, 2).Value = model.ToleranceMm;
                        worksheet.Cell(row, 3).Value = model.ResultCount;
                        if (model.LastRun is DateTime lastRun)
                        {
                            worksheet.Cell(row, 4).Value = lastRun.Date;
                            worksheet.Cell(row, 4).Style.DateFormat.Format = "yyyy-mm-dd";
                        }

                        IXLRange dataRange = worksheet.Range(row, 2, row, headers.Length);
                        dataRange.Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
                        dataRange.Style.Alignment.SetVertical(XLAlignmentVerticalValues.Center);
                        row++;
                    }

                    using (SaveFileDialog saveClashData = new SaveFileDialog
                    {
                        Title = "Save ClashData to...",
                        Filter = "Excel Workbook | *.xlsx",
                        FileName = $"{title} Total ClashData"
                    })
                    {
                        if (saveClashData.ShowDialog(Autodesk.Navisworks.Api.Application.Gui.MainWindow) == DialogResult.OK)
                        {
                            workbook.SaveAs(saveClashData.FileName);
                            LogManager.Info(nameof(ExportHelpers), $"Exported clash data to '{saveClashData.FileName}'.");
                            output = $"Successfully saved: {title}";
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LogManager.Error(nameof(ExportHelpers), $"Failed to export clash data for '{title}'.", ex);
                output = $"Error occurred: {ex.Message}";
            }
        }

    }
}
