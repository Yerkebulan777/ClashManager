using Autodesk.Navisworks.Api;
using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace ClashManager.Helpers
{
    public static class ExportHelpers
    {
        private static readonly IClashReportExporter[] Exporters = new IClashReportExporter[]
        {
            new HtmlClashReportExporter(),
            new XmlClashReportExporter(),
            new ExcelClashReportExporter()
        };

        public static IClashReportExporter GetExporter(ClashExportFormat format)
        {
            IClashReportExporter exporter = Exporters.FirstOrDefault(item => item.Format == format);
            if (exporter == null)
            {
                throw new ArgumentOutOfRangeException(nameof(format), format, "Неподдерживаемый формат экспорта.");
            }

            return exporter;
        }

        public static IClashReportExporter ResolveExporter(string filePath, int filterIndex = 1)
        {
            string extension = Path.GetExtension(filePath);
            if (!string.IsNullOrEmpty(extension))
            {
                if (string.Equals(extension, ".html", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(extension, ".htm", StringComparison.OrdinalIgnoreCase))
                {
                    return GetExporter(ClashExportFormat.Html);
                }

                if (string.Equals(extension, ".xml", StringComparison.OrdinalIgnoreCase))
                {
                    return GetExporter(ClashExportFormat.Xml);
                }

                if (string.Equals(extension, ".xlsx", StringComparison.OrdinalIgnoreCase))
                {
                    return GetExporter(ClashExportFormat.Excel);
                }
            }

            int zeroBasedIndex = filterIndex - 1;
            if (zeroBasedIndex >= 0 && zeroBasedIndex < Exporters.Length)
            {
                return Exporters[zeroBasedIndex];
            }

            return GetExporter(ClashExportFormat.Html);
        }

        public static void ExportReport(ClashReportData report, ClashExportFormat format, string filePath)
        {
            if (report == null)
            {
                throw new ArgumentNullException(nameof(report));
            }

            GetExporter(format).Export(report, filePath);
        }

        public static void ExportWithDialog(Document doc, out string output)
        {
            if (doc == null)
            {
                output = "Нет активного документа Navisworks.";
                return;
            }

            string title = Path.GetFileNameWithoutExtension(doc.CurrentFileName);
            if (string.IsNullOrWhiteSpace(title))
            {
                title = "ClashManager";
            }

            try
            {
                output = "Экспорт отменён.";

                using (SaveFileDialog saveClashData = new SaveFileDialog
                {
                    Title = "Сохранить отчёт о коллизиях...",
                    Filter = string.Join("|", Exporters.Select(exporter => exporter.Filter)),
                    FilterIndex = 1,
                    DefaultExt = Exporters[0].DefaultExtension.TrimStart('.'),
                    AddExtension = true,
                    FileName = $"{title} Total ClashData"
                })
                {
                    if (saveClashData.ShowDialog(Autodesk.Navisworks.Api.Application.Gui.MainWindow) == DialogResult.OK)
                    {
                        ClashReportData report = ClashReportBuilder.Build(doc);
                        IClashReportExporter exporter = ResolveExporter(saveClashData.FileName, saveClashData.FilterIndex);
                        exporter.Export(report, saveClashData.FileName);
                        LogManager.Info(nameof(ExportHelpers), $"Exported {exporter.Format} clash report to '{saveClashData.FileName}'.");
                        output = $"Successfully saved ({exporter.Format}): {saveClashData.FileName}";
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
