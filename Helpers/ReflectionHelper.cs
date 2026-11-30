using System.Reflection;
using System.Text;
using System.Windows;


namespace ClashManager.Helpers
{
    internal static class ReflectionHelper
    {
        public static void DisplayPropertyInfo<T>(object obj)
        {
            StringBuilder stringBuilder = new StringBuilder();

            foreach (PropertyInfo prop in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                _ = stringBuilder.AppendLine(string.Format("{0}: {1}", prop.Name, prop.GetValue(obj)).Trim());
            }

            _ = MessageBox.Show(stringBuilder.ToString());
        }
    }
}
