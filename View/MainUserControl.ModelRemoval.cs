using Autodesk.Navisworks.Api;
using ClashManager.Helpers;
using ClashManager.Logging;
using ClashManager.Models;
using ClashManager.ViewModels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Forms;
using MessageBox = System.Windows.Forms.MessageBox;
using NavisApplication = Autodesk.Navisworks.Api.Application;

namespace ClashManager.View
{
    public partial class MainUserControl
    {
        private void DeleteModels_Click(object sender, RoutedEventArgs args)
        {
            Document document = activeDocument;
            if (document == null || document.IsDisposed || operations.IsBusy || !IsEditing)
            {
                return;
            }

            var selectedIds = new HashSet<Guid>(ModelDataGrid.SelectedItems.OfType<ItemFileModel>().Select(item => item.Key.Model));
            if (selectedIds.Count == 0)
            {
                return;
            }

            const string caption = "Удаление моделей NWC";
            try
            {
                var plannedModels = GetModelsToDelete(document, selectedIds);
                string[] paths = plannedModels.Select(model => model.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                string assemblyPath = ExportHelpers.GetDocumentFilePath(document);
                bool saveAssembly = string.Equals(Path.GetExtension(assemblyPath), ".nwf", StringComparison.OrdinalIgnoreCase);
                string saveNotice = saveAssembly ? $"\nТекущий набор NWF будет сохранён:\n{assemblyPath}\n" : string.Empty;
                DialogResult choice = MessageBox.Show(NavisApplication.Gui.MainWindow,
                    $"Удалить выбранные модели из набора и безвозвратно удалить файлы с диска ({paths.Length})?\n{saveNotice}\n"
                    + string.Join("\n", paths),
                    caption, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (choice != DialogResult.Yes || !ReferenceEquals(document, activeDocument) || document.IsDisposed
                    || !operations.TryEnter(PaneOperation.DeletingModels))
                {
                    return;
                }

                try
                {
                    if (!string.Equals(assemblyPath, ExportHelpers.GetDocumentFilePath(document), StringComparison.OrdinalIgnoreCase)
                        || !plannedModels.SequenceEqual(GetModelsToDelete(document, selectedIds)))
                    {
                        throw new InvalidOperationException("Состав набора изменился. Выберите модели заново.");
                    }

                    // The NWF saved there must not keep the isolated view.
                    RestoreIsolation();
                    DeleteModels(document, plannedModels, paths, saveAssembly ? assemblyPath : null, caption);
                }
                finally
                {
                    operations.Exit();
                    if (ReferenceEquals(document, activeDocument) && !document.IsDisposed)
                    {
                        InvalidateExportStatus();
                        UploadPluginAllStateData();
                    }
                }
            }
            catch (Exception ex)
            {
                ShowCommandError(caption, ex);
            }
        }

        private static (Guid Id, string Path, int Index)[] GetModelsToDelete(Document document, HashSet<Guid> selectedIds)
        {
            var models = document.Models.Select((model, index) => (Id: model.Guid, Path: GetNwcFilePath(model), Index: index)).ToArray();
            var selected = models.Where(model => selectedIds.Contains(model.Id)).ToArray();
            if (selected.Select(model => model.Id).Distinct().Count() != selectedIds.Count)
            {
                throw new InvalidOperationException("Состав набора изменился. Выберите модели заново.");
            }

            if (selected.Any(model => model.Path == null))
            {
                throw new InvalidOperationException("Выберите только модели, загруженные из файлов NWC.");
            }

            if (selected.Length == models.Length)
            {
                throw new InvalidOperationException("Оставьте в наборе хотя бы одну модель.");
            }

            var selectedPaths = new HashSet<string>(selected.Select(model => model.Path), StringComparer.OrdinalIgnoreCase);
            if (models.Any(model => !selectedIds.Contains(model.Id) && selectedPaths.Contains(model.Path)))
            {
                throw new InvalidOperationException("Один из файлов загружен несколько раз. Выделите все его экземпляры в наборе.");
            }

            return selected;
        }

        private static string GetNwcFilePath(Model model)
        {
            string path = model.FileName;
            return string.Equals(Path.GetExtension(path), ".nwc", StringComparison.OrdinalIgnoreCase)
                && Path.GetPathRoot(path)?.Length >= 3
                ? PathHelper.GetUNCPath(path)
                : null;
        }

        private static void DeleteModels(Document document, (Guid Id, string Path, int Index)[] models, string[] paths,
            string savePath, string caption)
        {
            var errors = new List<string>();
            var failedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool removedAny = false;
            for (int i = models.Length - 1; i >= 0; i--)
            {
                var model = models[i];
                if (model.Index >= document.Models.Count || document.Models[model.Index].Guid != model.Id
                    || !string.Equals(GetNwcFilePath(document.Models[model.Index]), model.Path, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("Состав набора изменился во время удаления. Файлы на диске сохранены.");
                }

                if (document.TryRemoveFile(model.Index))
                {
                    removedAny = true;
                }
                else
                {
                    failedPaths.Add(model.Path);
                }
            }

            if (savePath != null && removedAny && !document.TrySaveFile(savePath))
            {
                throw new IOException("Не удалось сохранить набор NWF. Файлы на диске сохранены.");
            }

            var remainingPaths = new HashSet<string>(document.Models.Select(GetNwcFilePath), StringComparer.OrdinalIgnoreCase);
            foreach (string path in paths)
            {
                if (failedPaths.Contains(path) || remainingPaths.Contains(path))
                {
                    errors.Add($"Файл остался в наборе: {path}");
                    continue;
                }

                try
                {
                    File.Delete(path);
                    LogManager.Info(nameof(MainUserControl), $"Deleted NWC model '{path}'.");
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    errors.Add($"Модель убрана из набора, но файл остался на диске: {path}\n{ex.Message}");
                }
            }

            if (errors.Count > 0)
            {
                ShowCommandError(caption, new IOException(string.Join("\n\n", errors)));
            }
        }
    }
}
