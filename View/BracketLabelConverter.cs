using System;
using System.Globalization;
using System.Windows.Data;

namespace ClashManager.View
{
    // A bracket cell: as many brackets as the row has, one (shown pale) when it has none.
    public sealed class BracketLabelConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => new string(((string)parameter)[0], Math.Max(1, value as int? ?? 0));

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
