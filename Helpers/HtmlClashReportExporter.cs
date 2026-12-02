using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Xsl;

namespace ClashManager.Helpers
{
    public sealed class HtmlClashReportExporter : IClashReportExporter
    {
        private const string TabularStylesheetName = "clash_report_html_tabular.xsl";
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        private static readonly Lazy<XslCompiledTransform> TabularTransform = new Lazy<XslCompiledTransform>(() =>
        {
            XslCompiledTransform transform = new XslCompiledTransform();
            transform.Load(ResolveStylesheetPath());
            return transform;
        });

        public ClashExportFormat Format => ClashExportFormat.Html;
        public string Filter => "HTML-отчёт Navisworks (*.html)|*.html";
        public string DefaultExtension => ".html";

        public void Export(ClashReportData report, string filePath)
        {
            if (report == null)
            {
                throw new ArgumentNullException(nameof(report));
            }

            ClashReportFileWriter.EnsureDirectory(filePath);
            using (FileStream stream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (StreamWriter writer = new StreamWriter(stream, Utf8NoBom))
            {
                Transform(report, null, writer);
            }
        }

        public IReadOnlyList<string> ExportSeparate(ClashReportData report, string targetDirectory)
        {
            if (report == null)
            {
                throw new ArgumentNullException(nameof(report));
            }

            if (string.IsNullOrWhiteSpace(targetDirectory))
            {
                throw new ArgumentException("Папка для HTML-отчётов не задана.", nameof(targetDirectory));
            }

            Directory.CreateDirectory(targetDirectory);

            List<string> savedFiles = new List<string>(report.Tests.Count);
            HashSet<string> usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string logoSourcePath = ResolveNavisworksLogoPath();

            foreach (ClashReportTest test in report.Tests)
            {
                string safeStem = ClashReportFileWriter.SanitizeFileName(test.Name, usedNames);
                string logoHref = null;

                if (TestHasImages(test) && !string.IsNullOrEmpty(logoSourcePath) && File.Exists(logoSourcePath))
                {
                    string filesFolderName = safeStem + "_files";
                    string filesFolderPath = Path.Combine(targetDirectory, filesFolderName);
                    Directory.CreateDirectory(filesFolderPath);

                    string logoDestPath = Path.Combine(filesFolderPath, "logo.jpg");
                    File.Copy(logoSourcePath, logoDestPath, overwrite: true);
                    logoHref = filesFolderName + @"\logo.jpg";
                }

                ClashReportData singleTestReport = new ClashReportData(
                    report.DocumentTitle,
                    report.DocumentFileName,
                    report.Units,
                    report.GeneratedAt,
                    new[] { test });

                string outputPath = Path.Combine(targetDirectory, safeStem + DefaultExtension);
                using (FileStream stream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None))
                using (StreamWriter writer = new StreamWriter(stream, Utf8NoBom))
                {
                    Transform(singleTestReport, logoHref, writer);
                }

                savedFiles.Add(outputPath);
            }

            return savedFiles;
        }

        public static string BuildHtml(ClashReportData report)
        {
            return BuildHtml(report, null);
        }

        public static string BuildHtml(ClashReportData report, string logoHref)
        {
            if (report == null)
            {
                throw new ArgumentNullException(nameof(report));
            }

            using (StringWriter writer = new StringWriter(CultureInfo.InvariantCulture))
            {
                Transform(report, logoHref, writer);
                return writer.ToString();
            }
        }

        private static void Transform(ClashReportData report, string logoHref, TextWriter writer)
        {
            if (report == null)
            {
                throw new ArgumentNullException(nameof(report));
            }

            XDocument document = XmlClashReportExporter.BuildTabularHtmlDocument(report, logoHref);
            using (XmlReader reader = document.CreateReader())
            {
                TabularTransform.Value.Transform(reader, null, writer);
            }
        }

        private static bool TestHasImages(ClashReportTest test)
        {
            if (test == null)
            {
                return false;
            }

            foreach (ClashReportEntry entry in test.Entries)
            {
                if (!string.IsNullOrWhiteSpace(entry.ImageHref))
                {
                    return true;
                }

                if (entry is ClashReportGroup group && group.Results.Any(r => !string.IsNullOrWhiteSpace(r.ImageHref)))
                {
                    return true;
                }
            }

            return false;
        }

        private static string ResolveStylesheetPath()
        {
            string[] locales = new[]
            {
                "ru-RU",
                CultureInfo.CurrentUICulture.Name,
                "en-US"
            };

            foreach (string root in ResolveNavisworksRoots())
            {
                foreach (string locale in locales)
                {
                    if (string.IsNullOrEmpty(locale))
                    {
                        continue;
                    }

                    string candidate = Path.Combine(root, locale, "stylesheets", TabularStylesheetName);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }

            throw new FileNotFoundException($"Не найден стандартный шаблон Navisworks '{TabularStylesheetName}'.");
        }

        private static string ResolveNavisworksLogoPath()
        {
            foreach (string root in ResolveNavisworksRoots())
            {
                string candidate = Path.Combine(root, "Images", "logo.jpg");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return null;
        }

        private static IEnumerable<string> ResolveNavisworksRoots()
        {
            string[] candidates = new[]
            {
                AppDomain.CurrentDomain.BaseDirectory,
                TryGetNavisworksAssemblyDirectory(),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Autodesk", "Navisworks Manage 2026")
            };

            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string root in candidates)
            {
                if (!string.IsNullOrWhiteSpace(root) && seen.Add(root))
                {
                    yield return root;
                }
            }
        }

        private static string TryGetNavisworksAssemblyDirectory()
        {
            foreach (System.Reflection.Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (string.Equals(assembly.GetName().Name, "Autodesk.Navisworks.Api", StringComparison.OrdinalIgnoreCase))
                {
                    return !string.IsNullOrEmpty(assembly.Location) ? Path.GetDirectoryName(assembly.Location) : null;
                }
            }

            return null;
        }
    }
}
