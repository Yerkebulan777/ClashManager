using ClashManager.Logging;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace ClashManager.Helpers
{
    // The template folder: seeding, listing, validating, replacing, deleting and the remembered choice.
    internal static class ClashTemplateStore
    {
        // User-editable folder next to Logs; seeded from the bundle's Templates on first use, never overwritten.
        public static string TemplatesDirectory => Path.Combine(LogManager.AppDataDirectory, "Templates");

        private static string BundledTemplatesDirectory =>
            Path.Combine(Path.GetDirectoryName(typeof(ClashTemplateStore).Assembly.Location) ?? string.Empty, "Templates");


        // Store only the file name so the selection follows the user's Documents folder.
        private static string SelectionPath => Path.Combine(LogManager.AppDataDirectory, "SelectedClashTemplate.txt");


        // Resolve the preference against the current list of valid templates.
        public static string ReadSelectedTemplateName()
        {
            try
            {
                return File.Exists(SelectionPath) ? File.ReadAllText(SelectionPath) : string.Empty;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                LogManager.Warn(nameof(ClashTemplateStore), "Failed to read the selected template.", ex);
                return string.Empty;
            }
        }


        // An empty name selects the built-in discipline checks.
        public static void SaveSelectedTemplate(string path)
        {
            var timer = Stopwatch.StartNew();
            string name = Path.GetFileName(path);
            FileWriteHelper.WriteAtomically(SelectionPath, output =>
            {
                using (var writer = new StreamWriter(output))
                {
                    writer.Write(name);
                }
            });
            LogManager.Info(nameof(ClashTemplateStore),
                $"Saved manual template selection: name='{name}', elapsedMs={timer.ElapsedMilliseconds}.");
        }


        public static List<string> GetTemplateFiles()
        {
            SeedMissingTemplates();
            return Directory.Exists(TemplatesDirectory)
                ? Directory.GetFiles(TemplatesDirectory, "*.xml").Where(HasClashTests)
                    .OrderBy(path => path, StringComparer.CurrentCultureIgnoreCase).ToList()
                : new List<string>();
        }


        // Files with only search sets (or broken XML) belong to the search tab, not to the clash template list.
        private static bool HasClashTests(string path)
        {
            try
            {
                // Same rule as Import: tests are looked up below the root element.
                return XDocument.Load(path).Root?.Descendants("clashtest").Any() == true;
            }
            catch (Exception ex) when (ex is System.Xml.XmlException || ex is IOException || ex is UnauthorizedAccessException)
            {
                LogManager.Warn(nameof(ClashTemplateStore), $"Template '{path}' is not readable: {ex.Message}");
                return false;
            }
        }


        // Where the file of this name lives in the template folder.
        public static string GetTemplatePath(string file) => Path.Combine(TemplatesDirectory, Path.GetFileName(file));


        public static bool IsSameFile(string first, string second) =>
            string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);


        // Validate the exact bytes being published before replacing a working template.
        // A file picked from the template folder itself is only validated.
        public static void SaveTemplate(string source, string target)
        {
            if (IsSameFile(source, target))
            {
                ValidateTemplate(XDocument.Load(target).Root);
                return;
            }

            FileWriteHelper.CopyAtomically(source, target, copy =>
            {
                copy.Position = 0;
                ValidateTemplate(XDocument.Load(copy).Root);
            });
        }


        // Locators outside the template can only be resolved in the target document.
        private static void ValidateTemplate(XElement root)
        {
            List<XElement> tests = ClashExchangeXml.ReadTemplateTests(root);
            ClashExchangeXml.ValidateTests(tests, Array.Empty<string>(), locator => true);
        }


        // Record explicit deletions before removing the XML so another panel cannot seed it again.
        public static void DeleteTemplate(string path)
        {
            var timer = Stopwatch.StartNew();
            string target = GetTemplatePath(path);
            if (!string.Equals(path, target, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetExtension(target), ".xml", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Можно удалить только XML-файл из папки шаблонов.");
            }

            bool bundled = File.Exists(Path.Combine(BundledTemplatesDirectory, Path.GetFileName(target)));
            if (bundled)
            {
                File.WriteAllBytes(target + ".deleted", Array.Empty<byte>());
            }

            // The XML goes first: if it cannot be deleted, the template keeps its marks.
            File.Delete(target);
            File.Delete(ClashTestSelection.GetPath(target));
            LogManager.Info(nameof(ClashTemplateStore),
                $"Template deleted: path='{target}', bundled={bundled}, elapsedMs={timer.ElapsedMilliseconds}.");
        }


        private static void SeedMissingTemplates()
        {
            try
            {
                if (!Directory.Exists(BundledTemplatesDirectory))
                {
                    return;
                }

                Directory.CreateDirectory(TemplatesDirectory);
                foreach (string source in Directory.GetFiles(BundledTemplatesDirectory, "*.xml"))
                {
                    string target = GetTemplatePath(source);
                    if (!File.Exists(target) && !File.Exists(target + ".deleted"))
                    {
                        File.Copy(source, target);
                    }
                }
            }
            catch (Exception ex)
            {
                LogManager.Error(nameof(ClashTemplateStore), $"Failed to seed templates into '{TemplatesDirectory}'.", ex);
            }
        }
    }
}
