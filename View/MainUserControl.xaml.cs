using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Helpers;
using ClashManager.Logging;
using ClashManager.Models;
using ClashManager.ViewModels;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Forms;
using System.Windows.Threading;
using ComboBox = System.Windows.Controls.ComboBox;
using MessageBox = System.Windows.Forms.MessageBox;
using NavisApplication = Autodesk.Navisworks.Api.Application;


namespace ClashManager.View
{
    public sealed partial class MainUserControl : INotifyPropertyChanged
    {
        private Document activeDocument { get; set; }
        private DocumentClashTests activeClashTests;
        private DispatcherOperation pendingClashTestsRefresh;
        private List<ItemFileModel> itemViewModelList = new List<ItemFileModel>();
        private readonly OperationGate operations = new OperationGate();
        private Document modelListDocument;

        private static readonly string myDocumentsPath = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

        private static readonly string conditionDataPath = Path.Combine(myDocumentsPath, "SearchConditionData");


        public MainUserControl()
        {
            InitializeComponent();
            RestoreRunOptions();
            propertyLabels = (PropertyLabelConverter)Resources["PropertyLabelConverter"];
            DataContext = this;
            Conditions.CollectionChanged += ConditionsChanged;
            operations.Changed += UpdatePaneLock;
            ReloadXmlTemplates(ClashTemplateStore.ReadSelectedTemplateName(), persist: false);
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }


        #region Properties

        public Array Disciplines { get; } = Enum.GetValues(typeof(Discipline));

        private bool isEditing;
        public bool IsEditing
        {
            get => isEditing;
            set
            {
                isEditing = value;
                OnPropertyChanged(nameof(IsEditing));
            }
        }


        private string projectPath;
        public string InputPathText
        {
            get => projectPath;
            set
            {
                projectPath = PathHelper.GetUNCPath(value);
                OnPropertyChanged(nameof(InputPathText));
            }
        }


        private ListCollectionView modelItemlViewData;
        public ListCollectionView ModelItemCollectionView
        {
            get => modelItemlViewData;
            set
            {
                modelItemlViewData = value;
                if (value != null && value.CanGroup && value.CanSort)
                {
                    using (modelItemlViewData.DeferRefresh())
                    {
                        modelItemlViewData.SortDescriptions.Clear();
                        var groupDescriptions = modelItemlViewData.GroupDescriptions;
                        groupDescriptions?.Clear();
                        groupDescriptions?.Add(new PropertyGroupDescription(nameof(ItemFileModel.ProjectDiscipline)));
                        modelItemlViewData.SortDescriptions.Add(new SortDescription(nameof(ItemFileModel.ProjectDiscipline), ListSortDirection.Ascending));
                        modelItemlViewData.SortDescriptions.Add(new SortDescription(nameof(ItemFileModel.SortedName), ListSortDirection.Ascending));
                        modelItemlViewData.SortDescriptions.Add(new SortDescription(nameof(ItemFileModel.DigitName), ListSortDirection.Ascending));
                    }
                }

                // Keep the DataGrid's regular rows panel while there are no models.
                UpdateModelGridGrouping(value != null && value.Count > 0);
                OnPropertyChanged(nameof(ModelItemCollectionView));
                OnPropertyChanged(nameof(CanExportReport));
            }
        }


        private void UpdateModelGridGrouping(bool hasItems)
        {
            if (ModelDataGrid == null)
            {
                return;
            }

            if (hasItems)
            {
                if (ModelDataGrid.GroupStyle.Count == 0 && Resources["ModelGroupStyle"] is GroupStyle groupStyle)
                {
                    ModelDataGrid.GroupStyle.Add(groupStyle);
                }
            }
            else if (ModelDataGrid.GroupStyle.Count > 0)
            {
                ModelDataGrid.GroupStyle.Clear();
            }
        }


        private List<ClashTestModel> clashTests = new List<ClashTestModel>();
        public List<ClashTestModel> ClashTests
        {
            get => clashTests;
            set
            {
                clashTests = value;
                LogManager.Debug(nameof(MainUserControl), $"ClashTests count: {clashTests.Count}");
                OnPropertyChanged(nameof(ClashTests));
            }
        }


        private ClashExportFormat? SelectedExportFormat =>
            ExportFormatComboBox?.SelectedItem is ComboBoxItem item && item.Tag is ClashExportFormat format
                ? format
                : (ClashExportFormat?)null;


        public bool CanExportReport => (SelectedXmlTemplate.Length > 0 || ModelItemCollectionView?.Count > 0)
            && SelectedExportFormat.HasValue;


        private bool autoGroupResults = true;
        public bool AutoGroupResults
        {
            get => autoGroupResults;
            set
            {
                if (autoGroupResults != value)
                {
                    autoGroupResults = value;
                    OnPropertyChanged(nameof(AutoGroupResults));
                    SaveRunOptions();
                }
            }
        }


        private string exportStatusText = string.Empty;
        public string ExportStatusText
        {
            get => exportStatusText;
            private set
            {
                if (!string.Equals(exportStatusText, value, StringComparison.Ordinal))
                {
                    exportStatusText = value;
                    OnPropertyChanged(nameof(ExportStatusText));
                }
            }
        }


        private string exportStatusToolTip;
        public string ExportStatusToolTip
        {
            get => exportStatusToolTip;
            private set
            {
                if (!string.Equals(exportStatusToolTip, value, StringComparison.Ordinal))
                {
                    exportStatusToolTip = value;
                    OnPropertyChanged(nameof(ExportStatusToolTip));
                }
            }
        }


        #region PropertyChangedEventHandler

        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged(string info)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(info));
        }

        #endregion


        #endregion


        #region LoadHandlers

        private void OnLoaded(object sender, RoutedEventArgs args)
        {
            NavisApplication.ActiveDocumentChanged += ActiveDocumentChanged;
            ActiveDocumentChanged(sender, args);
        }


        private void OnUnloaded(object sender, RoutedEventArgs args)
        {
            CancelSearchPropertiesLoad();
            NavisApplication.ActiveDocumentChanged -= ActiveDocumentChanged;
            SetActiveDocument(null);
            UploadPluginAllStateData();
        }

        #endregion


        #region ChangeHandlers

        private void ActiveDocumentChanged(object sender, EventArgs e)
        {
            Dispatcher.Invoke(() =>
            {
                SetActiveDocument(NavisApplication.ActiveDocument);
                UploadPluginAllStateData();
                QueuePresets(modelsChanged: false);
            });
        }


        private bool presetsQueued;
        private bool presetModelsChanged;
        private string[] presetModelFiles = new string[0];


        // Model events come in bursts while a file opens: the presets are applied once, after them.
        private void QueuePresets(bool modelsChanged)
        {
            presetModelsChanged |= modelsChanged;
            if (presetsQueued) return;
            presetsQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ApplyPresetsToNewModels));
        }


        private void ApplyPresetsToNewModels()
        {
            presetsQueued = false;
            bool modelsChanged = presetModelsChanged;
            presetModelsChanged = false;
            Document document = activeDocument;
            if (document == null || document.IsDisposed) return;

            string[] files = ModelFiles(document);
            if (!NavisSearchHelper.ShouldApplyPresets(presetModelFiles, files, modelsChanged))
            {
                presetModelFiles = files;
                return;
            }

            if (!operations.TryEnter(PaneOperation.Searching)) return;
            try
            {
                ApplySavedPresets(document);
            }
            finally
            {
                operations.Exit();
            }
        }


        private static string[] ModelFiles(Document document) =>
            document.Models.Select(model => model.FileName).ToArray();


        // A broken preset is reported and must not stop the models from loading. The files are remembered even
        // then: showing the pane again must not repeat the error.
        private void ApplySavedPresets(Document document)
        {
            presetModelFiles = ModelFiles(document);
            try
            {
                NavisSearchHelper.ApplyPresets(document, hide: !IsViewLeftIsolated(presetModelFiles));
            }
            catch (Exception ex)
            {
                ShowCommandError("Заготовки поиска", ex);
            }
        }


        private void InvalidateExportStatus()
        {
            ExportStatusText = string.Empty;
            ExportStatusToolTip = null;
        }


        private void SetActiveDocument(Document document)
        {
            if (ReferenceEquals(activeDocument, document))
            {
                return;
            }

            pendingClashTestsRefresh?.Abort();
            pendingClashTestsRefresh = null;
            if (activeClashTests != null)
            {
                activeClashTests.Changed -= ClashTestsChanged;
                activeClashTests = null;
            }

            if (activeDocument != null && !activeDocument.IsDisposed)
            {
                activeDocument.FileNameChanged -= DocumentFileNameChanged;
                activeDocument.Models.CollectionChanged -= ModelCollectionChanged;
            }

            activeDocument = document;
            // Null is only the pane being hidden: the isolated view stays remembered.
            if (document != null && !ReferenceEquals(document, isolatedDocument))
            {
                ForgetIsolation();
            }

            if (activeDocument != null && !activeDocument.IsDisposed)
            {
                activeDocument.FileNameChanged += DocumentFileNameChanged;
                activeDocument.Models.CollectionChanged += ModelCollectionChanged;
                activeClashTests = activeDocument.GetClash()?.TestsData;
                if (activeClashTests != null)
                {
                    activeClashTests.Changed += ClashTestsChanged;
                }
            }

            InvalidateExportStatus();
        }


        private void DocumentFileNameChanged(object sender, EventArgs e)
        {
            Dispatcher.Invoke(InvalidateExportStatus);
        }


        private void ModelCollectionChanged(object sender, EventArgs e)
        {
            if (OperationRefreshesModels())
            {
                return;
            }

            Dispatcher.Invoke(() =>
            {
                if (!OperationRefreshesModels())
                {
                    InvalidateExportStatus();
                    UploadPluginAllStateData();
                    // Applying presets changes the document itself: that must not start another round.
                    if (!operations.IsBusy) QueuePresets(modelsChanged: true);
                }
            });
        }


        private bool OperationRefreshesModels()
        {
            return operations.IsActive(PaneOperation.LoadingModels) || operations.IsActive(PaneOperation.DeletingModels);
        }


        private bool OperationRefreshesClashTests()
        {
            PaneOperation operation = operations.Active;
            return OperationRefreshesModels() || operation == PaneOperation.Exporting;
        }


        private void ClashTestsChanged(object sender, SavedItemChangedEventArgs e)
        {
            if (OperationRefreshesClashTests())
            {
                return;
            }

            if (Dispatcher.CheckAccess())
            {
                QueueClashTestsRefresh(sender);
            }
            else
            {
                Dispatcher.InvokeAsync(() => QueueClashTestsRefresh(sender));
            }
        }


        private void QueueClashTestsRefresh(object sender)
        {
            Document document = activeDocument;
            if (document == null || !ReferenceEquals(sender, document) || pendingClashTestsRefresh != null)
            {
                return;
            }

            // A native edit can emit several events before its transaction has finished.
            pendingClashTestsRefresh = Dispatcher.InvokeAsync(() =>
            {
                pendingClashTestsRefresh = null;
                if (document.IsDisposed || OperationRefreshesClashTests())
                {
                    return;
                }

                InvalidateExportStatus();
                UploadClashTestCollectionView(document);
            }, DispatcherPriority.Background);
        }


        private void UploadPluginAllStateData()
        {
            UploadItemModelCollectionView(activeDocument);
            UploadClashTestCollectionView(activeDocument);
        }

        #endregion


        #region Basic Upload Methods

        private void UploadClashTestCollectionView(Document document)
        {
            ClashTests = GetUpcomingTests(document);
            NotifyMarksChanged();
        }


        private void UploadItemModelCollectionView(Document document)
        {
            List<ItemFileModel> updatedModels = document != null && document.Models.Count > 0
                ? ClashDetectHelpers.GetModelItemCollection(document)
                : new List<ItemFileModel>();
            if (document != null && ReferenceEquals(document, modelListDocument)
                && itemViewModelList.Count > 0 && updatedModels.Count > 0)
            {
                var previousModels = itemViewModelList.ToDictionary(model => model.Key);
                foreach (ItemFileModel model in updatedModels)
                {
                    if (previousModels.TryGetValue(model.Key, out ItemFileModel previous))
                    {
                        model.IsEnabled = previous.IsEnabled;
                        model.ProjectDiscipline = previous.ProjectDiscipline;
                    }
                }
            }

            itemViewModelList = updatedModels;
            plannedKey = null;
            modelListDocument = document;
            ModelItemCollectionView = new ListCollectionView(itemViewModelList);
            ResetSearch();
        }


        private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs args)
        {
            if (!ReferenceEquals(sender, args.Source))
            {
                return;
            }

            if (SearchTab?.IsSelected == true)
            {
                StartSearchPropertiesLoad();
            }
            else
            {
                PauseSearchPropertiesLoad();
                if (ClashesTab?.IsSelected == true)
                {
                    UploadClashTestCollectionView(activeDocument);
                }
            }
        }


        #endregion


        #region General Commands

        private bool TrySelectProjectFolder(out string selectedPath)
        {
            selectedPath = null;
            using (FolderBrowserDialog dialog = new FolderBrowserDialog())
            {
                dialog.Description = ProjectStructureHelper.SelectProjectFolderDescription;
                dialog.ShowNewFolderButton = false;
                if (!string.IsNullOrEmpty(projectPath) && Directory.Exists(projectPath))
                {
                    dialog.SelectedPath = projectPath;
                }

                while (dialog.ShowDialog(NavisApplication.Gui.MainWindow) == DialogResult.OK)
                {
                    if (string.IsNullOrWhiteSpace(dialog.SelectedPath))
                    {
                        continue;
                    }

                    if (ProjectStructureHelper.HasRequiredProjectFolder(dialog.SelectedPath))
                    {
                        selectedPath = dialog.SelectedPath;
                        return true;
                    }

                    ShowMissingProjectFolderWarning();
                }
            }

            return false;
        }

        private static void ShowMissingProjectFolderWarning()
        {
            MessageBox.Show(NavisApplication.Gui.MainWindow,
                ProjectStructureHelper.MissingRequiredFolderMessage,
                "Выбор проекта", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }


        private void Run_Click(object sender, RoutedEventArgs args)
        {
            if (operations.IsBusy)
            {
                return;
            }

            if (activeDocument == null && NavisApplication.ActiveDocument != null)
            {
                SetActiveDocument(NavisApplication.ActiveDocument);
            }

            Document document = activeDocument;
            if (document == null)
            {
                MessageBox.Show(NavisApplication.Gui.MainWindow, "Нет активного документа Navisworks.",
                    "Загрузка моделей", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (!TrySelectProjectFolder(out string selectedPath))
            {
                return;
            }

            InputPathText = selectedPath;
            if (string.IsNullOrEmpty(projectPath) || !Directory.Exists(projectPath))
            {
                MessageBox.Show(NavisApplication.Gui.MainWindow, "Выбранная папка проекта недоступна.",
                    "Загрузка моделей", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            int initialModelCount = document.Models.Count;
            List<string> fileNames = new List<string>();
            List<string> failedNames = null;
            bool failed = false;
            string step = "Загрузка моделей";
            CancelSearchPropertiesLoad();
            if (!operations.TryEnter(PaneOperation.LoadingModels))
            {
                return;
            }

            try
            {
                // The NWF saved below must not keep the isolated view, and new models would drop the way back.
                RestoreIsolation();
                fileNames = ClashDetectHelpers.GetNavisModels(document, projectPath, out failedNames);

                List<string> outdatedNames = ClashDetectHelpers.GetOutdatedModelNames(document);
                if (failedNames.Count > 0 || outdatedNames.Count > 0)
                {
                    MessageBox.Show(NavisApplication.Gui.MainWindow,
                        DescribeMissingModels(failedNames, outdatedNames),
                        "Загрузка моделей", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }

                if (fileNames.Count == 0 && failedNames.Count == 0)
                {
                    MessageBox.Show(NavisApplication.Gui.MainWindow,
                        $"В папке \"{projectPath}\" не найдено новых моделей (.nwc) для загрузки.",
                        "Загрузка моделей", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else if (fileNames.Count > 0 && ReferenceEquals(document, activeDocument) && !document.IsClear)
                {
                    // Before the save, so the NWF keeps the search sets and the hidden elements.
                    ApplySavedPresets(document);
                    step = "Сохранение NWF";
                    ClashDetectHelpers.SaveAssemblyAsNwf(projectPath, ConfirmNwfOverwrite);
                }
            }
            catch (Exception ex)
            {
                failed = true;
                ShowCommandError(step, ex);
            }
            finally
            {
                // The refresh needs the gate released: it restarts work that skips a busy pane.
                operations.Exit();
                if (failed || fileNames.Count > 0 || document.Models.Count != initialModelCount)
                {
                    InvalidateExportStatus();
                    UploadPluginAllStateData();
                }
            }
        }


        private static string DescribeMissingModels(List<string> failedNames, List<string> outdatedNames)
        {
            List<string> parts = new List<string>();
            if (failedNames.Count > 0)
            {
                parts.Add("Не удалось загрузить:" + Environment.NewLine + string.Join(Environment.NewLine, failedNames));
            }

            if (outdatedNames.Count > 0)
            {
                parts.Add("Не участвуют в проверках (NWC старее исходного файла):" + Environment.NewLine
                    + string.Join(Environment.NewLine, outdatedNames));
            }

            return string.Join(Environment.NewLine + Environment.NewLine, parts);
        }


        /// <summary>Called when loading models would replace an existing NWF that is not the open one.</summary>
        private static bool ConfirmNwfOverwrite(string path)
        {
            return MessageBox.Show(NavisApplication.Gui.MainWindow,
                $"Файл уже существует (изменён {File.GetLastWriteTime(path):g}):{Environment.NewLine}{path}"
                + $"{Environment.NewLine}{Environment.NewLine}Заменить его? Сохранённые в нём проверки и статусы коллизий будут потеряны.",
                "Сохранение NWF", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }


        #endregion


        #region SelectedChangedHandler

        private void Discipline_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!(sender is ComboBox comboBox) || !(comboBox.SelectedItem is Discipline discipline))
            {
                return;
            }

            bool disciplineChanged = false;
            foreach (ItemFileModel model in ModelDataGrid.SelectedItems)
            {
                if (model.ProjectDiscipline != discipline)
                {
                    model.ProjectDiscipline = discipline;
                    disciplineChanged = true;
                }
            }

            comboBox.SelectedIndex = -1;
            if (disciplineChanged)
            {
                ModelItemCollectionView.Refresh();
            }
        }

        #endregion


    }


}
