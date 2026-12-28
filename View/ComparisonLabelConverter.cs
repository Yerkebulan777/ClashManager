using Autodesk.Navisworks.Api;
using ClashManager.Models;
using System;
using System.Globalization;
using System.Windows.Data;

namespace ClashManager.View
{
    public sealed class ComparisonLabelConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value is SearchConditionComparison comparison ? Label(comparison) : value;
        }

        internal static string Label(SearchConditionComparison comparison)
        {
            switch (comparison)
            {
                case SearchConditionComparison.Equal: return "Равно";
                case SearchConditionComparison.NotEqual: return "Не равно";
                case SearchConditionComparison.DisplayStringContains: return "Содержит";
                case SearchConditionComparison.DisplayStringWildcard: return "По маске";
                default: return SearchPreset.ComparisonLabel(comparison.ToString());
            }
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
