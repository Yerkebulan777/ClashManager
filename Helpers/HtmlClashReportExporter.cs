using ClashManager.Models;
using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Xsl;

namespace ClashManager.Helpers
{
    public sealed class HtmlClashReportExporter : IClashReportExporter
    {
        private const string TabularStylesheetName = "clash_report_html_tabular.xsl";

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

            string html = BuildHtml(report);
            ClashReportFileWriter.EnsureDirectory(filePath);
            File.WriteAllText(filePath, html, new UTF8Encoding(false));
        }

        public static string BuildHtml(ClashReportData report)
        {
            if (report == null)
            {
                throw new ArgumentNullException(nameof(report));
            }

            XDocument document = XmlClashReportExporter.BuildDocument(report);
            using (XmlReader reader = document.CreateReader())
            using (StringWriter writer = new StringWriter(CultureInfo.InvariantCulture))
            {
                TabularTransform.Value.Transform(reader, null, writer);
                return writer.ToString();
            }
        }

        private static string ResolveStylesheetPath()
        {
            string[] roots = new[]
            {
                AppDomain.CurrentDomain.BaseDirectory,
                TryGetNavisworksAssemblyDirectory(),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Autodesk", "Navisworks Manage 2026")
            };

            string[] locales = new[]
            {
                "ru-RU",
                CultureInfo.CurrentUICulture.Name,
                "en-US"
            };

            foreach (string root in roots)
            {
                if (string.IsNullOrEmpty(root))
                {
                    continue;
                }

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
