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

            string renamedPart = result.RenamedCount > 0
                ? $", переименовано: {result.RenamedCount}"
                : string.Empty;
            string nonOverlappingPart = result.SkippedNonOverlappingTests > 0
                ? $", без пересечения: {result.SkippedNonOverlappingTests}"
                : string.Empty;
            return $"Проверки обновлены за {result.Elapsed.TotalSeconds:F1} с: выполнено {result.ExecutedCount}, актуальных {result.SkippedUpToDateCount}{renamedPart}{nonOverlappingPart}.";
        }


        public static string ClashUpdateToolTip(ClashRebuildResult result)
        {
            return string.Join(Environment.NewLine, new[]
            {
                $"Выполнено проверок: {result.ExecutedCount} из {result.PendingRunCount}",
                $"Добавлено: {result.AddedCount}",
                $"Обновлено: {result.UpdatedCount}",
                $"Переименовано: {result.RenamedCount}",
                $"Перезапущено: {result.RerunCount}",
                $"Пропущено актуальных: {result.SkippedUpToDateCount}",
                $"Исключено непересекающихся проверок: {result.SkippedNonOverlappingTests}",
                $"Отсечено непересекающихся пар моделей: {result.PrunedTargetPairs}",
                $"Удалено устаревших: {result.RemovedCount}",
                $"Время: {result.Elapsed.TotalSeconds:F2} с"
            });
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
            return $"Отчёты сохранены ({result.SavedFiles.Count}) в {timestamp}: {result.TargetDirectory}";
        }


        public static string ExportPartialText(ClashReportBatchExportResult result, string timestamp)
        {
            return $"Отчёты сохранены частично (файлов: {result.SavedFiles.Count}, ошибок: {result.Errors.Count}) в {timestamp}: {result.TargetDirectory}";
        }


        public static string ExportPartialToolTip(ClashReportBatchExportResult result)
        {
            return $"Ошибки:{Environment.NewLine}{string.Join(Environment.NewLine, result.Errors)}"
                + $"{Environment.NewLine}{Environment.NewLine}Сохранено файлов ({result.SavedFiles.Count}):"
                + $"{Environment.NewLine}{FileListPreview(result.SavedFiles, 10)}";
        }


        public static string ExportPartialMessage(ClashReportBatchExportResult result)
        {
            return $"Часть отчётов не удалось сохранить.{Environment.NewLine}{Environment.NewLine}Ошибки:"
                + $"{Environment.NewLine}{string.Join(Environment.NewLine, result.Errors)}"
                + $"{Environment.NewLine}{Environment.NewLine}Сохранено файлов ({result.SavedFiles.Count}):"
                + $"{Environment.NewLine}{FileListPreview(result.SavedFiles, 10)}";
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
