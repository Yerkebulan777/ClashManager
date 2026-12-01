using ClashManager.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using System.Xml.Linq;
using System.Xml.Serialization;


namespace ClashManager.Helpers
{
    public static class XmlHelper
    {
        private static readonly ReaderWriterLockSlim fileLock = new ReaderWriterLockSlim();


        private static void SerializeToFile<T>(List<T> models, string filePath)
        {
            string temporaryPath = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            fileLock.EnterWriteLock();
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
                finally
                {
                    fileLock.ExitWriteLock();
                }
            }
        }


        public static void RemoveDuplicate(string filePath, string elementName, string valueName)
        {
            try
            {
                // Load the XML file
                XDocument doc = XDocument.Load(filePath);

                HashSet<string> seenValues = new HashSet<string>();

                List<XElement> elements = doc?.Descendants(elementName).ToList();

                if (elements != null && elements.Any())
                {
                    for (int idx = 0; idx < elements.Count; idx++)
                    {
                        XElement valueElement = elements[idx].Element(valueName);

                        string value = valueElement?.Value;

                        if (!seenValues.Add(value))
                        {
                            elements.RemoveAt(idx);
                            idx--; // adjust
                        }
                    }
                }

                // Clear the original elements in doc
                doc.Root.Elements(elementName).Remove();

                foreach (XElement element in elements)
                {
                    doc.Root.Add(element);
                }

                doc.Save(filePath);
            }
            catch (Exception ex)
            {
                LogManager.Error(nameof(XmlHelper), $"Failed to remove duplicate elements from '{filePath}'.", ex);
            }
        }


        public static List<T> DeserializeFromFile<T>(string filePath, string elementName = null, string valueName = null)
        {
            List<T> models = new List<T>();

            if (File.Exists(filePath))
            {
                fileLock.EnterReadLock();

                try
                {
                    if (elementName != null && valueName != null)
                    {
                        RemoveDuplicate(filePath, elementName, valueName);
                    }

                    XmlSerializer serializer = new XmlSerializer(typeof(List<T>));

                    using (StreamReader reader = File.OpenText(filePath))
                    {
                        models = (List<T>)serializer.Deserialize(reader);
                    }
                }
                catch (Exception ex)
                {
                    _ = MessageBox.Show(ex.ToString());
                }
                finally
                {
                    fileLock.ExitReadLock();
                }
            }

            return models;
        }


        private static List<T> UpdateModelsFromFile<T>(List<T> newModels, string filePath)
        {
            const string modelName = "ConditionViewModel";
            const string modelValueName = "ConditionValue";

            List<T> models = DeserializeFromFile<T>(filePath, modelName, modelValueName);

            foreach (T newModel in newModels)
            {
                int index = models.IndexOf(newModel);

                if (index >= 0)
                {
                    models[index] = newModel;
                }
                else
                {
                    models.Add(newModel);
                }
            }

            return models;
        }


        public static void UpdateToFile<T>(List<T> models, string filePath)
        {
            if (!string.IsNullOrEmpty(filePath) && models.Count > 0)
            {
                PathHelper.CreateDirectoryIfNotExists(filePath);

                if (File.Exists(filePath))
                {
                    models = UpdateModelsFromFile(models, filePath);
                }

                SerializeToFile(models, filePath);
            }
        }


        internal static void SaveToFile<T>(List<T> models, string filePath)
        {
            PathHelper.CreateDirectoryIfNotExists(filePath);
            SerializeToFile(models, filePath);
        }


    }
}
