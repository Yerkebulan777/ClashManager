using Autodesk.Navisworks.Api.Clash;
using ClashManager.Helpers;


namespace ClashManager.Models
{
    public sealed class ClashTestModel
    {
        public string DisplayName { get; }
        public ClashTestStatus Status { get; }
        public int ResultCount { get; }

        internal ClashTestModel(ClashTest test)
        {
            DisplayName = test.DisplayName;
            Status = test.Status;
            ResultCount = ClashDetectHelpers.CountClashResults(test);
        }
    }
}
