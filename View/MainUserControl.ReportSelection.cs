using Autodesk.Navisworks.Api;
using ClashManager.Helpers;
using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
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
                        : ClashDetectHelpers.GetPlannedTestNames(document, itemViewModelList);
                    upcomingTestsKey = key;
                }
            }
            catch (Exception ex)
            {
                LogManager.Error(nameof(MainUserControl), "Failed to list the tests of the selected template.", ex);
                return documentTests;
            }

            // Canceled, or not enough models: show what the document has.
            if (upcomingTestNames == null || upcomingTestNames.Count == 0)
            {
                return documentTests;
            }

            ILookup<string, ClashTestModel> existing = documentTests.ToLookup(test => test.DisplayName, StringComparer.Ordinal);
            return upcomingTestNames
                .Select(name => existing[name].FirstOrDefault() ?? new ClashTestModel(name, excludedReportTests))
                .OrderBy(test => test.DisplayName, StringComparer.CurrentCulture)
                .ToList();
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

            // Repaints the checkboxes and keeps the row selection.
            ClashTestsListBox.Items.Refresh();
        }
    }
}
