using ClashManager.Models;
using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Data;

namespace ClashManager.View
{
    public sealed class DisciplineNameConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is CollectionViewGroup group && group.Name is Discipline groupDiscipline)
            {
                int fileCount = group.Items.OfType<ItemFileModel>()
                    .Select(item => string.IsNullOrEmpty(item.FilePath) ? item.Key.Model.ToString() : item.FilePath)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count();
                return string.Format(culture, "{0} ({1})", DisciplineNames.GetDisplayName(groupDiscipline), fileCount);
            }

            return value is Discipline discipline ? DisciplineNames.GetDisplayName(discipline) : value;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return DependencyProperty.UnsetValue;
        }
    }
}
