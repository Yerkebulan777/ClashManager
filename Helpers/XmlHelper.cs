using ClashManager.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;
using System.Xml.Serialization;


namespace ClashManager.Helpers
{
    public static class XmlHelper
    {
        public static List<T> DeserializeFromFile<T>(string filePath)
        {
            if (!File.Exists(filePath))
            {
                return new List<T>();
            }

            try
            {
                XmlSerializer serializer = new XmlSerializer(typeof(List<T>));
                using (StreamReader reader = File.OpenText(filePath))
                {
                    return (List<T>)serializer.Deserialize(reader);
                }
            }
            catch (Exception ex)
            {
                _ = MessageBox.Show(ex.ToString());
                return new List<T>();
            }
        }


        internal static void SaveToFile<T>(List<T> models, string filePath)
        {
            string directoryPath = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directoryPath))
            {
                Directory.CreateDirectory(directoryPath);
            }

            string temporaryPath = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                XmlSerializer serializer = new XmlSerializer(typeof(List<T>));
                using (StreamWriter writer = new StreamWriter(temporaryPath))
                {
                    serializer.Serialize(writer, models);
                }

                if (File.Exists(filePath))
                {
                    File.Replace(temporaryPath, filePath, null);
                }
                else
                {
                    File.Move(temporaryPath, filePath);
                }
            }
            catch (Exception ex)
            {
                LogManager.Error(nameof(XmlHelper), $"Failed to serialize XML to '{filePath}'.", ex);
                _ = MessageBox.Show(ex.ToString());
            }
            finally
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    LogManager.Debug(nameof(XmlHelper), $"Failed to delete temporary XML file '{temporaryPath}': {ex.Message}");
                }
            }
        }
    }
}
