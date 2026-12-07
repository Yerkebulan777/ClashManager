using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ClashManager.Helpers
{
    // Counts the results of the document's clash tests: the summary the Excel report holds
    // and the native HTML/XML export pass filters by. Results are counted, never read in detail.
    public static class ClashReportBuilder
    {
        public static IReadOnlyList<ClashReportTest> Build(Document doc)
        {
            if (doc == null)
            {
                throw new ArgumentNullException(nameof(doc));
            }

            double toMm = UnitConversion.ScaleFactor(doc.Units, Units.Millimeters);
            List<ClashReportTest> tests = new List<ClashReportTest>();
            DocumentClashTests clashData = doc.GetClash()?.TestsData;
            if (clashData != null)
            {
                foreach (ClashTest test in clashData.Tests.OfType<ClashTest>())
                {
                    if (!test.IsDisposed)
                    {
                        tests.Add(BuildTest(test, toMm));
                    }
                }
            }

            return tests;
        }

        private static ClashReportTest BuildTest(ClashTest test, double toMm)
        {
            int[] counts = new int[Enum.GetValues(typeof(ClashItemStatus)).Length];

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
                        foreach (ClashResult subResult in ClashDetectHelpers.EnumerateClashResults(group))
                        {
                            if (subResult != null && !subResult.IsDisposed)
                            {
                                counts[(int)MapStatus(subResult.Status)]++;
                            }
                        }
                    }
                    else if (child is ClashResult result)
                    {
                        counts[(int)MapStatus(result.Status)]++;
                    }
                }
            }

            return new ClashReportTest(
                test.DisplayName,
                test.Tolerance * toMm,
                test.LastRun,
                counts.Sum(),
                counts[(int)ClashItemStatus.New],
                counts[(int)ClashItemStatus.Active],
                counts[(int)ClashItemStatus.Reviewed],
                counts[(int)ClashItemStatus.Approved],
                counts[(int)ClashItemStatus.Resolved])
            {
                TestId = test.Guid
            };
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
    }
}
