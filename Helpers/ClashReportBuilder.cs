using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ClashManager.Helpers
{
    public static class ClashReportBuilder
    {
        private static readonly (string CategoryName, string PropertyName, string FallbackLabel)[] ElementIdSources =
        {
            (PropertyCategoryNames.RevitElementId, DataPropertyNames.RevitElementIdValue, "ID объекта"),
            (PropertyCategoryNames.AutoCadEntityHandle, DataPropertyNames.AutoCadEntityHandleValue, "Entity Handle"),
            (PropertyCategoryNames.MicrostationElementId, DataPropertyNames.MicrostationElementIdValue, "Element ID")
        };

        public static ClashReportData Build(Document doc)
        {
            return Build(doc, true);
        }

        public static ClashReportData BuildSummary(Document doc)
        {
            return Build(doc, false);
        }

        private static ClashReportData Build(Document doc, bool includeEntries)
        {
            if (doc == null)
            {
                throw new ArgumentNullException(nameof(doc));
            }

            string fileName = ExportHelpers.GetDocumentFilePath(doc);
            string title = Path.GetFileNameWithoutExtension(fileName);
            if (string.IsNullOrWhiteSpace(title))
            {
                title = "ClashManager";
            }

            Units docUnits = doc.Units;
            string unitsLabel = GetUnitsLabel(docUnits);
            double toMm = UnitConversion.ScaleFactor(docUnits, Units.Millimeters);
            GridSystem gridSystem = includeEntries ? doc.Grids?.ActiveSystem : null;
            if (gridSystem != null && gridSystem.IsDisposed)
            {
                gridSystem = null;
            }

            List<ClashReportTest> tests = new List<ClashReportTest>();
            DocumentClashTests clashData = doc.GetClash()?.TestsData;
            if (clashData != null)
            {
                foreach (ClashTest test in clashData.Tests.OfType<ClashTest>())
                {
                    if (test.IsDisposed)
                    {
                        continue;
                    }

                    tests.Add(BuildTest(test, toMm, gridSystem, includeEntries));
                }
            }

            return new ClashReportData(
                title,
                fileName,
                unitsLabel,
                DateTime.Now,
                tests);
        }

        private static ClashReportTest BuildTest(ClashTest test, double toMm, GridSystem gridSystem, bool includeEntries)
        {
            List<ClashReportEntry> entries = includeEntries ? new List<ClashReportEntry>() : null;
            int[] counts = new int[5];

            if (test.Children != null)
            {
                foreach (SavedItem child in test.Children)
                {
                    if (child == null || child.IsDisposed)
                    {
                        continue;
                    }

                    if (child is ClashResultGroup group)
                    {
                        List<ClashReportResult> groupResults = includeEntries ? new List<ClashReportResult>() : null;
                        foreach (ClashResult subResult in ClashDetectHelpers.EnumerateClashResults(group))
                        {
                            if (subResult == null || subResult.IsDisposed)
                            {
                                continue;
                            }

                            if (includeEntries)
                            {
                                ClashReportResult built = BuildResult(subResult, group.DisplayName, gridSystem);
                                groupResults.Add(built);
                                counts[(int)built.Status]++;
                            }
                            else
                            {
                                counts[(int)MapStatus(subResult.Status)]++;
                            }
                        }

                        if (!includeEntries)
                        {
                            continue;
                        }

                        ClashPoint3D? groupCenter = ToNullablePoint(group.Center);
                        ClashResult rep = group.RepresentativeResult;
                        ClashReportObject repItem1;
                        ClashReportObject repItem2;
                        if (rep != null && !rep.IsDisposed)
                        {
                            repItem1 = BuildObject(rep.Item1, rep.CompositeItem1);
                            repItem2 = BuildObject(rep.Item2, rep.CompositeItem2);
                        }
                        else if (groupResults.Count > 0)
                        {
                            repItem1 = groupResults[0].Item1;
                            repItem2 = groupResults[0].Item2;
                        }
                        else
                        {
                            repItem1 = ClashReportObject.Empty;
                            repItem2 = ClashReportObject.Empty;
                        }

                        entries.Add(new ClashReportGroup(
                            group.Guid,
                            group.DisplayName,
                            MapStatus(group.Status),
                            group.Distance,
                            ResolveGridLocation(gridSystem, group.Center, groupCenter),
                            group.Description,
                            group.Priority,
                            group.CreatedTimeVaries ? null : group.CreatedTime,
                            group.AssignedToVaries ? string.Empty : GetAssigneeName(group.AssignedTo),
                            group.ApprovedTimeVaries ? null : group.ApprovedTime,
                            group.ApprovedByVaries ? string.Empty : GetAssigneeName(group.ApprovedBy),
                            group.ResolvedTimeVaries ? null : group.ResolvedTime,
                            group.ResolvedByVaries ? string.Empty : GetAssigneeName(group.ResolvedBy),
                            groupCenter,
                            groupResults,
                            BuildComments(group.Comments),
                            repItem1,
                            repItem2));
                    }
                    else if (child is ClashResult result)
                    {
                        if (includeEntries)
                        {
                            ClashReportResult built = BuildResult(result, null, gridSystem);
                            entries.Add(built);
                            counts[(int)built.Status]++;
                        }
                        else
                        {
                            counts[(int)MapStatus(result.Status)]++;
                        }
                    }
                }
            }

            return new ClashReportTest(
                test.DisplayName,
                FormatTestType(test.TestType),
                FormatTestTypeXml(test.TestType),
                FormatTestStatus(test.Status),
                test.Status.ToString().ToLowerInvariant(),
                test.Tolerance,
                test.Tolerance * toMm,
                includeEntries && test.MergeComposites,
                includeEntries && test.SelectionA != null && test.SelectionA.SelfIntersect,
                includeEntries && test.SelectionB != null && test.SelectionB.SelfIntersect,
                test.LastRun,
                counts.Sum(),
                counts[(int)ClashItemStatus.New],
                counts[(int)ClashItemStatus.Active],
                counts[(int)ClashItemStatus.Reviewed],
                counts[(int)ClashItemStatus.Approved],
                counts[(int)ClashItemStatus.Resolved],
                entries ?? (IReadOnlyList<ClashReportEntry>)Array.Empty<ClashReportEntry>());
        }

        private static ClashReportResult BuildResult(ClashResult result, string parentGroupName, GridSystem gridSystem)
        {
            ClashPoint3D? center = ToNullablePoint(result.Center);
            return new ClashReportResult(
                result.Guid,
                result.DisplayName,
                parentGroupName,
                MapStatus(result.Status),
                result.Distance,
                ResolveGridLocation(gridSystem, result.Center, center),
                result.Description,
                result.Priority,
                result.CreatedTime,
                GetAssigneeName(result.AssignedTo),
                result.ApprovedTime,
                GetAssigneeName(result.ApprovedBy),
                result.ResolvedTime,
                GetAssigneeName(result.ResolvedBy),
                center,
                BuildObject(result.Item1, result.CompositeItem1),
                BuildObject(result.Item2, result.CompositeItem2),
                BuildComments(result.Comments));
        }

        private static ClashReportObject BuildObject(ModelItem item, ModelItem compositeItem)
        {
            ModelItem primaryItem = item != null && !item.IsDisposed
                ? item
                : (compositeItem != null && !compositeItem.IsDisposed ? compositeItem : null);
            if (primaryItem == null)
            {
                return ClashReportObject.Empty;
            }

            ModelItem validComposite = compositeItem != null && !compositeItem.IsDisposed ? compositeItem : null;

            string layer = string.Empty;
            string sourceFile = string.Empty;
            string nearestDisplayName = string.Empty;
            List<string> pathNodes = new List<string>();

            foreach (ModelItem ancestor in primaryItem.AncestorsAndSelf)
            {
                if (ancestor == null || ancestor.IsDisposed)
                {
                    continue;
                }

                if (string.IsNullOrEmpty(nearestDisplayName) && !string.IsNullOrEmpty(ancestor.DisplayName))
                {
                    nearestDisplayName = ancestor.DisplayName;
                }

                if (string.IsNullOrEmpty(layer) && ancestor.IsLayer)
                {
                    layer = ancestor.DisplayName ?? string.Empty;
                }

                if (string.IsNullOrEmpty(sourceFile) && ancestor.HasModel && ancestor.Model != null)
                {
                    string modelPath = !string.IsNullOrEmpty(ancestor.Model.SourceFileName)
                        ? ancestor.Model.SourceFileName
                        : ancestor.Model.FileName;
                    sourceFile = !string.IsNullOrEmpty(modelPath) ? Path.GetFileName(modelPath) : (ancestor.DisplayName ?? string.Empty);
                }

                if (!string.IsNullOrEmpty(ancestor.DisplayName))
                {
                    pathNodes.Add(ancestor.DisplayName);
                }
            }

            pathNodes.Reverse();

            TryExtractElementIdentifier(primaryItem, validComposite, out string elementIdLabel, out string elementId);

            string name = !string.IsNullOrEmpty(primaryItem.DisplayName)
                ? primaryItem.DisplayName
                : (!string.IsNullOrEmpty(validComposite?.DisplayName)
                    ? validComposite.DisplayName
                    : (!string.IsNullOrEmpty(nearestDisplayName)
                        ? nearestDisplayName
                        : (primaryItem.ClassDisplayName ?? string.Empty)));

            string itemType = !string.IsNullOrEmpty(primaryItem.ClassDisplayName)
                ? primaryItem.ClassDisplayName
                : (validComposite?.ClassDisplayName ?? string.Empty);

            return new ClashReportObject(elementId, name, layer, sourceFile, pathNodes, elementIdLabel, itemType);
        }

        private static void TryExtractElementIdentifier(
            ModelItem primaryItem,
            ModelItem validComposite,
            out string label,
            out string value)
        {
            Guid fallbackGuid = Guid.Empty;

            if (validComposite != null && !validComposite.IsDisposed)
            {
                if (TryReadCadOrRevitId(validComposite, out label, out value))
                {
                    return;
                }

                if (validComposite.InstanceGuid != Guid.Empty)
                {
                    fallbackGuid = validComposite.InstanceGuid;
                }
            }

            if (primaryItem != null && !primaryItem.IsDisposed)
            {
                foreach (ModelItem ancestor in primaryItem.AncestorsAndSelf)
                {
                    if (ancestor == null || ancestor.IsDisposed)
                    {
                        continue;
                    }

                    if (TryReadCadOrRevitId(ancestor, out label, out value))
                    {
                        return;
                    }

                    if (fallbackGuid == Guid.Empty && ancestor.InstanceGuid != Guid.Empty)
                    {
                        fallbackGuid = ancestor.InstanceGuid;
                    }
                }
            }

            label = "GUID";
            value = fallbackGuid != Guid.Empty ? fallbackGuid.ToString("D") : string.Empty;
        }

        private static bool TryReadCadOrRevitId(ModelItem candidate, out string label, out string value)
        {
            PropertyCategoryCollection categories = candidate.PropertyCategories;
            if (categories != null)
            {
                foreach ((string CategoryName, string PropertyName, string FallbackLabel) source in ElementIdSources)
                {
                    DataProperty property = categories.FindPropertyByName(source.CategoryName, source.PropertyName);
                    if (property != null && property.Value != null)
                    {
                        string displayValue;
                        try
                        {
                            displayValue = property.Value.ToDisplayString();
                        }
                        catch
                        {
                            displayValue = string.Empty;
                        }

                        if (!string.IsNullOrWhiteSpace(displayValue))
                        {
                            label = !string.IsNullOrWhiteSpace(property.DisplayName)
                                ? property.DisplayName
                                : source.FallbackLabel;
                            value = displayValue;
                            return true;
                        }
                    }
                }
            }

            label = null;
            value = null;
            return false;
        }

        private static IReadOnlyList<ClashReportComment> BuildComments(CommentCollection comments)
        {
            if (comments == null || comments.Count == 0)
            {
                return Array.Empty<ClashReportComment>();
            }

            List<ClashReportComment> list = new List<ClashReportComment>(comments.Count);
            foreach (Comment comment in comments)
            {
                if (comment != null && !comment.IsDisposed)
                {
                    list.Add(new ClashReportComment(comment.Id, comment.Author, comment.CreationDate, comment.Body));
                }
            }

            return list;
        }

        private static string GetAssigneeName(Assignee assignee)
        {
            if (assignee == null || assignee.IsDisposed || !assignee.Assigned)
            {
                return string.Empty;
            }

            return assignee.DisplayName ?? string.Empty;
        }

        private static ClashPoint3D? ToNullablePoint(Point3D point)
        {
            if (point == null || point.IsDisposed)
            {
                return null;
            }

            if (double.IsNaN(point.X) || double.IsNaN(point.Y) || double.IsNaN(point.Z)
                || double.IsInfinity(point.X) || double.IsInfinity(point.Y) || double.IsInfinity(point.Z))
            {
                return null;
            }

            return new ClashPoint3D(point.X, point.Y, point.Z);
        }

        private static string ResolveGridLocation(GridSystem gridSystem, Point3D rawPoint, ClashPoint3D? validPoint)
        {
            if (gridSystem == null || gridSystem.IsDisposed || rawPoint == null || rawPoint.IsDisposed || !validPoint.HasValue)
            {
                return string.Empty;
            }

            try
            {
                GridIntersection intersection = gridSystem.ClosestIntersection(rawPoint);
                if (intersection == null)
                {
                    return string.Empty;
                }

                string intersectionName = intersection.DisplayName ?? string.Empty;
                string levelName = intersection.Level?.DisplayName ?? string.Empty;
                if (!string.IsNullOrEmpty(intersectionName) && !string.IsNullOrEmpty(levelName))
                {
                    return $"{intersectionName} : {levelName}";
                }

                return !string.IsNullOrEmpty(intersectionName) ? intersectionName : levelName;
            }
            catch (Exception ex)
            {
                LogManager.Debug(nameof(ClashReportBuilder), $"Failed to resolve grid intersection: {ex.Message}");
                return string.Empty;
            }
        }

        private static ClashItemStatus MapStatus(ClashResultStatus status)
        {
            switch (status)
            {
                case ClashResultStatus.New:
                    return ClashItemStatus.New;
                case ClashResultStatus.Active:
                    return ClashItemStatus.Active;
                case ClashResultStatus.Reviewed:
                    return ClashItemStatus.Reviewed;
                case ClashResultStatus.Approved:
                    return ClashItemStatus.Approved;
                case ClashResultStatus.Resolved:
                    return ClashItemStatus.Resolved;
                default:
                    return ClashItemStatus.New;
            }
        }

        private static string FormatTestType(ClashTestType testType)
        {
            switch (testType)
            {
                case ClashTestType.Hard:
                    return "По пересечению";
                case ClashTestType.HardConservative:
                    return "По пересечению (консервативный)";
                case ClashTestType.Clearance:
                    return "По зазору";
                case ClashTestType.Duplicate:
                    return "Дубликаты";
                case ClashTestType.Custom:
                    return "Пользовательский";
                default:
                    return testType.ToString();
            }
        }

        private static string FormatTestTypeXml(ClashTestType testType)
        {
            switch (testType)
            {
                case ClashTestType.Hard:
                    return "hard";
                case ClashTestType.HardConservative:
                    return "hard_conservative";
                case ClashTestType.Clearance:
                    return "clearance";
                case ClashTestType.Duplicate:
                    return "duplicate";
                case ClashTestType.Custom:
                    return "custom";
                default:
                    return testType.ToString().ToLowerInvariant();
            }
        }

        private static string FormatTestStatus(ClashTestStatus status)
        {
            switch (status)
            {
                case ClashTestStatus.New:
                    return "Создать";
                case ClashTestStatus.Old:
                    return "Устаревшая";
                case ClashTestStatus.Partial:
                    return "Частично";
                case ClashTestStatus.Complete:
                    return "ОК";
                default:
                    return status.ToString();
            }
        }

        private static string GetUnitsLabel(Units units)
        {
            switch (units)
            {
                case Units.Meters:
                    return "m";
                case Units.Centimeters:
                    return "cm";
                case Units.Millimeters:
                    return "mm";
                case Units.Feet:
                    return "ft";
                case Units.Inches:
                    return "in";
                case Units.Yards:
                    return "yd";
                case Units.Kilometers:
                    return "km";
                case Units.Miles:
                    return "mi";
                case Units.Micrometers:
                    return "um";
                case Units.Mils:
                    return "mil";
                case Units.Microinches:
                    return "uin";
                default:
                    return "m";
            }
        }
    }
}
