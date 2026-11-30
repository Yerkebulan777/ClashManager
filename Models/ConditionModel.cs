using Autodesk.Navisworks.Api;
using ClashManager.ViewModels;
using System.Collections.Generic;


namespace ClashManager.Models
{
    internal sealed class ConditionModel : ViewModelBase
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


        internal bool IsValidCondition()
        {
            return !string.IsNullOrEmpty(searchValue)
                && !string.IsNullOrEmpty(propertyName)
                && condition != SearchConditionComparison.None;
        }


        internal DataProperty GetDataProperty(List<DataProperty> dataProperties)
        {
            DataProperty resultProperty = null;

            if (dataProperties != null)
            {
                foreach (DataProperty propData in dataProperties)
                {
                    if (SelectedDataPropertyName == propData.Name)
                    {
                        resultProperty = propData;
                    }
                }
            }

            return resultProperty;
        }


    }

}
