using System.Collections.Generic;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Helpers;
using ClashManager.ViewModels;


namespace ClashManager.Models
{
    public sealed class ClashTestModel : ViewModelBase
    {
        public string DisplayName { get; }
        public ClashTestStatus Status { get; }
        public int ResultCount { get; }

        private bool isIncluded;

        // Notify only rows whose saved state changed, including edits from another window.
        public bool IsIncluded
        {
            get => isIncluded;
            internal set
            {
                if (isIncluded != value)
                {
                    isIncluded = value;
                    OnPropertyChanged(nameof(IsIncluded));
                }
            }
        }

        // A test the next export will create; the document does not have it yet.
        internal ClashTestModel(string displayName, ISet<string> includedTests)
        {
            DisplayName = displayName;
            IsIncluded = includedTests.Contains(DisplayName);
            Status = ClashTestStatus.New;
        }

        internal ClashTestModel(ClashTest test, ISet<string> includedTests)
        {
            DisplayName = test.DisplayName;
            IsIncluded = includedTests.Contains(DisplayName);
            Status = test.Status;
            ResultCount = ClashDetectHelpers.CountClashResults(test);
        }
    }
}
