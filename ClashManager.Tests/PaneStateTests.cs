using ClashManager.Helpers;
using ClashManager.ViewModels;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Xunit;

namespace ClashManager.Tests
{
    public sealed class OperationGateTests
    {
        [Fact]
        public void Gate_IsIdleUntilAnOperationEnters()
        {
            OperationGate gate = new OperationGate();

            Assert.False(gate.IsBusy);
            Assert.Equal(PaneOperation.None, gate.Active);
        }


        [Fact]
        public void Enter_WhenIdle_SucceedsAndMakesTheGateBusy()
        {
            OperationGate gate = new OperationGate();

            Assert.True(gate.TryEnter(PaneOperation.Exporting));

            Assert.True(gate.IsBusy);
            Assert.Equal(PaneOperation.Exporting, gate.Active);
            Assert.True(gate.IsActive(PaneOperation.Exporting));
            Assert.False(gate.IsActive(PaneOperation.LoadingModels));
        }


        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Enter_WhileAnotherOperationRuns_FailsAndKeepsTheRunningOne(bool sameOperation)
        {
            OperationGate gate = new OperationGate();
            gate.TryEnter(PaneOperation.Exporting);

            Assert.False(gate.TryEnter(sameOperation ? PaneOperation.Exporting : PaneOperation.LoadingModels));

            Assert.Equal(PaneOperation.Exporting, gate.Active);
        }


        [Fact]
        public void Exit_MakesTheGateIdleAgain()
        {
            OperationGate gate = new OperationGate();
            gate.TryEnter(PaneOperation.Searching);

            gate.Exit();

            Assert.False(gate.IsBusy);
            Assert.True(gate.TryEnter(PaneOperation.LoadingModels));
        }


        // The pane locks itself on this event, so every real change of state has to raise it.
        [Fact]
        public void Changed_IsRaisedOnEnterAndExit_ButNotOnARefusedEnter()
        {
            OperationGate gate = new OperationGate();
            List<bool> busy = new List<bool>();
            gate.Changed += () => busy.Add(gate.IsBusy);

            gate.TryEnter(PaneOperation.Exporting);
            gate.TryEnter(PaneOperation.Searching);
            gate.Exit();

            Assert.Equal(new[] { true, false }, busy);
        }


        // Callers open their try/finally after TryEnter, so a throwing handler must not leave the gate held.
        [Fact]
        public void Enter_WhenTheChangedHandlerThrows_ReleasesTheGate()
        {
            OperationGate gate = new OperationGate();
            gate.Changed += () =>
            {
                if (gate.IsBusy)
                {
                    throw new InvalidOperationException();
                }
            };

            Assert.Throws<InvalidOperationException>(() => gate.TryEnter(PaneOperation.Exporting));

            Assert.False(gate.IsBusy);
        }


        [Fact]
        public void Exit_WhenIdle_IsHarmless()
        {
            OperationGate gate = new OperationGate();
            int changes = 0;
            gate.Changed += () => changes++;

            gate.Exit();

            Assert.False(gate.IsBusy);
            Assert.Equal(0, changes);
        }
    }


    public sealed class ClashStatusFormatterTests
    {
        private static string Seconds(double seconds)
        {
            return seconds.ToString("F1", CultureInfo.CurrentCulture);
        }


        private static ClashRebuildResult Result(double seconds, Action<ClashRebuildResult> configure = null)
        {
            ClashRebuildResult result = new ClashRebuildResult { HasEnoughModels = true, Elapsed = TimeSpan.FromSeconds(seconds) };
            configure?.Invoke(result);
            return result;
        }


        [Theory]
        [InlineData(true, false, 2, 2, 2, true)]
        [InlineData(false, false, 2, 2, 2, false)]
        [InlineData(true, true, 2, 2, 2, false)]
        [InlineData(true, false, 0, 0, 0, false)]
        [InlineData(true, false, 2, 1, 1, false)]
        [InlineData(true, false, 2, 2, 3, false)]
        [InlineData(true, false, 2, 2, 1, false)]
        public void ExportRequiresCompleteRun(bool enoughModels, bool canceled, int pending, int executed, int current, bool expected)
        {
            var result = new ClashRebuildResult
            {
                HasEnoughModels = enoughModels,
                WasCanceled = canceled,
                PendingRunCount = pending,
                ExecutedTestIds = new Guid[executed]
            };

            Assert.Equal(expected, result.CanExport(current));
        }


        [Fact]
        public void ExportAllowsCompleteRunWhenOnlyProcessingWasCanceled()
        {
            var result = new ClashRebuildResult
            {
                HasEnoughModels = true,
                WasProcessingCanceled = true,
                PendingRunCount = 2,
                ExecutedTestIds = new Guid[2]
            };

            Assert.True(result.CanExport(2));
        }


        [Fact]
        public void ClashUpdateText_WhenCanceled_MentionsHowManyRan()
        {
            ClashRebuildResult result = Result(12.34, value =>
            {
                value.WasCanceled = true;
                value.ExecutedTestIds = new Guid[2];
                value.PendingRunCount = 5;
            });

            Assert.Equal($"Проверка отменена: выполнено 2 из 5 ({Seconds(12.34)} с).", ClashStatusFormatter.ClashUpdateText(result));
        }


        [Fact]
        public void ClashUpdateText_WhenCanceledBeforeAnythingRan_SaysSo()
        {
            ClashRebuildResult result = Result(1.5, value => value.WasCanceled = true);

            Assert.Equal($"Проверка отменена пользователем ({Seconds(1.5)} с).", ClashStatusFormatter.ClashUpdateText(result));
        }


        [Fact]
        public void ClashUpdateText_WhenUpdated_ListsOnlyTheNonZeroOptionalParts()
        {
            ClashRebuildResult minimal = Result(3.3, value => value.ExecutedTestIds = new Guid[4]);
            ClashRebuildResult plain = Result(3.3, value =>
            {
                value.ExecutedTestIds = new Guid[4];
                value.SkippedUpToDateCount = 2;
            });
            ClashRebuildResult full = Result(3.3, value =>
            {
                value.ExecutedTestIds = new Guid[4];
                value.SkippedUpToDateCount = 2;
                value.RenamedCount = 1;
                value.SkippedNonOverlappingTests = 3;
            });

            Assert.Equal(
                $"Проверки обновлены за {Seconds(3.3)} с: выполнено 4.",
                ClashStatusFormatter.ClashUpdateText(minimal));
            Assert.Equal(
                $"Проверки обновлены за {Seconds(3.3)} с: выполнено 4, актуальных 2.",
                ClashStatusFormatter.ClashUpdateText(plain));
            Assert.Equal(
                $"Проверки обновлены за {Seconds(3.3)} с: выполнено 4, актуальных 2, переименовано: 1, без пересечения: 3.",
                ClashStatusFormatter.ClashUpdateText(full));
        }


        [Fact]
        public void ClashUpdateToolTip_ListsEveryCounterOnItsOwnLine()
        {
            ClashRebuildResult result = Result(2, value =>
            {
                value.ExecutedTestIds = new Guid[5];
                value.PendingRunCount = 6;
                value.AddedCount = 1;
                value.UpdatedCount = 2;
                value.RenamedCount = 3;
                value.RerunCount = 4;
                value.SkippedUpToDateCount = 7;
                value.SkippedNonOverlappingTests = 8;
                value.PrunedTargetPairs = 9;
                value.RemovedCount = 10;
            });

            string[] lines = ClashStatusFormatter.ClashUpdateToolTip(result)
                .Split(new[] { Environment.NewLine }, StringSplitOptions.None);

            Assert.Equal(
                new[]
                {
                    "Выполнено проверок: 5 из 6",
                    "Добавлено: 1",
                    "Обновлено: 2",
                    "Переименовано: 3",
                    "Перезапущено: 4",
                    "Пропущено актуальных: 7",
                    "Исключено непересекающихся проверок: 8",
                    "Отсечено непересекающихся пар моделей: 9",
                    "Удалено предыдущих: 10",
                    $"Время: {(2.0).ToString("F2", CultureInfo.CurrentCulture)} с"
                },
                lines);
        }


        [Fact]
        public void FileListPreview_EmptyOrMissing_GivesEmptyText()
        {
            Assert.Equal(string.Empty, ClashStatusFormatter.FileListPreview(null, 3));
            Assert.Equal(string.Empty, ClashStatusFormatter.FileListPreview(new List<string>(), 3));
        }


        [Fact]
        public void FileListPreview_ThatFits_ListsEveryFile()
        {
            string text = ClashStatusFormatter.FileListPreview(new List<string> { "a.xml", "b.html" }, 3);

            Assert.Equal("a.xml" + Environment.NewLine + "b.html", text);
        }


        [Fact]
        public void FileListPreview_ThatIsTooLong_CutsAndCountsTheRest()
        {
            string text = ClashStatusFormatter.FileListPreview(Enumerable.Range(1, 5).Select(i => "f" + i).ToList(), 2);

            Assert.Equal("f1" + Environment.NewLine + "f2" + Environment.NewLine + "... и ещё 3", text);
        }


        [Fact]
        public void ExportSuccessText_CountsFilesAndNamesTimeAndFolder()
        {
            ClashReportBatchExportResult result = new ClashReportBatchExportResult("C:\\Out", new[] { "a.html", "b.xml" }, Array.Empty<string>());

            Assert.Equal("Отчёты сохранены (2) в 10:00:00: C:\\Out", ClashStatusFormatter.ExportSuccessText(result, "10:00:00"));
        }


        [Fact]
        public void ExportPartialTexts_ListErrorsBeforeTheSavedFiles()
        {
            ClashReportBatchExportResult result = new ClashReportBatchExportResult(
                "C:\\Out",
                new[] { "a.html", "b.xml", "c.xml" },
                new[] { "err 1", "err 2" });

            Assert.Equal("Отчёты сохранены частично (файлов: 3, ошибок: 2) в 10:00:00: C:\\Out", ClashStatusFormatter.ExportPartialText(result, "10:00:00"));

            string toolTip = ClashStatusFormatter.ExportPartialToolTip(result);
            Assert.StartsWith("Ошибки:" + Environment.NewLine + "err 1" + Environment.NewLine + "err 2", toolTip);
            Assert.Contains("Сохранено файлов (3):", toolTip);
            Assert.EndsWith("a.html" + Environment.NewLine + "b.xml" + Environment.NewLine + "c.xml", toolTip);

            string message = ClashStatusFormatter.ExportPartialMessage(result);
            Assert.StartsWith("Часть отчётов не удалось сохранить.", message);
            Assert.Contains("err 2", message);
            Assert.Contains("Сохранено файлов (3):", message);
        }


        [Fact]
        public void ExportPartialMessage_TruncatesLongFileLists()
        {
            List<string> files = Enumerable.Range(1, 12).Select(i => "f" + i).ToList();
            ClashReportBatchExportResult result = new ClashReportBatchExportResult("C:\\Out", files, new[] { "err" });

            string message = ClashStatusFormatter.ExportPartialMessage(result);

            Assert.Contains("f10" + Environment.NewLine + "... и ещё 2", message);
            Assert.DoesNotContain(Environment.NewLine + "f11", message);
        }


        [Fact]
        public void ExportCanceledTexts_ReportCancelWithoutCountingItAsAnError()
        {
            ClashReportBatchExportResult result = new ClashReportBatchExportResult(
                "C:\\Out", new[] { "a.xlsx" }, Array.Empty<string>(), cancelNotice: "отменено");

            Assert.False(result.IsSuccess);
            Assert.Equal("Экспорт отменён (файлов: 1) в 10:00:00: C:\\Out", ClashStatusFormatter.ExportCanceledText(result, "10:00:00"));
            Assert.Equal(
                "отменено" + Environment.NewLine + Environment.NewLine + "Сохранено файлов (1):" + Environment.NewLine + "a.xlsx",
                ClashStatusFormatter.ExportCanceledMessage(result));
        }


        [Fact]
        public void ExportFailureMessage_ShowsErrorsOrAFallback()
        {
            Assert.Equal(
                "err 1" + Environment.NewLine + "err 2",
                ClashStatusFormatter.ExportFailureMessage(new ClashReportBatchExportResult("C:\\Out", Array.Empty<string>(), new[] { "err 1", "err 2" })));
            Assert.Equal(
                "Не удалось экспортировать отчёты.",
                ClashStatusFormatter.ExportFailureMessage(new ClashReportBatchExportResult("C:\\Out", Array.Empty<string>(), Array.Empty<string>())));
        }
    }
}
