using System;
using System.Collections.Generic;

namespace ClashManager.Models
{
    public enum ClashExportFormat
    {
        Html,
        Xml,
        ExcelOnly
    }


    // Summary of one clash test: what the Excel report holds and what the native HTML/XML export pass filters by.
    public sealed class ClashReportTest
    {
        public ClashReportTest(
            string name,
            double toleranceMm,
            DateTime? lastRun,
            int totalCount)
        {
            Name = name ?? string.Empty;
            ToleranceMm = toleranceMm;
            LastRun = lastRun;
            TotalCount = totalCount;
        }

        private Dictionary<((string, Discipline), (string, Discipline)), int> filePairs;


        // Both-side participant counts keyed by (file name, discipline) pairs.
        internal Dictionary<((string FileName, Discipline Discipline) First, (string FileName, Discipline Discipline) Second), int> FilePairs
        {
            get => filePairs ?? (filePairs = new Dictionary<((string, Discipline), (string, Discipline)), int>());
            set => filePairs = value;
        }


        internal Guid TestId { get; set; }
        // Keep both sides for the warning even when the first one is already empty.
        internal bool IsSelectionAEmpty { get; set; }
        internal bool IsSelectionBEmpty { get; set; }
        internal bool HasEmptySelection => IsSelectionAEmpty || IsSelectionBEmpty;
        public string Name { get; }
        public double ToleranceMm { get; }
        public DateTime? LastRun { get; }
        public int TotalCount { get; }
    }
}
