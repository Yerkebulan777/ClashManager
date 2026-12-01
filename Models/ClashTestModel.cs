using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Helpers;
using System;
using System.Linq;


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

        internal ClashTestModel(ClashTest test, Units documentUnits)
        {
            Guid = test.Guid;
            DisplayName = test.DisplayName;
            ToleranceMm = test.Tolerance * UnitConversion.ScaleFactor(documentUnits, Units.Millimeters);
            Status = test.Status;
            ResultCount = ClashDetectHelpers.EnumerateClashResults(test).Count();
            LastRun = test.LastRun;
        }
    }
}
