using Autodesk.Navisworks.Api;
using ClashManager.Helpers;
using ClashManager.Logging;
using ClashManager.Models;
using ClashManager.ViewModels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls.Primitives;
using Forms = System.Windows.Forms;
using NavisApplication = Autodesk.Navisworks.Api.Application;

namespace ClashManager.View
{
    public partial class MainUserControl
    {
        // Keep the displayed template and its selection together across refreshes.
        private ClashRunSelection displayedSelection;
        // Only the discipline plan is cached: it searches the models, while a template is one small file.
        private List<string> plannedNames;
        private string plannedKey;
        private string testListNotice = string.Empty;
        // Ticks changed in the pane but not saved yet, per template: a list refresh or a template switch keeps them.
        private readonly Dictionary<string, Dictionary<string, bool>> unsavedMarks =
            new Dictionary<string, Dictionary<string, bool>>(StringComparer.OrdinalIgnoreCase);


        // The list shows the tests of this template, so their ticks can be edited and saved.
        private bool CanEditMarks => displayedSelection != null && TestListNotice.Length == 0;


        public bool HasUnsavedMarks => CanEditMarks && unsavedMarks.ContainsKey(displayedSelection.Path);


        public string MarksStatus => !CanEditMarks ? string.Empty
            : HasUnsavedMarks ? "Есть несохранённые отметки" : "Отметки сохранены";


        // Why the list shows the document's tests instead of the upcoming ones; empty when it shows the latter.
        public string TestListNotice
        {
            get => testListNotice;
            private set
            {
                testListNotice = value;
                OnPropertyChanged(nameof(TestListNotice));
            }
        }


        private void RefreshListForTemplate()
        {
            if (activeDocument != null && !activeDocument.IsDisposed && !operations.IsBusy)
            {
                UploadClashTestCollectionView(activeDocument);
            }
        }


        // The list offers the tests the next export will run, whether the document has them yet or not.
        private List<ClashTestModel> GetUpcomingTests(Document document)
        {
            TestListNotice = string.Empty;
            displayedSelection = null;
            if (document == null || document.IsClear)
            {
                return new List<ClashTestModel>();
            }

            string path = SelectedXmlTemplate;
            try
            {
                if (path.Length > 0)
                {
                    displayedSelection = ClashRunSelection.LoadTemplate(path);
                }
                else
                {
                    string key = ExportHelpers.GetDocumentFilePath(document) + string.Concat(itemViewModelList.Select(model =>
                        $"|{model.DisplayName}:{model.ProjectDiscipline}:{model.IsEnabled}"));
                    if (key != plannedKey)
                    {
                        plannedNames = PlanTestNames(document);
                        plannedKey = plannedNames == null ? null : key;
                    }

                    if (plannedNames != null)
                    {
                        displayedSelection = new ClashRunSelection(path, null, plannedNames);
                    }
                }
            }
            catch (Exception ex)
            {
                LogManager.Error(nameof(MainUserControl), "Failed to list the tests of the selected template.", ex);
                // Only the damaged marks file raises InvalidDataException here, and its message names the file to repair.
                TestListNotice = (ex is InvalidDataException ? ex.Message : "Не удалось прочитать шаблон или сохранённые отметки")
                    + ". Показаны проверки документа.";
                return GetDocumentTests(document);
            }

            if (displayedSelection == null || displayedSelection.Names.Count == 0)
            {
                TestListNotice = displayedSelection == null
                    ? "Подготовка списка отменена. Показаны проверки документа."
                    : "Нет проверок для выбранного шаблона (нужны минимум две модели с дисциплинами). Показаны проверки документа.";
                return GetDocumentTests(document);
            }

            var names = new HashSet<string>(displayedSelection.Names, StringComparer.Ordinal);
            var included = new HashSet<string>(displayedSelection.Included, StringComparer.Ordinal);
            if (unsavedMarks.TryGetValue(path, out Dictionary<string, bool> edits))
            {
                ClashTestSelection.Apply(included, edits);
            }

            var existing = ClashDetectHelpers.GetClashTestModelCollection(document, included, names)
                .ToLookup(test => test.DisplayName, StringComparer.Ordinal);
            return displayedSelection.Names
                .Select(name => existing[name].FirstOrDefault() ?? new ClashTestModel(name, included))
                .OrderBy(test => test.DisplayName, StringComparer.CurrentCulture)
                .ToList();
        }


        // The fallback list when the upcoming tests are unknown.
        private static List<ClashTestModel> GetDocumentTests(Document document)
        {
            return ClashDetectHelpers.GetClashTestModelCollection(document, new HashSet<string>(StringComparer.Ordinal))
                .OrderBy(test => test.DisplayName, StringComparer.CurrentCulture)
                .ToList();
        }


        // Planning searches the model, so the pane locks for it too. It may already be inside another operation.
        private List<string> PlanTestNames(Document document)
        {
            bool entered = operations.TryEnter(PaneOperation.ListingTests);
            try
            {
                return ClashDetectHelpers.GetPlannedTestNames(document, itemViewModelList);
            }
            finally
            {
                if (entered)
                {
                    operations.Exit();
                }
            }
        }


        // A click is an explicit edit, unlike a binding update during a list refresh.
        private void ReportSelection_Click(object sender, RoutedEventArgs args)
        {
            var checkBox = (System.Windows.Controls.CheckBox)sender;
            var test = (ClashTestModel)checkBox.DataContext;
            if (!MarkTests(new[] { test }, checkBox.IsChecked == true))
            {
                // A plain assignment would detach the box from its row.
                checkBox.SetCurrentValue(ToggleButton.IsCheckedProperty, test.IsIncluded);
            }
        }


        private void ReportSelectionAll_Click(object sender, RoutedEventArgs args)
        {
            MarkTests(ClashTests, bool.Parse((string)((FrameworkElement)sender).Tag));
        }


        private void SaveMarks_Click(object sender, RoutedEventArgs args)
        {
            SaveMarks();
        }


        // A click only drafts the change. A stale click must never edit a different template.
        private bool MarkTests(IEnumerable<ClashTestModel> tests, bool include)
        {
            if (!CanEditMarks || displayedSelection.Path != SelectedXmlTemplate || operations.IsBusy)
            {
                return false;
            }

            if (!unsavedMarks.TryGetValue(displayedSelection.Path, out Dictionary<string, bool> edits))
            {
                edits = new Dictionary<string, bool>(StringComparer.Ordinal);
                unsavedMarks[displayedSelection.Path] = edits;
            }

            foreach (ClashTestModel test in tests)
            {
                ClashTestSelection.Record(edits, displayedSelection.Included, test.DisplayName, include);
                test.IsIncluded = include;
            }

            if (edits.Count == 0)
            {
                unsavedMarks.Remove(displayedSelection.Path);
            }

            NotifyMarksChanged();
            return true;
        }


        // Writes the drafted ticks of the shown template. False when they stay unsaved.
        private bool SaveMarks()
        {
            if (!HasUnsavedMarks)
            {
                return true;
            }

            if (operations.IsBusy)
            {
                return false;
            }

            var timer = System.Diagnostics.Stopwatch.StartNew();
            string path = displayedSelection.Path;
            Dictionary<string, bool> edits = unsavedMarks[path];
            try
            {
                HashSet<string> saved = ClashTestSelection.Save(path, edits);
                unsavedMarks.Remove(path);
                displayedSelection = new ClashRunSelection(path, displayedSelection.Root, displayedSelection.Names, saved);
                foreach (ClashTestModel test in ClashTests)
                {
                    test.IsIncluded = displayedSelection.Included.Contains(test.DisplayName);
                }

                NotifyMarksChanged();
                LogManager.Info(nameof(MainUserControl),
                    $"Saved test selection: template='{GetSelectedTemplateName()}', changed={edits.Count}, "
                    + $"selected={displayedSelection.Included.Count}/{ClashTests.Count}, elapsedMs={timer.ElapsedMilliseconds}.");
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException
                || ex is System.Xml.XmlException || ex is InvalidDataException)
            {
                ShowCommandError("Сохранение отметок проверок", ex);
                return false;
            }
        }


        // The run reads the saved file, so unsaved ticks are saved first or the run does not start.
        private bool ConfirmSaveMarks()
        {
            if (!HasUnsavedMarks)
            {
                return true;
            }

            return Forms.MessageBox.Show(NavisApplication.Gui.MainWindow,
                    "Отметки проверок изменены, но не сохранены. Сохранить и запустить?", "Экспорт отчёта",
                    Forms.MessageBoxButtons.YesNo, Forms.MessageBoxIcon.Question) == Forms.DialogResult.Yes
                && SaveMarks();
        }


        private void NotifyMarksChanged()
        {
            OnPropertyChanged(nameof(HasUnsavedMarks));
            OnPropertyChanged(nameof(MarksStatus));
        }
    }
}
