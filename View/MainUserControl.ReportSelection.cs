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
using System.Xml.Linq;

namespace ClashManager.View
{
    public partial class MainUserControl
    {
        // Unchecked names, not IDs: export recreates the tests, and a new test is in the report by default.
        private readonly HashSet<string> excludedReportTests = new HashSet<string>(StringComparer.Ordinal);
        private string reportSelectionFile = string.Empty;
        private string upcomingTestsKey;
        private List<string> upcomingTestNames;
        private string testListNotice = string.Empty;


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


        // Export recreates the tests, so the list offers the ones the chosen template will create.
        private List<ClashTestModel> WithUpcomingTests(Document document, List<ClashTestModel> documentTests)
        {
            TestListNotice = string.Empty;
            if (document == null || document.IsClear)
            {
                return documentTests;
            }

            try
            {
                string path = SelectedXmlTemplate;
                string key = path.Length > 0
                    ? $"{path}|{File.GetLastWriteTimeUtc(path).Ticks}"
                    : reportSelectionFile + string.Concat(itemViewModelList.Select(model =>
                        $"|{model.DisplayName}:{model.ProjectDiscipline}:{model.IsEnabled}"));
                if (key != upcomingTestsKey)
                {
                    upcomingTestNames = path.Length > 0
                        ? ClashExchangeXml.ReadTestNames(XDocument.Load(path).Root)
                        : PlanTestNames(document);
                    // A canceled plan is not cached, so the next refresh tries again.
                    upcomingTestsKey = upcomingTestNames == null ? null : key;
                }
            }
            catch (Exception ex)
            {
                LogManager.Error(nameof(MainUserControl), "Failed to list the tests of the selected template.", ex);
                TestListNotice = "Не удалось прочитать проверки шаблона. Показаны проверки документа.";
                return documentTests;
            }

            if (upcomingTestNames == null || upcomingTestNames.Count == 0)
            {
                TestListNotice = upcomingTestNames == null
                    ? "Подготовка списка отменена. Показаны проверки документа."
                    : "Нет проверок для выбранного шаблона (нужны минимум две модели с дисциплинами). Показаны проверки документа.";
                return documentTests;
            }

            ILookup<string, ClashTestModel> existing = documentTests.ToLookup(test => test.DisplayName, StringComparer.Ordinal);
            return upcomingTestNames
                .Select(name => existing[name].FirstOrDefault() ?? new ClashTestModel(name, excludedReportTests))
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
                    StartSearchPropertiesLoad();
                }
            }
        }


        // Keyed by file, not by Document: Navisworks can reuse the object, and hiding the pane drops it.
        private void ResetReportSelectionForAnotherFile(Document document)
        {
            if (document == null || document.IsClear)
            {
                return;
            }

            string file = ExportHelpers.GetDocumentFilePath(document);
            if (!string.Equals(file, reportSelectionFile, StringComparison.OrdinalIgnoreCase))
            {
                excludedReportTests.Clear();
                reportSelectionFile = file;
            }
        }


        private void ReportSelectionAll_Click(object sender, RoutedEventArgs args)
        {
            bool include = bool.Parse((string)((FrameworkElement)sender).Tag);
            foreach (ClashTestModel test in ClashTests)
            {
                test.IsInReport = include;
            }

            // Repaints the checkboxes.
            ClashTestsListBox.Items.Refresh();
        }
    }
}
