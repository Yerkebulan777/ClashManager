using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Helpers;
using System;


namespace ClashManager.Models
{
    public sealed class ClashTestModel
    {
        public Guid Guid { get; }
        public string DisplayName { get; }
        public double ToleranceMm { get; }
        public ClashTestStatus Status { get; }
        public int ResultCount { get; }
        public DateTime? LastRun { get; }

        internal ClashTestModel(ClashTest test, double toMillimeters)
        {
            Guid = test.Guid;
            DisplayName = test.DisplayName;
            ToleranceMm = test.Tolerance * toMillimeters;
            Status = test.Status;
            ResultCount = ClashDetectHelpers.CountClashResults(test);
            LastRun = test.LastRun;
        }
    }
}
