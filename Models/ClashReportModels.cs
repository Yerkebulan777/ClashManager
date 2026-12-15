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

    // Summary of one Element 1 model file within a clash test.
    public sealed class ClashReportFileSummary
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
        {
            FileName = fileName ?? string.Empty;
            TotalCount = totalCount;
            NewCount = newCount;
            ActiveCount = activeCount;
            ReviewedCount = reviewedCount;
            ApprovedCount = approvedCount;
            ResolvedCount = resolvedCount;
            Discipline = discipline;
        }

        public string FileName { get; }
        public int TotalCount { get; }
        public int NewCount { get; }
        public int ActiveCount { get; }
        public int ReviewedCount { get; }
        public int ApprovedCount { get; }
        public int ResolvedCount { get; }
        public Discipline Discipline { get; }
    }

    // Summary of one clash test: what the Excel sheet holds and what the native HTML/XML export pass filters by.
    public sealed class ClashReportTest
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
        {
            Name = name ?? string.Empty;
            ToleranceMm = toleranceMm;
            LastRun = lastRun;
            TotalCount = totalCount;
            NewCount = newCount;
            ActiveCount = activeCount;
            ReviewedCount = reviewedCount;
            ApprovedCount = approvedCount;
            ResolvedCount = resolvedCount;
            Item1FileSummaries = item1FileSummaries ?? Array.Empty<ClashReportFileSummary>();
        }

        internal Guid TestId { get; set; }
        public string Name { get; }
        public double ToleranceMm { get; }
        public DateTime? LastRun { get; }
        public int TotalCount { get; }
        public int NewCount { get; }
        public int ActiveCount { get; }
        public int ReviewedCount { get; }
        public int ApprovedCount { get; }
        public int ResolvedCount { get; }
        public IReadOnlyList<ClashReportFileSummary> Item1FileSummaries { get; }
    }
}
