using Autodesk.Navisworks.Api;
using ClashManager.Helpers;
using ClashManager.ViewModels;
using System;
using System.Collections.Generic;


namespace ClashManager.Models
{
    public sealed class ConditionModel : ViewModelBase, IExpressionRow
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


        // The «(» before the row and the «)» after it.
        private int openBrackets;
        public int OpenBrackets
        {
            get => openBrackets;
            set
            {
                openBrackets = Math.Max(0, value);
                OnPropertyChanged(nameof(OpenBrackets));
            }
        }


        private int closeBrackets;
        public int CloseBrackets
        {
            get => closeBrackets;
            set
            {
                closeBrackets = Math.Max(0, value);
                OnPropertyChanged(nameof(CloseBrackets));
            }
        }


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
                OpenBrackets = OpenBrackets,
                CloseBrackets = CloseBrackets,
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
