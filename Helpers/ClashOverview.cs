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
            var files = new Dictionary<ClashFileParticipant, Counts>();
            long total = 0;
            foreach (var test in tests.Where(t => t != null))
            {
                total += test.TotalCount;
                foreach (var pair in EnumerateNormalizedPairs(test))
                {
                    Add(sections, pair.First.Discipline, pair.Second.Discipline, pair.Count);
                    Add(files, pair.First, pair.Second.Discipline, pair.Count);
                    if (pair.First.Discipline != pair.Second.Discipline)
                    {
                        Add(sections, pair.Second.Discipline, pair.First.Discipline, pair.Count);
                    }

                    if (pair.First != pair.Second)
                    {
                        Add(files, pair.Second, pair.First.Discipline, pair.Count);
                    }
                }
            }

            if (files.Count == 0)
            {
                return false;
            }

            var sheet = book.Worksheets.Add(SheetName);
            sheet.ShowGridLines = false;
            int maxLabelLength = Math.Max(
                files.Keys.Max(f => f.FileName.Length),
                sections.Keys.Max(s => DisciplineNames.GetDisplayName(s).Length));
            sheet.Column(1).Width = ExcelReportStyle.FitTextColumnWidth(maxLabelLength, 36, 75);
            sheet.Column(2).Width = 15;
            sheet.Column(3).Width = 13;
            var columns = sections.Keys.OrderBy(d => d == Discipline.Undefined).ThenBy(DisciplineNames.GetCode).ToArray();
            // With one discipline the partner column would repeat every total.
            var partners = columns.Length == 1 ? Array.Empty<Discipline>() : columns;
            int end = 3 + partners.Length;
            if (partners.Length > 0)
            {
                // Leave room for AutoFilter dropdown arrows next to labels like "с ОВиК".
                sheet.Columns(4, end).Width = 13;
            }
            var titleRange = sheet.Range(1, 1, 1, end);
            titleRange.Merge().FirstCell().Value = $"Всего коллизий — {total:N0}";
            titleRange.Style.Font.FontSize = 14;
            titleRange.Style.Font.Bold = true;
            titleRange.Style.Font.FontColor = ExcelReportStyle.TitleText;
            titleRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            titleRange.Style.Border.BottomBorder = XLBorderStyleValues.Medium;
            titleRange.Style.Border.BottomBorderColor = ExcelReportStyle.HeaderAccentBorder;
            sheet.Row(1).Height = 30;

            var subtitleRange = sheet.Range(2, 1, 2, end);
            subtitleRange.Merge().FirstCell().Value = partners.Length > 0
                ? "Межраздельные коллизии показаны у обоих участников: строка складывается в «Всего», на диагонали — коллизии внутри раздела."
                : "Коллизии внутри одного раздела; в нижней таблице показаны все участвующие файлы.";
            subtitleRange.Style.Font.FontSize = 9.5;
            subtitleRange.Style.Font.FontColor = ExcelReportStyle.MutedText;
            sheet.Cell(2, 1).Style.Alignment.WrapText = true;
            sheet.Row(2).Height = 32;

            int row = 3;
            int sectionHeaderRow = row;
            int sectionMax = MaxPartnerCount(sections.Values);
            WriteHeader(sheet, row++, "Раздел", partners);
            for (int i = 0; i < columns.Length; i++)
            {
                var section = columns[i];
                WriteRow(sheet, row++, DisciplineNames.GetDisplayName(section), section, sections[section], partners, sectionMax, isEvenRow: i % 2 == 1, diagonalIndex: i);
            }

            ExcelReportStyle.ApplyTableBorders(sheet, sectionHeaderRow, row - 1, end, summaryDividerCol: 3);

            sheet.Row(row).Height = 12;
            int filterRow = ++row;
            int fileMax = MaxPartnerCount(files.Values);
            WriteHeader(sheet, row++, "Файл", partners);
            int fileIndex = 0;
            foreach (var file in files.OrderByDescending(f => f.Value.Total)
                .ThenBy(f => f.Key.FileName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(f => f.Key.Discipline))
            {
                WriteRow(sheet, row++, file.Key.FileName, file.Key.Discipline, file.Value, partners, fileMax, isEvenRow: fileIndex++ % 2 == 1, diagonalIndex: -1);
            }

            ExcelReportStyle.ApplyTableBorders(sheet, filterRow, row - 1, end, summaryDividerCol: 3);

            sheet.Range(2, 1, row - 1, end).Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            sheet.Range(3, 2, row - 1, end).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            sheet.Range(filterRow, 1, row - 1, end).SetAutoFilter();
            sheet.SheetView.FreezeRows(2);
            return true;
        }


        // Share positive normalized clash pairs so overview and file breakdown stay consistent.
        internal static IEnumerable<(ClashFileParticipant First, ClashFileParticipant Second, int Count)> EnumerateNormalizedPairs(ClashReportTest test)
        {
            if (test == null || test.FilePairs.Count == 0)
            {
                yield break;
            }

            foreach (var pair in test.FilePairs)
            {
                if (pair.Value <= 0)
                {
                    continue;
                }

                yield return (
                    NormalizeParticipant(pair.Key.First.FileName, pair.Key.First.Discipline),
                    NormalizeParticipant(pair.Key.Second.FileName, pair.Key.Second.Discipline),
                    pair.Value);
            }
        }


        // Normalize blank file names and infer missing discipline codes consistently across sheets.
        internal static ClashFileParticipant NormalizeParticipant(string fileName, Discipline discipline)
        {
            string normalizedName = string.IsNullOrWhiteSpace(fileName)
                ? ClashReportBuilder.UnknownFileName
                : fileName.Trim();
            Discipline normalizedDiscipline = discipline == Discipline.Undefined
                ? ProjectStructureHelper.GetDisciplineFromFileName(normalizedName)
                : discipline;
            return new ClashFileParticipant(normalizedName, normalizedDiscipline);
        }


        // Identify a model file within its discipline using case-insensitive file name matching.
        internal readonly struct ClashFileParticipant : IEquatable<ClashFileParticipant>
        {
            public ClashFileParticipant(string fileName, Discipline discipline)
            {
                FileName = fileName ?? string.Empty;
                Discipline = discipline;
            }


            public string FileName { get; }
            public Discipline Discipline { get; }


            public bool Equals(ClashFileParticipant other)
                => Discipline == other.Discipline && StringComparer.OrdinalIgnoreCase.Equals(FileName, other.FileName);


            public override bool Equals(object obj)
                => obj is ClashFileParticipant other && Equals(other);


            public override int GetHashCode()
                => (int)Discipline ^ StringComparer.OrdinalIgnoreCase.GetHashCode(FileName ?? string.Empty);


            public static bool operator ==(ClashFileParticipant left, ClashFileParticipant right)
                => left.Equals(right);


            public static bool operator !=(ClashFileParticipant left, ClashFileParticipant right)
                => !left.Equals(right);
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


        // Find the largest partner cell in a table so heat intensity stays comparable across rows.
        private static int MaxPartnerCount(IEnumerable<Counts> rows)
        {
            int max = 0;
            foreach (Counts row in rows)
            {
                foreach (int count in row.ByPartner.Values)
                {
                    if (count > max)
                    {
                        max = count;
                    }
                }
            }

            return max;
        }


        // Keep the partner columns aligned across the two tables.
        private static void WriteHeader(IXLWorksheet sheet, int row, string title, Discipline[] columns)
        {
            sheet.Cell(row, 1).Value = title;
            sheet.Cell(row, 2).Value = "Код";
            sheet.Cell(row, 3).Value = "Всего";
            for (int i = 0; i < columns.Length; i++)
            {
                sheet.Cell(row, 4 + i).Value = "с " + DisciplineNames.GetCode(columns[i]);
            }

            ExcelReportStyle.StyleHeaderRow(sheet, row, 3 + columns.Length);
        }


        // Separate totals from the full symmetric partner counts.
        private static void WriteRow(
            IXLWorksheet sheet,
            int row,
            string name,
            Discipline discipline,
            Counts counts,
            Discipline[] columns,
            int tableMax,
            bool isEvenRow,
            int diagonalIndex = -1)
        {
            int endCol = 3 + columns.Length;
            sheet.Range(row, 1, row, endCol).Style.Font.FontColor = ExcelReportStyle.TitleText;

            sheet.Cell(row, 1).Value = name;
            sheet.Cell(row, 1).Style.Alignment.WrapText = true;
            sheet.Row(row).Height = ExcelReportStyle.EstimateRowHeight(name, sheet.Column(1).Width);
            sheet.Cell(row, 2).Value = DisciplineNames.GetCode(discipline);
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

            sheet.Range(row, 4, row, endCol).Style.Fill.BackgroundColor = ExcelReportStyle.RowOddFill;
            for (int i = 0; i < columns.Length; i++)
            {
                if (counts.ByPartner.TryGetValue(columns[i], out int count))
                {
                    var cell = sheet.Cell(row, 4 + i);
                    cell.Value = count;
                    cell.Style.NumberFormat.Format = "#,##0";
                    ApplyValueStyle(cell, count, tableMax);
                }
                else if (i == diagonalIndex)
                {
                    sheet.Cell(row, 4 + i).Style.Fill.BackgroundColor = ExcelReportStyle.DiagonalCellFill;
                }
            }
        }


        // Scale cell emphasis against the whole table so smaller rows do not mask larger clashes.
        private static void ApplyValueStyle(IXLCell cell, int count, int tableMax)
        {
            double ratio = tableMax > 0 ? (double)count / tableMax : 0d;
            if (ratio >= 0.70)
            {
                cell.Style.Fill.BackgroundColor = ExcelReportStyle.PeakCellFill;
                cell.Style.Font.FontColor = ExcelReportStyle.PeakCellText;
                cell.Style.Font.Bold = true;
            }
            else if (ratio >= 0.15)
            {
                cell.Style.Fill.BackgroundColor = ExcelReportStyle.MediumValueCellFill;
            }
            else
            {
                cell.Style.Fill.BackgroundColor = ExcelReportStyle.ValueCellFill;
            }
        }
    }
}
