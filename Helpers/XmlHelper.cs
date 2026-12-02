using ClashManager.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Serialization;


namespace ClashManager.Helpers
{
    public static class XmlHelper
    {
        // Throws when the file is unreadable; the caller decides how to report it.
        public static List<T> DeserializeFromFile<T>(string filePath)
        {
            if (!File.Exists(filePath))
            {
                return new List<T>();
            }

            XmlSerializer serializer = new XmlSerializer(typeof(List<T>));
            using (StreamReader reader = File.OpenText(filePath))
            {
                return (List<T>)serializer.Deserialize(reader);
            }
        }


        // Throws when the file cannot be written; the caller decides how to report it.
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
