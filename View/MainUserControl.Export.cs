using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Helpers;
using ClashManager.Logging;
using ClashManager.Models;
using ClashManager.ViewModels;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using MessageBox = System.Windows.Forms.MessageBox;
using NavisApplication = Autodesk.Navisworks.Api.Application;

namespace ClashManager.View
{
    public sealed partial class MainUserControl
    {
        private bool runOptionsLoaded;


        // Restore shared options before enabling writes from the WPF selection events.
        private void RestoreRunOptions()
        {
            try
            {
                var options = ClashRunOptions.Read();
                ExportFormatComboBox.SelectedItem = ExportFormatComboBox.Items.OfType<ComboBoxItem>()
                    .First(item => Equals(item.Tag, options.Format));
                AutoGroupResults = options.GroupResults;
            }
            catch (Exception ex)
            {
                ShowCommandError("Загрузка настроек отчёта", ex);
            }
            finally
            {
                runOptionsLoaded = true;
            }
        }


        private void SaveRunOptions()
        {
            if (!runOptionsLoaded || !(SelectedExportFormat is ClashExportFormat format))
            {
                return;
            }

            try
            {
                new ClashRunOptions(format, AutoGroupResults).Save();
            }
            catch (Exception ex)
            {
                ShowCommandError("Сохранение настроек отчёта", ex);
            }
        }


        private void ExportFormat_SelectionChanged(object sender, SelectionChangedEventArgs args)
        {
            OnPropertyChanged(nameof(CanExportReport));
            SaveRunOptions();
        }


        private bool IsCurrentDocument(Document document) =>
            ReferenceEquals(document, activeDocument) && !document.IsDisposed && !document.IsClear
            && ReferenceEquals(document, NavisApplication.ActiveDocument);


        private bool ConfirmDisciplineRebuild(Document document, ICollection<string> marked)
        {
            DocumentClashTests clashData = document.GetClash()?.TestsData
                ?? throw new InvalidOperationException("Проверки коллизий недоступны.");

            List<string> outdatedNames = ClashDetectHelpers.GetOutdatedModelNames(document);
            if (outdatedNames.Count > 0 && MessageBox.Show(NavisApplication.Gui.MainWindow,
                    DescribeMissingModels(new List<string>(), outdatedNames)
                    + Environment.NewLine + Environment.NewLine + "Создать отчёт без них?",
                    "Проверка коллизий", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                return false;
            }

            List<string> testNames = clashData.RootTests().OfType<ClashTest>().Select(test => test.DisplayName).ToList();
            int manualCount = testNames.Count(name => !ClashTestOptimizationHelper.IsManagedTestName(name));
            int droppedCount = ClashTestSelection.CountDropped(testNames, marked);
            return droppedCount == 0 || MessageBox.Show(NavisApplication.Gui.MainWindow,
                    "Перед запуском будут удалены все текущие проверки и их результаты."
                    + $"{Environment.NewLine}Не отмечены и не будут созданы заново: {droppedCount}."
                    + $"{Environment.NewLine}Созданы не плагином: {manualCount}.{Environment.NewLine}Продолжить?",
                    "Проверка коллизий", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }


        private static bool ConfirmPartialResults()
        {
            return MessageBox.Show(NavisApplication.Gui.MainWindow,
                "Все проверки выполнены, но обработка результатов прервана: "
                + "в отчёте могут остаться дубли изоляции и несгруппированные коллизии. Создать отчёт?",
                "Проверка коллизий", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }


        // Writing the report holds the UI thread for a long time, so the counts are drawn before it starts.
        private void ShowChecksDone(Document document, ClashRebuildResult update)
        {
            UploadClashTestCollectionView(document);
            var executed = new HashSet<Guid>(update.ExecutedTestIds);
            int clashes = document.GetClash().TestsData.RootTests().OfType<ClashTest>()
                .Where(test => executed.Contains(test.Guid))
                .Sum(ClashDetectHelpers.CountClashResults);
            ExportStatusText = ClashStatusFormatter.ChecksDoneText(executed.Count, clashes);
            ExportStatusToolTip = null;
            Repaint();
        }


        private void Export_Click(object sender, RoutedEventArgs args)
        {
            Document document = activeDocument;
            if (document == null || !IsCurrentDocument(document) || !CanExportReport
                || !(SelectedExportFormat is ClashExportFormat format))
            {
                return;
            }

            if (!ConfirmSaveMarks())
            {
                return;
            }

            UploadClashTestCollectionView(document);
            if (TestListNotice.Length > 0)
            {
                MessageBox.Show(NavisApplication.Gui.MainWindow, TestListNotice,
                    "Экспорт отчёта", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            ClashRunSelection selection = displayedSelection;
            if (selection.Included.Count == 0)
            {
                LogManager.Warn(nameof(MainUserControl), $"Manual run blocked: template='{GetSelectedTemplateName()}', all {ClashTests.Count} tests unchecked.");
                MessageBox.Show(NavisApplication.Gui.MainWindow, ClashExchangeXml.NothingSelectedMessage,
                    "Экспорт отчёта", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (!operations.TryEnter(PaneOperation.Exporting))
            {
                return;
            }

            try
            {
                if (selection.IsDisciplinePlan && !ConfirmDisciplineRebuild(document, selection.Included))
                {
                    return;
                }

                pendingClashTestsRefresh?.Abort();
                pendingClashTestsRefresh = null;
                PauseSearchPropertiesLoad();
                InvalidateExportStatus();
                RestoreIsolation();
                var options = new ClashRunOptions(format, AutoGroupResults);
                var run = new ClashRun(document, itemViewModelList, ExportHelpers.GetDocumentFilePath(document), options);
                System.Windows.Input.Cursor previousCursor = System.Windows.Input.Mouse.OverrideCursor;
                ClashRebuildResult update;
                ClashReportBatchExportResult result;
                System.Windows.Input.Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
                try
                {
                    (update, result) = run.Execute(selection, ConfirmPartialResults,
                        ex => ShowCommandError("Автосохранение файла Navisworks", ex),
                        done => ShowChecksDone(document, done));
                }
                finally
                {
                    System.Windows.Input.Mouse.OverrideCursor = previousCursor;
                }

                if (result == null)
                {
                    ExportStatusText = ClashStatusFormatter.ClashUpdateText(update);
                    ExportStatusToolTip = ClashStatusFormatter.ClashUpdateToolTip(update);
                    return;
                }

                string timestamp = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                if (result.IsSuccess)
                {
                    ExportStatusText = ClashStatusFormatter.ExportSuccessText(result, timestamp);
                    ExportStatusToolTip = ClashStatusFormatter.FileListPreview(result.SavedFiles, 20);
                }
                else if (result.CancelNotice != null)
                {
                    ExportStatusText = ClashStatusFormatter.ExportCanceledText(result, timestamp);
                    ExportStatusToolTip = ClashStatusFormatter.ExportCanceledMessage(result);

                    MessageBox.Show(NavisApplication.Gui.MainWindow, ExportStatusToolTip, "Экспорт отчёта", MessageBoxButtons.OK,
                        result.Errors.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
                }
                else if (result.SavedFiles.Count > 0)
                {
                    ExportStatusText = ClashStatusFormatter.ExportPartialText(result, timestamp);
                    ExportStatusToolTip = ClashStatusFormatter.ExportPartialToolTip(result);

                    MessageBox.Show(NavisApplication.Gui.MainWindow, ClashStatusFormatter.ExportPartialMessage(result),
                        "Экспорт отчёта", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                else
                {
                    InvalidateExportStatus();
                    MessageBox.Show(NavisApplication.Gui.MainWindow, ClashStatusFormatter.ExportFailureMessage(result),
                        "Экспорт отчёта", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }

                string emptyWarning = ClashStatusFormatter.EmptySelectionWarning(result.EmptyTestNames);
                if (emptyWarning != null)
                {
                    MessageBox.Show(NavisApplication.Gui.MainWindow, emptyWarning,
                        "Экспорт отчёта", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            catch (Exception ex)
            {
                InvalidateExportStatus();
                ShowCommandError("Экспорт отчёта", ex);
            }
            finally
            {
                operations.Exit();
                if (activeDocument != null && !activeDocument.IsDisposed)
                {
                    UploadClashTestCollectionView(activeDocument);
                }
            }
        }
    }
}
