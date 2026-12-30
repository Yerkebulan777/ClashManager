using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.IO;
using System.Xml.Linq;

namespace ClashManager.Helpers
{
    // Share the report settings across the pane and the separate Navisworks process.
    internal sealed class ClashRunOptions
    {
        private static string SettingsPath => Path.Combine(LogManager.AppDataDirectory, "ClashRunOptions.xml");
        public ClashExportFormat Format { get; }
        public bool GroupResults { get; }


        public ClashRunOptions(ClashExportFormat format, bool groupResults)
        {
            Format = format;
            GroupResults = groupResults;
        }


        public static ClashRunOptions Read(string path = null)
        {
            path = path ?? SettingsPath;
            if (!File.Exists(path))
            {
                return new ClashRunOptions(ClashExportFormat.Html, true);
            }

            XElement root = XmlHelper.LoadShared(path);
            if (!Enum.TryParse((string)root.Attribute("format"), out ClashExportFormat format)
                || !Enum.IsDefined(typeof(ClashExportFormat), format)
                || !bool.TryParse((string)root.Attribute("groupResults"), out bool group))
            {
                throw new InvalidDataException("Не удалось прочитать настройки отчёта.");
            }

            return new ClashRunOptions(format, group);
        }


        public void Save(string path = null)
        {
            var root = new XElement("options", new XAttribute("format", Format),
                new XAttribute("groupResults", GroupResults));
            FileWriteHelper.WriteAtomically(path ?? SettingsPath, stream => root.Save(stream));
        }
    }
}
