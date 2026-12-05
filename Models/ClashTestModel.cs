using System;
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

        internal ClashTestModel(ClashTest test)
        {
            TestId = test.Guid;
            DisplayName = test.DisplayName;
            Status = test.Status;
            ResultCount = ClashDetectHelpers.CountClashResults(test);
        }
    }
}
