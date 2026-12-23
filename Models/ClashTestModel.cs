using System;
using System.Collections.Generic;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Helpers;


namespace ClashManager.Models
{
    public sealed class ClashTestModel
    {
        public Guid TestId { get; }
        public string DisplayName { get; }
        public ClashTestStatus Status { get; }
        public int ResultCount { get; }

        // Reads and writes the shared set, so the choice survives the list being rebuilt.
        public bool IsInReport
        {
            get => !_excludedFromReport.Contains(DisplayName);
            set
            {
                if (value)
                {
                    _excludedFromReport.Remove(DisplayName);
                }
                else
                {
                    _excludedFromReport.Add(DisplayName);
                }
            }
        }

        private readonly ISet<string> _excludedFromReport;

        // A test the next export will create; the document does not have it yet.
        internal ClashTestModel(string displayName, ISet<string> excludedFromReport)
        {
            _excludedFromReport = excludedFromReport;
            DisplayName = displayName;
            Status = ClashTestStatus.New;
        }

        internal ClashTestModel(ClashTest test, ISet<string> excludedFromReport)
        {
            _excludedFromReport = excludedFromReport;
            TestId = test.Guid;
            DisplayName = test.DisplayName;
            Status = test.Status;
            ResultCount = ClashDetectHelpers.CountClashResults(test);
        }
    }
}
