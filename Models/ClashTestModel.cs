using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Helpers;
using System;
using System.Linq;


namespace ClashManager.Models
{
    public sealed class ClashTestModel
    {
        public string DisplayName { get; }
        public double ToleranceMm { get; }
        public int ResultCount => ClashDetectHelpers.EnumerateClashResults(clashTest).Count();
        public DateTime? LastRun => clashTest.LastRun;

        private readonly ClashTest clashTest;

        internal ClashTestModel(ClashTest test, Units documentUnits)
        {
            ToleranceMm = test.Tolerance * UnitConversion.ScaleFactor(documentUnits, Units.Millimeters);
            DisplayName = test.DisplayName;
            clashTest = test;
        }
    }
}
