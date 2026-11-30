using System;
using System.Collections;
using System.Globalization;
using System.Linq;
using System.Windows.Data;


namespace ClashManager.Converters
{
    public class HasItemsToBooleanConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value is IEnumerable collection ? collection.Cast<object>().Any() : (object)false;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }

}
