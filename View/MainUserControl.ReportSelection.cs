using Autodesk.Navisworks.Api;
using ClashManager.Helpers;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Windows;

namespace ClashManager.View
{
    public partial class MainUserControl
    {
        // Unchecked names, not IDs: export recreates the tests, and a new test is in the report by default.
        private readonly HashSet<string> excludedReportTests = new HashSet<string>(StringComparer.Ordinal);
        private string reportSelectionFile = string.Empty;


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
