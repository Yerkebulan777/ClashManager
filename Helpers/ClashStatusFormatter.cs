using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ClashManager.Helpers
{
    // Status line, tooltip, and dialog texts for finished pane operations, plus export texts the bot receives.
    internal static class ClashStatusFormatter
    {
        public static string ClashUpdateText(ClashRebuildResult result)
        {
            if (result.WasCanceled)
            {
                return result.PendingRunCount > 0
                    ? $"Проверка отменена: выполнено {result.ExecutedCount} из {result.PendingRunCount} ({result.Elapsed.TotalSeconds:F1} с)."
                    : $"Проверка отменена пользователем ({result.Elapsed.TotalSeconds:F1} с).";
            }

            string upToDatePart = result.SkippedUpToDateCount > 0
                ? $", актуальных {result.SkippedUpToDateCount}"
                : string.Empty;
            string renamedPart = result.RenamedCount > 0
                ? $", переименовано: {result.RenamedCount}"
                : string.Empty;
            string nonOverlappingPart = result.SkippedNonOverlappingTests > 0
                ? $", без пересечения: {result.SkippedNonOverlappingTests}"
                : string.Empty;
            string duplicatePart = result.RemovedDuplicateCount > 0
                ? $", удалено дублей изоляции: {result.RemovedDuplicateCount}"
                : string.Empty;
            return $"Проверки обновлены за {result.Elapsed.TotalSeconds:F1} с: выполнено {result.ExecutedCount}{upToDatePart}{renamedPart}{nonOverlappingPart}{duplicatePart}.";
        }


        public static string ClashUpdateToolTip(ClashRebuildResult result)
        {
            List<string> lines = new List<string>
            {
                $"Выполнено проверок: {result.ExecutedCount} из {result.PendingRunCount}",
                $"Добавлено: {result.AddedCount}",
                $"Обновлено: {result.UpdatedCount}",
                $"Переименовано: {result.RenamedCount}",
                $"Перезапущено: {result.RerunCount}",
                $"Пропущено актуальных: {result.SkippedUpToDateCount}",
                $"Исключено непересекающихся проверок: {result.SkippedNonOverlappingTests}",
                $"Отсечено непересекающихся пар моделей: {result.PrunedTargetPairs}",
                $"Удалено предыдущих: {result.RemovedCount}"
            };

            if (result.RemovedDuplicateCount > 0)
            {
                lines.Add($"Удалено дублей (воздуховод под изоляцией): {result.RemovedDuplicateCount}");
            }

            lines.Add($"Время: {result.Elapsed.TotalSeconds:F2} с");
            return string.Join(Environment.NewLine, lines);
        }


        public static string ExportSuccessText(ClashReportBatchExportResult result, string timestamp)
        {
            return $"Отчёты сохранены ({result.SavedFiles.Count}{DuplicateSummarySuffix(result)}) в {timestamp}: {result.TargetDirectory}";
        }


        public static string ExportPartialText(ClashReportBatchExportResult result, string timestamp)
        {
            return $"Отчёты сохранены частично (файлов: {result.SavedFiles.Count}, ошибок: {result.Errors.Count}{DuplicateSummarySuffix(result)}) в {timestamp}: {result.TargetDirectory}";
        }


        public static string ExportCanceledText(ClashReportBatchExportResult result, string timestamp)
        {
            string errors = result.Errors.Count > 0 ? $", ошибок: {result.Errors.Count}" : string.Empty;
            return $"Экспорт отменён (файлов: {result.SavedFiles.Count}{errors}{DuplicateSummarySuffix(result)}) в {timestamp}: {result.TargetDirectory}";
        }


        public static string ExportCanceledMessage(ClashReportBatchExportResult result)
        {
            string details = result.Errors.Count > 0
                ? ExportPartialToolTip(result)
                : $"Сохранено файлов ({result.SavedFiles.Count}):{Environment.NewLine}{FileListPreview(result.SavedFiles, 10)}";
            return $"{result.CancelNotice}{Environment.NewLine}{Environment.NewLine}{details}";
        }


        private static string DuplicateSummarySuffix(ClashReportBatchExportResult result)
        {
            return result.RemovedDuplicateCount > 0 ? $", удалено дублей изоляции: {result.RemovedDuplicateCount}" : string.Empty;
        }


        public static string ExportPartialToolTip(ClashReportBatchExportResult result)
        {
            return ErrorList(result.Errors)
                + $"{Environment.NewLine}{Environment.NewLine}Сохранено файлов ({result.SavedFiles.Count}):"
                + $"{Environment.NewLine}{FileListPreview(result.SavedFiles, 10)}";
        }


        private const string PartialHeader = "Часть отчётов не удалось сохранить.";


        // TelegramBot looks for the "Ошибки:" line.
        private static string ErrorList(IEnumerable<string> errors)
        {
            return $"Ошибки:{Environment.NewLine}{string.Join(Environment.NewLine, errors)}";
        }


        public static string ExportPartialMessage(ClashReportBatchExportResult result)
        {
            return $"{PartialHeader}{Environment.NewLine}{Environment.NewLine}{ExportPartialToolTip(result)}";
        }


        // No list of saved files, unlike the pane: the bot attaches the reports itself.
        public static string BackgroundPartialMessage(IEnumerable<string> errors)
        {
            return $"{PartialHeader}{Environment.NewLine}{ErrorList(errors)}";
        }


        public static string ExportFailureMessage(ClashReportBatchExportResult result)
        {
            return result.Errors.Count > 0
                ? string.Join(Environment.NewLine, result.Errors)
                : "Не удалось экспортировать отчёты.";
        }


        // Show the empty sides once per test under a shared heading to fit the Telegram warning.
        internal static string BackgroundEmptySelectionWarning(string title, IReadOnlyList<ClashReportTest> emptyTests)
        {
            var lines = new List<string> { $"{title} · пустые наборы ({emptyTests.Count})" };
            foreach (ClashReportTest test in emptyTests)
            {
                string sides = test.IsSelectionAEmpty && test.IsSelectionBEmpty
                    ? "А и Б"
                    : test.IsSelectionAEmpty ? "А" : "Б";
                lines.Add($"{test.Name} — {sides}");
            }

            return string.Join("\n", lines);
        }


        public static string EmptySelectionWarning(IReadOnlyList<string> testNames)
        {
            return testNames.Count == 0
                ? null
                : $"Пустой набор, ничего не проверено ({testNames.Count}):{Environment.NewLine}{FileListPreview(testNames, 10)}";
        }


        public static string FileListPreview(IReadOnlyList<string> paths, int maxItems)
        {
            if (paths == null || paths.Count == 0)
            {
                return string.Empty;
            }

            if (paths.Count <= maxItems)
            {
                return string.Join(Environment.NewLine, paths);
            }

            return string.Join(Environment.NewLine, paths.Take(maxItems))
                + Environment.NewLine
                + $"... и ещё {paths.Count - maxItems}";
        }
    }
}
