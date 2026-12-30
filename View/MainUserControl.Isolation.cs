using Autodesk.Navisworks.Api;
using ClashManager.Helpers;
using ClashManager.Models;
using ClashManager.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace ClashManager.View
{
    // «Изолировать» and back: the same button returns what was hidden before it isolated.
    public partial class MainUserControl
    {
        // Both set while the view is isolated.
        private Document isolatedDocument;
        private List<ModelItem> hiddenBeforeIsolation;
        // The files of an isolated view not yet returned. A model change forgets how to return it,
        // but what it hid may stay hidden.
        private string[] isolatedFiles;


        // Hiding preset matches over such a view could leave nothing on screen. Other files end it.
        private bool IsViewLeftIsolated(string[] currentFiles)
        {
            if (isolatedFiles != null && !isolatedFiles.Intersect(currentFiles, StringComparer.OrdinalIgnoreCase).Any())
            {
                isolatedFiles = null;
            }

            return isolatedFiles != null;
        }


        private void UpdateIsolateButton()
        {
            bool isolated = hiddenBeforeIsolation != null;
            IsolateButton.Content = isolated ? "Вернуть вид" : "Изолировать";
            IsolateButton.IsEnabled = isolated || (PropertyDataCollection.Count > 0
                && PresetList.Items.OfType<SearchPreset>().Any(preset => preset.HasSameRows(Conditions)));
        }


        private void RememberIsolation(Document document, List<ModelItem> hiddenBefore)
        {
            isolatedDocument = document;
            hiddenBeforeIsolation = hiddenBefore;
            isolatedFiles = ModelFiles(document);
            // Not tied to the pane being shown: the files may change while it is hidden.
            document.Models.CollectionChanged += IsolatedModelsChanged;
            UpdateIsolateButton();
        }


        private void ForgetIsolation()
        {
            if (hiddenBeforeIsolation == null)
            {
                return;
            }

            if (!isolatedDocument.IsDisposed)
            {
                isolatedDocument.Models.CollectionChanged -= IsolatedModelsChanged;
            }

            isolatedDocument = null;
            hiddenBeforeIsolation = null;
            UpdateIsolateButton();
        }


        // Model events arrive on worker threads. Never wait for the UI thread: it may be waiting for this one.
        private void IsolatedModelsChanged(object sender, EventArgs args) => Dispatcher.BeginInvoke(new Action(ForgetIsolation));


        private void Isolate_Click(object sender, RoutedEventArgs args)
        {
            if (hiddenBeforeIsolation != null)
            {
                RestoreView();
                return;
            }

            RunOverConditions("Isolate", "Изолирование найденного", properties =>
            {
                var (matchCount, hiddenBefore) = NavisSearchHelper.IsolateByConditions(activeDocument, Conditions, properties);
                if (hiddenBefore != null) RememberIsolation(activeDocument, hiddenBefore);
                SearchStatus.Text = matchCount == 0
                    ? "Ничего не найдено — вид не изменён."
                    : $"Изолировано: {matchCount}. Остальные элементы скрыты.";
            });
        }


        // Does nothing when the view is not isolated. A failure keeps the state, so the button can be pressed again.
        private void RestoreIsolation()
        {
            if (hiddenBeforeIsolation == null)
            {
                return;
            }

            NavisSearchHelper.RestoreVisibility(isolatedDocument, hiddenBeforeIsolation);
            isolatedFiles = null;
            ForgetIsolation();
        }


        // Needs no conditions or properties, unlike the commands of RunOverConditions.
        private void RestoreView()
        {
            if (!operations.TryEnter(PaneOperation.Searching))
            {
                return;
            }

            try
            {
                RestoreIsolation();
                SearchStatus.Text = "Вид до изоляции восстановлен.";
            }
            catch (Exception ex)
            {
                ShowCommandError("Возврат вида", ex);
            }
            finally
            {
                operations.Exit();
            }
        }
    }
}
