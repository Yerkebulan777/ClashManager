using Autodesk.Navisworks.Api;
using ClashManager.ViewModels;
using System.Collections.Generic;


namespace ClashManager.Models
{
    public sealed class ConditionModel : ViewModelBase
    {

        private SearchConditionComparison condition = SearchConditionComparison.None;
        public SearchConditionComparison SearchConditionComparison
        {
            get => condition;
            set
            {
                condition = value;
                OnPropertyChanged(nameof(SearchConditionComparison));
            }
        }


        private List<SearchConditionComparison> searchConditionComparisonList;
        public List<SearchConditionComparison> SearchConditionComparisonList
        {
            get => searchConditionComparisonList;
            set
            {
                searchConditionComparisonList = value;
                OnPropertyChanged(nameof(SearchConditionComparisonList));
            }
        }


        private string propertyName;
        public string SelectedDataPropertyName
        {
            get => propertyName;
            set
            {
                propertyName = value;
                OnPropertyChanged(nameof(SelectedDataPropertyName));
            }
        }


        private string searchValue;
        public string ConditionValue
        {
            get => searchValue;
            set
            {
                searchValue = value;
                OnPropertyChanged(nameof(ConditionValue));
            }
        }


        // Starts a new OR group: the row is alternative to the rows above it. Ignored on the first row.
        private bool orWithPrevious;
        public bool OrWithPrevious
        {
            get => orWithPrevious;
            set
            {
                orWithPrevious = value;
                OnPropertyChanged(nameof(OrWithPrevious));
            }
        }


        // Set by the XML import on the first row of a set: while joined by OR it is never bracketed with the row above.
        public bool StartsImportedGroup { get; set; }


        public VariantDataType SavedValueType { get; set; }


        // UI state, never saved: the text typed into the value box, or null after its arrow, which offers every value
        // of the property. A typed query also narrows the values by the other rows.
        internal string TypedQuery { get; set; }

        internal ConditionModel Copy()
        {
            return new ConditionModel
            {
                SelectedDataPropertyName = SelectedDataPropertyName,
                SearchConditionComparison = SearchConditionComparison,
                ConditionValue = ConditionValue,
                OrWithPrevious = OrWithPrevious,
                StartsImportedGroup = StartsImportedGroup,
                SavedValueType = SavedValueType
            };
        }

        internal bool IsValidCondition()
        {
            return !string.IsNullOrEmpty(searchValue)
                && !string.IsNullOrEmpty(propertyName)
                && condition != SearchConditionComparison.None;
        }


    }

}
