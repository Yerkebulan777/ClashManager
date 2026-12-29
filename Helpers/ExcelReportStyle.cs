using ClosedXML.Excel;
using System;

namespace ClashManager.Helpers
{
    // Shared muted palette and border hierarchy for exported Excel clash reports.
    internal static class ExcelReportStyle
    {
        internal static readonly XLColor TitleText = XLColor.FromHtml("#1F2937");
        internal static readonly XLColor MutedText = XLColor.FromHtml("#5A6577");
        internal static readonly XLColor HeaderFill = XLColor.FromHtml("#E8EDF2");
        internal static readonly XLColor HeaderAccentBorder = XLColor.FromHtml("#334155");
        internal static readonly XLColor TableOuterBorder = XLColor.FromHtml("#8C99AA");
        internal static readonly XLColor TableInnerBorder = XLColor.FromHtml("#CBD5E1");
        internal static readonly XLColor RowOddFill = XLColor.White;
        internal static readonly XLColor RowEvenFill = XLColor.FromHtml("#F8FAFC");
        internal static readonly XLColor TotalCellFill = XLColor.FromHtml("#F1F4F8");
        internal static readonly XLColor DiagonalCellFill = XLColor.FromHtml("#E8EDF2");
        internal static readonly XLColor ValueCellFill = XLColor.FromHtml("#F7F6F2");
        internal static readonly XLColor MediumValueCellFill = XLColor.FromHtml("#EFE5D6");
        internal static readonly XLColor PeakCellFill = XLColor.FromHtml("#E4CEB0");
        internal static readonly XLColor PeakCellText = XLColor.FromHtml("#3D2B1F");


        // Size wrapped text columns with a slight buffer for proportional Cyrillic glyphs.
        internal static double FitTextColumnWidth(int maxLength, double minWidth, double maxWidth)
        {
            return Math.Min(maxWidth, Math.Max(minWidth, Math.Ceiling(maxLength * 1.15) + 4));
        }


        // Match wrapped row heights against the actual usable column width to avoid spurious double rows.
        internal static double EstimateRowHeight(string text, double columnWidth)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 20;
            }

            return 20 * Math.Max(1, Math.Ceiling((text.Length * 1.15) / Math.Max(1, columnWidth - 2)));
        }


        // Apply a light slate band so AutoFilter arrows stay readable without heavy dark blocks.
        internal static void StyleHeaderRow(IXLWorksheet sheet, int row, int lastCol, double height = 24)
        {
            IXLStyle style = sheet.Range(row, 1, row, lastCol).Style;
            style.Fill.BackgroundColor = HeaderFill;
            style.Font.FontColor = TitleText;
            style.Font.Bold = true;
            style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            style.Alignment.WrapText = true;
            sheet.Row(row).Height = height;
        }


        // Order matters: apply base grid borders before accented header and summary dividers.
        internal static void ApplyTableBorders(
            IXLWorksheet sheet,
            int headerRow,
            int lastRow,
            int lastCol,
            int? summaryDividerCol = null)
        {
            if (lastRow < headerRow || lastCol < 1)
            {
                return;
            }

            IXLBorder tableBorder = sheet.Range(headerRow, 1, lastRow, lastCol).Style.Border;
            tableBorder.InsideBorder = XLBorderStyleValues.Thin;
            tableBorder.InsideBorderColor = TableInnerBorder;
            tableBorder.OutsideBorder = XLBorderStyleValues.Thin;
            tableBorder.OutsideBorderColor = TableOuterBorder;

            IXLBorder headerBorder = sheet.Range(headerRow, 1, headerRow, lastCol).Style.Border;
            headerBorder.BottomBorder = XLBorderStyleValues.Medium;
            headerBorder.BottomBorderColor = HeaderAccentBorder;

            if (summaryDividerCol.HasValue && summaryDividerCol.Value < lastCol)
            {
                IXLBorder dividerBorder = sheet.Range(headerRow, summaryDividerCol.Value, lastRow, summaryDividerCol.Value).Style.Border;
                dividerBorder.RightBorder = XLBorderStyleValues.Thin;
                dividerBorder.RightBorderColor = TableOuterBorder;
            }
        }
    }
}
