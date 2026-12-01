using System;
using System.Collections.Generic;

namespace ClashManager.Models
{
    public enum ClashExportFormat
    {
        Html,
        Xml,
        Excel
    }

    public enum ClashItemStatus
    {
        New,
        Active,
        Reviewed,
        Approved,
        Resolved
    }

    public struct ClashPoint3D
    {
        public ClashPoint3D(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public double X { get; }
        public double Y { get; }
        public double Z { get; }
    }

    public sealed class ClashReportComment
    {
        public ClashReportComment(long id, string user, DateTime? createdTime, string body)
        {
            Id = id;
            User = user ?? string.Empty;
            CreatedTime = createdTime;
            Body = body ?? string.Empty;
        }

        public long Id { get; }
        public string User { get; }
        public DateTime? CreatedTime { get; }
        public string Body { get; }
    }

    public sealed class ClashReportObject
    {
        public static readonly ClashReportObject Empty = new ClashReportObject(
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            Array.Empty<string>());

        public ClashReportObject(
            string elementId,
            string name,
            string layer,
            string sourceFile,
            IReadOnlyList<string> pathNodes,
            string elementIdLabel = "GUID",
            string itemType = "")
        {
            ElementIdLabel = string.IsNullOrWhiteSpace(elementIdLabel) ? "GUID" : elementIdLabel;
            ElementId = elementId ?? string.Empty;
            Name = name ?? string.Empty;
            Layer = layer ?? string.Empty;
            SourceFile = sourceFile ?? string.Empty;
            PathNodes = pathNodes ?? Array.Empty<string>();
            ItemType = itemType ?? string.Empty;
        }

        public string ElementIdLabel { get; }
        public string ElementId { get; }
        public string Name { get; }
        public string Layer { get; }
        public string SourceFile { get; }
        public IReadOnlyList<string> PathNodes { get; }
        public string ItemType { get; }
    }

    public abstract class ClashReportEntry
    {
        protected ClashReportEntry(
            Guid guid,
            string name,
            ClashItemStatus status,
            double distance,
            string gridLocation,
            string description,
            int priority,
            DateTime? createdTime,
            string assignedTo,
            DateTime? approvedTime,
            string approvedBy,
            DateTime? resolvedTime,
            string resolvedBy,
            ClashPoint3D? center,
            IReadOnlyList<ClashReportComment> comments,
            string imageHref = "")
        {
            Guid = guid;
            Name = name ?? string.Empty;
            Status = status;
            Distance = distance;
            GridLocation = gridLocation ?? string.Empty;
            Description = description ?? string.Empty;
            Priority = priority;
            CreatedTime = createdTime;
            AssignedTo = assignedTo ?? string.Empty;
            ApprovedTime = approvedTime;
            ApprovedBy = approvedBy ?? string.Empty;
            ResolvedTime = resolvedTime;
            ResolvedBy = resolvedBy ?? string.Empty;
            Center = center;
            Comments = comments ?? Array.Empty<ClashReportComment>();
            ImageHref = imageHref ?? string.Empty;
        }

        public Guid Guid { get; }
        public string Name { get; }
        public ClashItemStatus Status { get; }
        public double Distance { get; }
        public string GridLocation { get; }
        public string Description { get; }
        public int Priority { get; }
        public DateTime? CreatedTime { get; }
        public string AssignedTo { get; }
        public DateTime? ApprovedTime { get; }
        public string ApprovedBy { get; }
        public DateTime? ResolvedTime { get; }
        public string ResolvedBy { get; }
        public ClashPoint3D? Center { get; }
        public IReadOnlyList<ClashReportComment> Comments { get; }
        public string ImageHref { get; }
    }

    public sealed class ClashReportResult : ClashReportEntry
    {
        public ClashReportResult(
            Guid guid,
            string name,
            string parentGroupName,
            ClashItemStatus status,
            double distance,
            string gridLocation,
            string description,
            int priority,
            DateTime? createdTime,
            string assignedTo,
            DateTime? approvedTime,
            string approvedBy,
            DateTime? resolvedTime,
            string resolvedBy,
            ClashPoint3D? center,
            ClashReportObject item1,
            ClashReportObject item2,
            IReadOnlyList<ClashReportComment> comments,
            string imageHref = "")
            : base(
                guid,
                name,
                status,
                distance,
                gridLocation,
                description,
                priority,
                createdTime,
                assignedTo,
                approvedTime,
                approvedBy,
                resolvedTime,
                resolvedBy,
                center,
                comments,
                imageHref)
        {
            ParentGroupName = parentGroupName ?? string.Empty;
            Item1 = item1 ?? ClashReportObject.Empty;
            Item2 = item2 ?? ClashReportObject.Empty;
        }

        public string ParentGroupName { get; }
        public ClashReportObject Item1 { get; }
        public ClashReportObject Item2 { get; }
    }

    public sealed class ClashReportGroup : ClashReportEntry
    {
        public ClashReportGroup(
            Guid guid,
            string name,
            ClashItemStatus status,
            double distance,
            string gridLocation,
            string description,
            int priority,
            DateTime? createdTime,
            string assignedTo,
            DateTime? approvedTime,
            string approvedBy,
            DateTime? resolvedTime,
            string resolvedBy,
            ClashPoint3D? center,
            IReadOnlyList<ClashReportResult> results,
            IReadOnlyList<ClashReportComment> comments,
            ClashReportObject item1 = null,
            ClashReportObject item2 = null,
            string imageHref = "")
            : base(
                guid,
                name,
                status,
                distance,
                gridLocation,
                description,
                priority,
                createdTime,
                assignedTo,
                approvedTime,
                approvedBy,
                resolvedTime,
                resolvedBy,
                center,
                comments,
                imageHref)
        {
            Results = results ?? Array.Empty<ClashReportResult>();
            Item1 = item1 ?? ClashReportObject.Empty;
            Item2 = item2 ?? ClashReportObject.Empty;
        }

        public IReadOnlyList<ClashReportResult> Results { get; }
        public ClashReportObject Item1 { get; }
        public ClashReportObject Item2 { get; }
    }

    public sealed class ClashReportTest
    {
        public ClashReportTest(
            string name,
            string testType,
            string testTypeXml,
            string status,
            string statusXml,
            double tolerance,
            double toleranceMm,
            bool mergeComposites,
            bool selectionASelfIntersect,
            bool selectionBSelfIntersect,
            DateTime? lastRun,
            int totalCount,
            int newCount,
            int activeCount,
            int reviewedCount,
            int approvedCount,
            int resolvedCount,
            IReadOnlyList<ClashReportEntry> entries)
        {
            Name = name ?? string.Empty;
            TestType = testType ?? string.Empty;
            TestTypeXml = testTypeXml ?? string.Empty;
            Status = status ?? string.Empty;
            StatusXml = statusXml ?? string.Empty;
            Tolerance = tolerance;
            ToleranceMm = toleranceMm;
            MergeComposites = mergeComposites;
            SelectionASelfIntersect = selectionASelfIntersect;
            SelectionBSelfIntersect = selectionBSelfIntersect;
            LastRun = lastRun;
            TotalCount = totalCount;
            NewCount = newCount;
            ActiveCount = activeCount;
            ReviewedCount = reviewedCount;
            ApprovedCount = approvedCount;
            ResolvedCount = resolvedCount;
            Entries = entries ?? Array.Empty<ClashReportEntry>();
        }

        public string Name { get; }
        public string TestType { get; }
        public string TestTypeXml { get; }
        public string Status { get; }
        public string StatusXml { get; }
        public double Tolerance { get; }
        public double ToleranceMm { get; }
        public bool MergeComposites { get; }
        public bool SelectionASelfIntersect { get; }
        public bool SelectionBSelfIntersect { get; }
        public DateTime? LastRun { get; }
        public int TotalCount { get; }
        public int NewCount { get; }
        public int ActiveCount { get; }
        public int ReviewedCount { get; }
        public int ApprovedCount { get; }
        public int ResolvedCount { get; }
        public IReadOnlyList<ClashReportEntry> Entries { get; }
    }

    public sealed class ClashReportData
    {
        public ClashReportData(
            string documentTitle,
            string documentFileName,
            string units,
            DateTime generatedAt,
            IReadOnlyList<ClashReportTest> tests)
        {
            DocumentTitle = string.IsNullOrWhiteSpace(documentTitle) ? "ClashManager" : documentTitle;
            DocumentFileName = documentFileName ?? string.Empty;
            Units = string.IsNullOrWhiteSpace(units) ? "m" : units;
            GeneratedAt = generatedAt;
            Tests = tests ?? Array.Empty<ClashReportTest>();
        }

        public string DocumentTitle { get; }
        public string DocumentFileName { get; }
        public string Units { get; }
        public DateTime GeneratedAt { get; }
        public IReadOnlyList<ClashReportTest> Tests { get; }
    }
}
