using ClashManager.Helpers;
using ClashManager.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Threading;
using MessageBox = System.Windows.Forms.MessageBox;
using NavisApplication = Autodesk.Navisworks.Api.Application;

namespace ClashManager.View
{
    public sealed partial class MainUserControl
    {
        // For the log.
        private string GetSelectedTemplateName()
        {
            return string.IsNullOrWhiteSpace(SelectedXmlTemplate)
                ? "disciplines"
                : Path.GetFileNameWithoutExtension(SelectedXmlTemplate);
        }


        private List<KeyValuePair<string, string>> xmlTemplateFiles = new List<KeyValuePair<string, string>>();
        public List<KeyValuePair<string, string>> XmlTemplateFiles
        {
            get => xmlTemplateFiles;
            set
            {
                xmlTemplateFiles = value;
                OnPropertyChanged(nameof(XmlTemplateFiles));
            }
        }


        // Empty = default checks (no XML template).
        private string selectedXmlTemplate = string.Empty;
        private bool reloadingXmlTemplates;
        public string SelectedXmlTemplate
        {
            get => selectedXmlTemplate;
            set
            {
                // Replacing ItemsSource briefly clears SelectedValue.
                if (!reloadingXmlTemplates)
                {
                    ApplySelectedTemplate(value ?? string.Empty);
                }
            }
        }


        // Remember the template independently of the tests the user marks for execution.
        private void ApplySelectedTemplate(string path, bool persist = true)
        {
            if (selectedXmlTemplate == path)
            {
                return;
            }

            selectedXmlTemplate = path;
            if (persist)
            {
                try
                {
                    ClashTemplateStore.SaveSelectedTemplate(path);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    ShowCommandError("Сохранение выбранного шаблона", ex);
                }

                // Restoring the saved choice happens before Loaded, which builds the list itself.
                Dispatcher.InvokeAsync(RefreshListForTemplate, DispatcherPriority.Background);
            }

            OnPropertyChanged(nameof(SelectedXmlTemplate));
            OnPropertyChanged(nameof(CanDeleteTemplate));
            OnPropertyChanged(nameof(CanExportReport));
        }


        // The default entry represents built-in checks and has no file to delete.
        public bool CanDeleteTemplate => SelectedXmlTemplate.Length > 0;


        // Match only a valid XML from the template folder, even if the saved name has been edited.
        private void ReloadXmlTemplates(string preferredName = null, bool persist = true)
        {
            string name = preferredName ?? Path.GetFileName(SelectedXmlTemplate);
            bool IsNamed(KeyValuePair<string, string> file) =>
                string.Equals(Path.GetFileName(file.Key), name, StringComparison.OrdinalIgnoreCase);
            List<KeyValuePair<string, string>> files = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>(string.Empty, "(По умолчанию: 50 / 100 мм)")
            };
            files.AddRange(ClashTemplateStore.GetTemplateFiles()
                .Select(path => new KeyValuePair<string, string>(path, Path.GetFileNameWithoutExtension(path))));
            // Keep the saved choice visible if the file is missing or temporarily unreadable.
            if (!string.IsNullOrEmpty(name) && name == Path.GetFileName(name)
                && string.Equals(Path.GetExtension(name), ".xml", StringComparison.OrdinalIgnoreCase)
                && !files.Any(IsNamed))
            {
                if (!XmlTemplateFiles.Any(IsNamed))
                {
                    LogManager.Warn(nameof(MainUserControl), $"Selected template unavailable: name='{name}'.");
                }

                files.Add(new KeyValuePair<string, string>(ClashTemplateStore.GetTemplatePath(name),
                    $"{Path.GetFileNameWithoutExtension(name)} (недоступен)"));
            }

            reloadingXmlTemplates = true;
            try
            {
                XmlTemplateFiles = files;
            }
            finally
            {
                reloadingXmlTemplates = false;
            }

            string selectedPath = files.FirstOrDefault(IsNamed).Key ?? string.Empty;
            if (SelectedXmlTemplate == selectedPath)
            {
                // Rebind the same selection after replacing the list.
                OnPropertyChanged(nameof(SelectedXmlTemplate));
            }
            else
            {
                ApplySelectedTemplate(selectedPath, persist);
            }
        }


        private void XmlTemplates_DropDownOpened(object sender, EventArgs args)
        {
            ReloadXmlTemplates();
        }


        // Both manual and background runs read the same template directory.
        private void DeleteTemplate_Click(object sender, RoutedEventArgs args)
        {
            string path = SelectedXmlTemplate;
            if (operations.IsBusy || !CanDeleteTemplate || !XmlTemplateFiles.Any(file => file.Key == path))
            {
                return;
            }

            if (MessageBox.Show(NavisApplication.Gui.MainWindow,
                    $"Удалить шаблон «{Path.GetFileName(path)}» из общей папки шаблонов? "
                    + "Сохранённые отметки проверок тоже удалятся. Для фонового запуска нужны оба шаблона критичности.",
                    "Удаление шаблона", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                return;
            }

            try
            {
                ClashTemplateStore.DeleteTemplate(path);
                SelectedXmlTemplate = string.Empty;
                ReloadXmlTemplates();
            }
            catch (Exception ex)
            {
                ShowCommandError("Удаление шаблона", ex);
            }
        }


        private void AddTemplate_Click(object sender, RoutedEventArgs args)
        {
            using (OpenFileDialog dialog = new OpenFileDialog())
            {
                dialog.Filter = "XML-шаблон (*.xml)|*.xml";
                dialog.Title = "Добавить шаблон проверок";
                if (dialog.ShowDialog(NavisApplication.Gui.MainWindow) != DialogResult.OK)
                {
                    return;
                }

                try
                {
                    string target = ClashTemplateStore.GetTemplatePath(dialog.FileName);
                    bool overwrite = !ClashTemplateStore.IsSameFile(dialog.FileName, target) && File.Exists(target);
                    if (overwrite
                        && MessageBox.Show(NavisApplication.Gui.MainWindow,
                            $"Шаблон «{Path.GetFileName(target)}» уже есть в папке шаблонов. Заменить?",
                            "Добавление шаблона", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    {
                        return;
                    }

                    var timer = System.Diagnostics.Stopwatch.StartNew();
                    ClashTemplateStore.SaveTemplate(dialog.FileName, target);
                    LogManager.Info(nameof(MainUserControl),
                        $"Template added: path='{target}', overwrite={overwrite}, elapsedMs={timer.ElapsedMilliseconds}.");

                    bool refreshCurrent = string.Equals(SelectedXmlTemplate, target, StringComparison.OrdinalIgnoreCase);
                    ReloadXmlTemplates(Path.GetFileName(target));
                    if (refreshCurrent)
                    {
                        RefreshListForTemplate();
                    }
                }
                catch (Exception ex)
                {
                    ShowCommandError("Добавление шаблона", ex);
                }
            }
        }
    }
}
