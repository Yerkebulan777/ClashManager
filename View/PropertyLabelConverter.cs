using Autodesk.Navisworks.Api;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace ClashManager.View
{
    // Each condition filters its own view of the shared properties.
    public sealed class PropertyViewConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is IList properties ? new ListCollectionView(properties) : null;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => DependencyProperty.UnsetValue;
    }

    // The property list label: the display name, plus the internal name when several properties share the display name
    // (the same Revit parameter in different parameter groups, or different parameters both shown as "Имя").
    public sealed class PropertyLabelConverter : IValueConverter
    {
        public HashSet<string> AmbiguousDisplayNames { get; set; } = new HashSet<string>();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (!(value is DataProperty property))
            {
                return value;
            }

            return AmbiguousDisplayNames.Contains(property.DisplayName) ? $"{property.DisplayName} · {property.Name}" : property.DisplayName;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return DependencyProperty.UnsetValue;
        }
    }
}
