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

    public enum ClashItemStatus
    {
        New,
        Active,
        Reviewed,
        Approved,
        Resolved
    }

    // The clash results of one scope, in total and by status.
    public abstract class ClashStatusCounts
    {
        protected ClashStatusCounts(int totalCount, int newCount, int activeCount, int reviewedCount, int approvedCount, int resolvedCount)
        {
            TotalCount = totalCount;
            NewCount = newCount;
            ActiveCount = activeCount;
            ReviewedCount = reviewedCount;
            ApprovedCount = approvedCount;
            ResolvedCount = resolvedCount;
        }

        public int TotalCount { get; }
        public int NewCount { get; }
        public int ActiveCount { get; }
        public int ReviewedCount { get; }
        public int ApprovedCount { get; }
        public int ResolvedCount { get; }
    }

    // Summary of one Element 1 model file within a clash test.
    public sealed class ClashReportFileSummary : ClashStatusCounts
    {
        public ClashReportFileSummary(
            string fileName,
            int totalCount,
            int newCount,
            int activeCount,
            int reviewedCount,
            int approvedCount,
            int resolvedCount,
            Discipline discipline = Discipline.Undefined)
            : base(totalCount, newCount, activeCount, reviewedCount, approvedCount, resolvedCount)
        {
            FileName = fileName ?? string.Empty;
            Discipline = discipline;
        }

        public string FileName { get; }
        public Discipline Discipline { get; }
    }

    // Summary of one clash test: what the Excel sheet holds and what the native HTML/XML export pass filters by.
    public sealed class ClashReportTest : ClashStatusCounts
    {
        public ClashReportTest(
            string name,
            double toleranceMm,
            DateTime? lastRun,
            int totalCount,
            int newCount,
            int activeCount,
            int reviewedCount,
            int approvedCount,
            int resolvedCount,
            IReadOnlyList<ClashReportFileSummary> item1FileSummaries = null)
            : base(totalCount, newCount, activeCount, reviewedCount, approvedCount, resolvedCount)
        {
            Name = name ?? string.Empty;
            ToleranceMm = toleranceMm;
            LastRun = lastRun;
            Item1FileSummaries = item1FileSummaries ?? Array.Empty<ClashReportFileSummary>();
        }

        private Dictionary<((string, Discipline), (string, Discipline)), int> filePairs;


        // Per-file worksheet rows never need a dictionary of participants.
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
        public IReadOnlyList<ClashReportFileSummary> Item1FileSummaries { get; }
    }
}
