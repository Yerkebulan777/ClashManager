using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ClashManager.Helpers
{
    public sealed class XmlClashReportExporter : IClashReportExporter
    {
        private static readonly XNamespace XsiNamespace = "http://www.w3.org/2001/XMLSchema-instance";

        public ClashExportFormat Format => ClashExportFormat.Xml;
        public string Filter => "XML-отчёт Navisworks (*.xml)|*.xml";
        public string DefaultExtension => ".xml";

        public void Export(ClashReportData report, string filePath)
        {
            if (report == null)
            {
                throw new ArgumentNullException(nameof(report));
            }

            XDocument document = BuildDocument(report);
            ClashReportFileWriter.EnsureDirectory(filePath);

            XmlWriterSettings settings = new XmlWriterSettings
            {
                Encoding = new UTF8Encoding(false),
                Indent = true,
                IndentChars = "  "
            };

            using (XmlWriter writer = XmlWriter.Create(filePath, settings))
            {
                document.Save(writer);
            }
        }

        public static XDocument BuildDocument(ClashReportData report)
        {
            if (report == null)
            {
                throw new ArgumentNullException(nameof(report));
            }

            string documentTitle = SanitizeXml(report.DocumentTitle);
            string documentFileName = SanitizeXml(report.DocumentFileName);
            string fileNameOnly = string.IsNullOrEmpty(documentFileName)
                ? documentTitle
                : Path.GetFileName(documentFileName);
            string units = SanitizeXml(report.Units);

            bool includeSourceFileSmartTag = EnumerateEntries(report).Any(EntryHasSourceFile);
            bool includePriority = EnumerateEntries(report).Any(entry => entry.Priority != 0);

            XElement clashTestsElement = new XElement("clashtests");
            foreach (ClashReportTest test in report.Tests)
            {
                clashTestsElement.Add(BuildClashTestElement(test, includeSourceFileSmartTag, includePriority));
            }

            XElement batchTestElement = new XElement(
                "batchtest",
                new XAttribute("name", documentTitle),
                new XAttribute("internal_name", documentTitle),
                new XAttribute("units", units),
                clashTestsElement,
                new XElement("selectionsets"));

            XElement exchangeElement = new XElement(
                "exchange",
                new XAttribute(XNamespace.Xmlns + "xsi", XsiNamespace),
                new XAttribute("units", units),
                new XAttribute("filename", fileNameOnly),
                new XAttribute("filepath", documentFileName),
                batchTestElement);

            return new XDocument(new XDeclaration("1.0", "utf-8", null), exchangeElement);
        }

        private static XElement BuildClashTestElement(ClashReportTest test, bool includeSourceFileSmartTag, bool includePriority)
        {
            XElement clashResultsElement = new XElement("clashresults");
            foreach (ClashReportEntry entry in test.Entries)
            {
                if (entry is ClashReportGroup group)
                {
                    clashResultsElement.Add(BuildClashGroupElement(group, includeSourceFileSmartTag, includePriority));
                }
                else if (entry is ClashReportResult result)
                {
                    clashResultsElement.Add(BuildClashResultElement(result, includeSourceFileSmartTag, includePriority));
                }
            }

            return new XElement(
                "clashtest",
                new XAttribute("name", SanitizeXml(test.Name)),
                new XAttribute("test_type", SanitizeXml(test.TestTypeXml)),
                new XAttribute("status", SanitizeXml(test.StatusXml)),
                new XAttribute("tolerance", FormatDouble(test.Tolerance)),
                new XAttribute("merge_composites", test.MergeComposites ? "1" : "0"),
                new XElement("linkage", new XAttribute("mode", "none")),
                new XElement("left",
                    new XElement("clashselection",
                        new XAttribute("selfintersect", test.SelectionASelfIntersect ? "1" : "0"),
                        new XAttribute("primtypes", "1"))),
                new XElement("right",
                    new XElement("clashselection",
                        new XAttribute("selfintersect", test.SelectionBSelfIntersect ? "1" : "0"),
                        new XAttribute("primtypes", "1"))),
                new XElement("rules"),
                new XElement("summary",
                    new XAttribute("total", test.TotalCount),
                    new XAttribute("new", test.NewCount),
                    new XAttribute("active", test.ActiveCount),
                    new XAttribute("reviewed", test.ReviewedCount),
                    new XAttribute("approved", test.ApprovedCount),
                    new XAttribute("resolved", test.ResolvedCount),
                    new XElement("testtype", SanitizeXml(test.TestType)),
                    new XElement("teststatus", SanitizeXml(test.Status))),
                clashResultsElement);
        }

        private static XElement BuildClashGroupElement(ClashReportGroup group, bool includeSourceFileSmartTag, bool includePriority)
        {
            XElement element = new XElement(
                "clashgroup",
                new XAttribute("name", SanitizeXml(group.Name)),
                new XAttribute("guid", group.Guid.ToString("D")),
                new XAttribute("status", group.Status.ToString().ToLowerInvariant()),
                new XAttribute("distance", FormatDouble(group.Distance)));

            AppendCommonEntryElements(element, group, includePriority);

            element.Add(new XElement(
                "clashobjects",
                BuildClashObjectElement(group.Item1, includeSourceFileSmartTag),
                BuildClashObjectElement(group.Item2, includeSourceFileSmartTag)));

            XElement nestedResults = new XElement("clashresults");
            foreach (ClashReportResult child in group.Results)
            {
                nestedResults.Add(BuildClashResultElement(child, includeSourceFileSmartTag, includePriority));
            }

            element.Add(nestedResults);
            return element;
        }

        private static XElement BuildClashResultElement(ClashReportResult result, bool includeSourceFileSmartTag, bool includePriority)
        {
            XElement element = new XElement(
                "clashresult",
                new XAttribute("name", SanitizeXml(result.Name)),
                new XAttribute("guid", result.Guid.ToString("D")),
                new XAttribute("status", result.Status.ToString().ToLowerInvariant()),
                new XAttribute("distance", FormatDouble(result.Distance)));

            if (!string.IsNullOrEmpty(result.ParentGroupName))
            {
                element.Add(new XElement("parentgroup", SanitizeXml(result.ParentGroupName)));
            }

            AppendCommonEntryElements(element, result, includePriority);

            element.Add(new XElement(
                "clashobjects",
                BuildClashObjectElement(result.Item1, includeSourceFileSmartTag),
                BuildClashObjectElement(result.Item2, includeSourceFileSmartTag)));

            return element;
        }

        private static void AppendCommonEntryElements(XElement target, ClashReportEntry entry, bool includePriority)
        {
            target.Add(new XElement("resultstatus", FormatStatusRussian(entry.Status)));

            if (!string.IsNullOrEmpty(entry.GridLocation))
            {
                target.Add(new XElement("gridlocation", SanitizeXml(entry.GridLocation)));
            }

            if (!string.IsNullOrEmpty(entry.Description))
            {
                target.Add(new XElement("description", SanitizeXml(entry.Description)));
            }

            if (includePriority)
            {
                target.Add(new XElement("priority", entry.Priority));
            }

            if (entry.CreatedTime.HasValue)
            {
                target.Add(new XElement("createddate", BuildDateElement(entry.CreatedTime.Value)));
            }

            if (!string.IsNullOrEmpty(entry.AssignedTo))
            {
                target.Add(new XElement("assignedto", SanitizeXml(entry.AssignedTo)));
            }

            if (entry.ApprovedTime.HasValue)
            {
                target.Add(new XElement("approveddate", BuildDateElement(entry.ApprovedTime.Value)));
            }

            if (!string.IsNullOrEmpty(entry.ApprovedBy))
            {
                target.Add(new XElement("approvedby", SanitizeXml(entry.ApprovedBy)));
            }

            if (entry.ResolvedTime.HasValue)
            {
                target.Add(new XElement("resolveddate", BuildDateElement(entry.ResolvedTime.Value)));
            }

            if (!string.IsNullOrEmpty(entry.ResolvedBy))
            {
                target.Add(new XElement("resolvedby", SanitizeXml(entry.ResolvedBy)));
            }

            if (entry.Center.HasValue)
            {
                ClashPoint3D point = entry.Center.Value;
                target.Add(new XElement(
                    "clashpoint",
                    new XElement("pos3f",
                        new XAttribute("x", FormatDouble(point.X)),
                        new XAttribute("y", FormatDouble(point.Y)),
                        new XAttribute("z", FormatDouble(point.Z)))));
            }

            if (entry.Comments.Count > 0)
            {
                XElement commentsElement = new XElement("comments");
                foreach (ClashReportComment comment in entry.Comments)
                {
                    XElement commentElement = new XElement(
                        "comment",
                        new XAttribute("id", comment.Id),
                        new XElement("user", SanitizeXml(comment.User)));
                    if (comment.CreatedTime.HasValue)
                    {
                        commentElement.Add(new XElement("createddate", BuildDateElement(comment.CreatedTime.Value)));
                    }

                    commentElement.Add(new XElement("body", SanitizeXml(comment.Body)));
                    commentsElement.Add(commentElement);
                }

                target.Add(commentsElement);
            }
        }

        private static XElement BuildClashObjectElement(ClashReportObject obj, bool includeSourceFileSmartTag)
        {
            XElement pathLink = new XElement("pathlink");
            foreach (string node in obj.PathNodes)
            {
                pathLink.Add(new XElement("node", SanitizeXml(node)));
            }

            XElement clashObject = new XElement(
                "clashobject",
                new XElement("objectattribute",
                    new XElement("name", SanitizeXml(obj.ElementIdLabel)),
                    new XElement("value", SanitizeXml(obj.ElementId))),
                new XElement("layer", SanitizeXml(obj.Layer)),
                pathLink);

            if (includeSourceFileSmartTag)
            {
                clashObject.Add(new XElement(
                    "smarttags",
                    new XElement("smarttag",
                        new XElement("name", "Файл-источник"),
                        new XElement("value", SanitizeXml(obj.SourceFile)))));
            }

            return clashObject;
        }

        private static IEnumerable<ClashReportEntry> EnumerateEntries(ClashReportData report)
        {
            foreach (ClashReportTest test in report.Tests)
            {
                foreach (ClashReportEntry entry in test.Entries)
                {
                    yield return entry;
                    if (entry is ClashReportGroup group)
                    {
                        foreach (ClashReportResult child in group.Results)
                        {
                            yield return child;
                        }
                    }
                }
            }
        }

        private static bool EntryHasSourceFile(ClashReportEntry entry)
        {
            if (entry is ClashReportResult result)
            {
                return !string.IsNullOrEmpty(result.Item1.SourceFile) || !string.IsNullOrEmpty(result.Item2.SourceFile);
            }

            if (entry is ClashReportGroup group)
            {
                return !string.IsNullOrEmpty(group.Item1.SourceFile) || !string.IsNullOrEmpty(group.Item2.SourceFile);
            }

            return false;
        }

        private static string SanitizeXml(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            StringBuilder sb = null;
            for (int i = 0; i < value.Length; i++)
            {
                char ch = value[i];
                if (XmlConvert.IsXmlChar(ch))
                {
                    sb?.Append(ch);
                }
                else if (char.IsSurrogatePair(value, i))
                {
                    sb?.Append(ch).Append(value[i + 1]);
                    i++;
                }
                else if (sb == null)
                {
                    sb = new StringBuilder(value.Length);
                    sb.Append(value, 0, i);
                }
            }

            return sb != null ? sb.ToString() : value;
        }

        private static XElement BuildDateElement(DateTime value)
        {
            return new XElement(
                "date",
                new XAttribute("year", value.Year),
                new XAttribute("month", value.Month),
                new XAttribute("day", value.Day),
                new XAttribute("hour", value.Hour),
                new XAttribute("minute", value.Minute),
                new XAttribute("second", value.Second));
        }

        private static string FormatDouble(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                return "0";
            }

            return value.ToString("0.######", CultureInfo.InvariantCulture);
        }

        private static string FormatStatusRussian(ClashItemStatus status)
        {
            switch (status)
            {
                case ClashItemStatus.New:
                    return "Новый";
                case ClashItemStatus.Active:
                    return "Активн.";
                case ClashItemStatus.Reviewed:
                    return "Проанализировано";
                case ClashItemStatus.Approved:
                    return "Подтверждено";
                case ClashItemStatus.Resolved:
                    return "Исправлено";
                default:
                    return status.ToString();
            }
        }
    }
}
