using ClashManager.Models;
using ClosedXML.Excel;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ClashManager.Helpers
{
    // The same columns show counterpart disciplines for both levels of detail.
    internal static class ClashOverview
    {
        internal const string SheetName = "Сводка";


        // Each result contributes once per distinct participant at each level.
        internal static bool TryWrite(XLWorkbook book, IReadOnlyList<ClashReportTest> tests)
        {
            var sections = new Dictionary<Discipline, Counts>();
            var files = new Dictionary<(Discipline Section, string Name), Counts>(new FileComparer());
            long total = 0;
            foreach (var test in tests.Where(t => t != null))
            {
                total += test.TotalCount;
                foreach (var pair in test.FilePairs)
                {
                    var a = pair.Key.First;
                    var b = pair.Key.Second;
                    Add(sections, a.Discipline, b.Discipline, pair.Value);
                    Add(files, (a.Discipline, a.FileName), b.Discipline, pair.Value);
                    if (a.Discipline != b.Discipline)
                    {
                        Add(sections, b.Discipline, a.Discipline, pair.Value);
                    }

                    if (a.Discipline != b.Discipline || !StringComparer.OrdinalIgnoreCase.Equals(a.FileName, b.FileName))
                    {
                        Add(files, (b.Discipline, b.FileName), a.Discipline, pair.Value);
                    }
                }
            }

            if (files.Count == 0)
            {
                return false;
            }

            var sheet = book.Worksheets.Add(SheetName);
            sheet.ShowGridLines = false;
            sheet.Column(1).Width = Math.Min(75, Math.Max(36, files.Keys.Max(f => f.Name.Length) + 6));
            sheet.Column(2).Width = 15;
            sheet.Column(3).Width = 13;
            var columns = sections.Keys.OrderBy(d => d == Discipline.Undefined).ThenBy(Code).ToArray();
            // With one discipline the partner column would repeat every total.
            var partners = columns.Length == 1 ? Array.Empty<Discipline>() : columns;
            int end = 3 + partners.Length;
            if (partners.Length > 0)
            {
                sheet.Columns(4, end).Width = 11;
            }
            var titleRange = sheet.Range(1, 1, 1, end);
            titleRange.Merge().FirstCell().Value =
                $"Всего коллизий — {total:N0}  ·  Все статусы";
            titleRange.Style.Font.FontSize = 14;
            titleRange.Style.Font.Bold = true;
            titleRange.Style.Font.FontColor = ExcelReportStyle.TitleText;
            titleRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            titleRange.Style.Border.BottomBorder = XLBorderStyleValues.Medium;
            titleRange.Style.Border.BottomBorderColor = ExcelReportStyle.HeaderAccentBorder;
            sheet.Row(1).Height = 30;

            var subtitleRange = sheet.Range(2, 1, 2, end);
            subtitleRange.Merge().FirstCell().Value =
                "Каждая пара показана один раз. В «Всего» учтены обе стороны.";
            subtitleRange.Style.Font.FontSize = 9.5;
            subtitleRange.Style.Font.FontColor = ExcelReportStyle.MutedText;
            sheet.Cell(2, 1).Style.Alignment.WrapText = true;
            sheet.Row(2).Height = 32;

            int row = 3;
            int sectionHeaderRow = row;
            WriteHeader(sheet, row++, "Раздел", partners);
            for (int i = 0; i < columns.Length; i++)
            {
                var section = columns[i];
                WriteRow(sheet, row++, DisciplineNames.GetDisplayName(section), section, sections[section], partners, isEvenRow: i % 2 == 1, firstPartner: i);
            }

            ExcelReportStyle.ApplyTableBorders(sheet, sectionHeaderRow, row - 1, end, summaryDividerCol: 3);

            sheet.Row(row).Height = 12;
            int filterRow = ++row;
            WriteHeader(sheet, row++, "Файл", partners);
            int fileIndex = 0;
            foreach (var file in files.OrderByDescending(f => f.Value.Total).ThenBy(f => f.Key.Name))
            {
                WriteRow(sheet, row++, file.Key.Name, file.Key.Section, file.Value, partners, isEvenRow: fileIndex++ % 2 == 1, firstPartner: 0);
            }

            ExcelReportStyle.ApplyTableBorders(sheet, filterRow, row - 1, end, summaryDividerCol: 3);

            sheet.Range(2, 1, row - 1, end).Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            sheet.Range(3, 2, row - 1, end).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            sheet.Range(filterRow, 1, row - 1, end).SetAutoFilter();
            sheet.SheetView.FreezeRows(2);
            return true;
        }


        // Compare names without allocating uppercase copies for every pair.
        private sealed class FileComparer : IEqualityComparer<(Discipline Section, string Name)>
        {
            public bool Equals((Discipline Section, string Name) x, (Discipline Section, string Name) y)
                => x.Section == y.Section && StringComparer.OrdinalIgnoreCase.Equals(x.Name, y.Name);


            public int GetHashCode((Discipline Section, string Name) file)
                => (int)file.Section ^ StringComparer.OrdinalIgnoreCase.GetHashCode(file.Name);
        }


        private sealed class Counts
        {
            public int Total;
            public readonly Dictionary<Discipline, int> ByPartner = new Dictionary<Discipline, int>();
        }


        // Accumulate across tests, including reversed pairs.
        private static void Add<T>(Dictionary<T, Counts> rows, T key, Discipline partner, int count)
        {
            if (!rows.TryGetValue(key, out Counts row))
            {
                rows[key] = row = new Counts();
            }

            row.Total += count;
            row.ByPartner.TryGetValue(partner, out int previous);
            row.ByPartner[partner] = previous + count;
        }


        // Keep the partner columns aligned across the two tables.
        private static void WriteHeader(IXLWorksheet sheet, int row, string title, Discipline[] columns)
        {
            sheet.Cell(row, 1).Value = title;
            sheet.Cell(row, 2).Value = "Код";
            sheet.Cell(row, 3).Value = "Всего";
            for (int i = 0; i < columns.Length; i++)
            {
                sheet.Cell(row, 4 + i).Value = "с " + Code(columns[i]);
            }

            ExcelReportStyle.StyleHeaderRow(sheet, row, 3 + columns.Length);
        }


        // Separate totals from the partner counts.
        private static void WriteRow(
            IXLWorksheet sheet,
            int row,
            string name,
            Discipline discipline,
            Counts counts,
            Discipline[] columns,
            bool isEvenRow,
            int firstPartner = 0)
        {
            int endCol = 3 + columns.Length;
            sheet.Range(row, 1, row, endCol).Style.Font.FontColor = ExcelReportStyle.TitleText;

            sheet.Cell(row, 1).Value = name;
            sheet.Cell(row, 1).Style.Alignment.WrapText = true;
            sheet.Row(row).Height = 20 * Math.Max(1, Math.Ceiling(name.Length * 1.25 / sheet.Column(1).Width));
            sheet.Cell(row, 2).Value = Code(discipline);
            sheet.Cell(row, 2).Style.Font.FontColor = ExcelReportStyle.MutedText;
            sheet.Range(row, 1, row, 2).Style.Fill.BackgroundColor = isEvenRow ? ExcelReportStyle.RowEvenFill : ExcelReportStyle.RowOddFill;

            var totalCell = sheet.Cell(row, 3);
            totalCell.Value = counts.Total;
            totalCell.Style.NumberFormat.Format = "#,##0";
            totalCell.Style.Font.Bold = true;
            totalCell.Style.Fill.BackgroundColor = ExcelReportStyle.TotalCellFill;

            if (columns.Length == 0)
            {
                return;
            }

            if (firstPartner > 0)
            {
                sheet.Range(row, 4, row, 4 + firstPartner - 1).Style.Fill.BackgroundColor = ExcelReportStyle.MirrorCellFill;
            }

            // Skip the mirrored half only for sections. File rows retain all partners.
            if (firstPartner >= columns.Length)
            {
                return;
            }

            var partnerCells = sheet.Range(row, 4 + firstPartner, row, endCol);
            partnerCells.Style.Fill.BackgroundColor = ExcelReportStyle.RowOddFill;
            int largest = counts.ByPartner.Values.Max();
            for (int i = firstPartner; i < columns.Length; i++)
            {
                if (counts.ByPartner.TryGetValue(columns[i], out int count))
                {
                    var cell = sheet.Cell(row, 4 + i);
                    cell.Value = count;
                    cell.Style.NumberFormat.Format = "#,##0";
                    if (count == largest)
                    {
                        cell.Style.Fill.BackgroundColor = ExcelReportStyle.PeakCellFill;
                        cell.Style.Font.FontColor = ExcelReportStyle.PeakCellText;
                        cell.Style.Font.Bold = true;
                    }
                    else
                    {
                        cell.Style.Fill.BackgroundColor = ExcelReportStyle.ValueCellFill;
                    }
                }
            }
        }


        // Short labels keep all disciplines visible together.
        private static string Code(Discipline discipline)
        {
            switch (discipline)
            {
                case Discipline.Architecture: return "АР";
                case Discipline.StructuralDesign: return "КР";
                case Discipline.ElectricalSystems: return "ЭОМ";
                case Discipline.CommunicationSystems: return "СС";
                case Discipline.HeatingVentilation: return "ОВ";
                case Discipline.PlumbingSystems: return "ВК";
                case Discipline.HVACSystems: return "ОВиК";
                case Discipline.FireAlarmSystems: return "ПС";
                case Discipline.FireSuppressionSystems: return "АПТ";
                default: return "?";
            }
        }
    }
}
