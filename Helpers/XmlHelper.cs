using System.Collections.Generic;
using System.IO;
using System.Xml.Linq;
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


        // Allows a writer to replace the file while this reader finishes the old snapshot.
        internal static XElement LoadShared(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                return XElement.Load(stream);
            }
        }


        // Throws when the file cannot be written; the caller decides how to report it.
        internal static void SaveToFile<T>(List<T> models, string filePath)
        {
            XmlSerializer serializer = new XmlSerializer(typeof(List<T>));
            FileWriteHelper.WriteAtomically(filePath, output => serializer.Serialize(output, models));
        }
    }
}
