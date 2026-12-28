using System;
using System.Globalization;
using System.Windows.Data;

namespace ClashManager.View
{
    // A bracket cell: as many brackets as the row has, one (shown pale) when it has none.
    public sealed class BracketLabelConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            char bracket = ((string)parameter)[0];
            int count = value as int? ?? 0;
            // Counted past three: an Auto column grows with its content and never shrinks back.
            return count > 3 ? $"{bracket}×{count}" : new string(bracket, Math.Max(1, count));
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
