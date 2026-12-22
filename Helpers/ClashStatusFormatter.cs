using System;
using System.Collections.Generic;
using System.Linq;
using ClashManager.Models;

namespace ClashManager.Helpers
{
    // Status line, tooltip, and dialog texts for finished pane operations.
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


        public static string GroupingText(ClashGroupingResult result)
        {
            if (result.IsUngroup)
            {
                if (result.WasCanceled)
                {
                    return $"Разгруппировка отменена: обработано проверок {result.TestCount}.";
                }

                return result.TestCount == 0
                    ? "В выбранных проверках нет групп."
                    : $"Разгруппировка: {result.ResultCount} результатов в {result.TestCount} проверках.";
            }

            string title = $"Группировка «{GroupingTitle(result)}»";
            if (result.WasCanceled)
            {
                return $"{title} отменена: обработано проверок {result.TestCount}, результатов {result.ResultCount}.";
            }

            if (result.TestCount == 0)
            {
                return $"{title}: группы не образовались.";
            }

            string loosePart = result.LooseCount > 0 ? $", {result.LooseCount} вне групп" : string.Empty;
            return $"{title}: {result.ResultCount} результатов в {result.GroupCount} групп{loosePart}.";
        }


        public static string GroupingToolTip(ClashGroupingResult result)
        {
            return string.Join(Environment.NewLine, new[]
            {
                $"Проверок: {result.TestCount}",
                $"Результатов: {result.ResultCount}",
                $"Групп: {result.GroupCount}",
                $"Вне групп: {result.LooseCount}",
                $"Время: {result.Elapsed.TotalSeconds:F2} с"
            });
        }


        // "Этаж", or "Этаж → Пересечение осей"
        private static string GroupingTitle(ClashGroupingResult result)
        {
            string title = ClashGroupingRules.ModeLabel(result.First);
            return result.Second == GroupingMode.None ? title : title + " → " + ClashGroupingRules.ModeLabel(result.Second);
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
            return $"Ошибки:{Environment.NewLine}{string.Join(Environment.NewLine, result.Errors)}"
                + $"{Environment.NewLine}{Environment.NewLine}Сохранено файлов ({result.SavedFiles.Count}):"
                + $"{Environment.NewLine}{FileListPreview(result.SavedFiles, 10)}";
        }


        public static string ExportPartialMessage(ClashReportBatchExportResult result)
        {
            return $"Часть отчётов не удалось сохранить.{Environment.NewLine}{Environment.NewLine}{ExportPartialToolTip(result)}";
        }


        public static string ExportFailureMessage(ClashReportBatchExportResult result)
        {
            return result.Errors.Count > 0
                ? string.Join(Environment.NewLine, result.Errors)
                : "Не удалось экспортировать отчёты.";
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
