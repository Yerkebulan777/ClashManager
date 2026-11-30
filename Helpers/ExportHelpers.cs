using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClosedXML.Excel;
using ClashManager.Models;
using System;
using System.IO;
using System.Windows.Forms;


namespace ClashManager.Helpers
{
    internal static class ExportHelpers
    {
        private static readonly object syncObject = new object();


        public static void ExportToExcel(Document doc, out string output)
        {
            string[] headers = new[] { "Clash name", "Clash tolerance", "Сollisions", "Last run date" };

            string title = Path.GetFileNameWithoutExtension(doc.CurrentFileName);

            try
            {
                output = "Starting Excel export...";

                using (XLWorkbook workbook = new XLWorkbook())
                {
                    IXLWorksheet worksheet = workbook.Worksheets.Add(title);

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
                    worksheet.Column(2).Width = 15;
                    worksheet.Column(3).Width = 15;
                    worksheet.Column(4).Width = 15;

                    DocumentClash documentClash = doc.GetClash();
                    DocumentClashTests clashTestData = documentClash.TestsData;
                    SavedItemCollection collection = clashTestData.Tests;

                    for (int idx = 0; idx < collection.Count; idx++)
                    {
                        lock (syncObject)
                        {
                            int rangeNumber = idx + 2;

                            SavedItem savedItem = collection[idx];

                            if (savedItem is ClashTest clashTest)
                            {
                                ClashTestModel model = new ClashTestModel(clashTest);

                                worksheet.Cell(rangeNumber, 1).Value = model.DisplayName;
                                worksheet.Cell(rangeNumber, 2).Value = model.Tolerance;
                                worksheet.Cell(rangeNumber, 3).Value = model.Lenght;
                                worksheet.Cell(rangeNumber, 4).Value = model.Date;

                                IXLRange dataRange = worksheet.Range(rangeNumber, 2, rangeNumber, headers.Length);
                                _ = dataRange.Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
                                _ = dataRange.Style.Alignment.SetVertical(XLAlignmentVerticalValues.Center);

                            }

                            // Keep the ClashTest object alive
                            GC.KeepAlive(savedItem);
                        }
                    }

                    SaveFileDialog saveClashData = new SaveFileDialog
                    {
                        Title = "Save ClashData to...",
                        Filter = "Excel Workbook | *.xlsx",
                        FileName = $" {title} Total ClashData"
                    };

                    if (saveClashData.ShowDialog() == DialogResult.OK)
                    {
                        workbook.SaveAs(saveClashData.FileName);
                        output = $"Successfully saved: {title}";
                    }
                }
            }
            catch (Exception ex)
            {
                output = $"Error occurred: {ex.Message}";
            }
        }

    }
}