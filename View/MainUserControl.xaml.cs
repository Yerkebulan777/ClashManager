using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Helpers;
using ClashManager.Logging;
using ClashManager.Models;
using ClashManager.ViewModels;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Forms;
using System.Windows.Input;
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
        private bool searchPropertiesDirty = true;
        private const int MaxValueSuggestions = 2000;
        private const int MaxCachedValueLists = 200;
        private const int MaxShownSuggestions = 200;
        // Distinct model values per property; dropped whenever the model set changes.
        private readonly Dictionary<string, List<string>> valueSuggestionCache = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        private bool updatingSuggestions;
        // At most one value scan runs; the boxes that asked for its property are filled when it finishes.
        // One superseded scan is kept unfinished: the arrow and typing ask for different lists and often alternate.
        private readonly ParkingSlot<NavisSearchHelper.ValueScanSession> parkedValueScan =
            new ParkingSlot<NavisSearchHelper.ValueScanSession>();
        private NavisSearchHelper.ValueScanSession valueScan;
        private string valueScanKey;
        private readonly HashSet<ComboBox> valueScanWaiters = new HashSet<ComboBox>();
        private List<string> valueScanPartial;
        // A value box that asked for suggestions before its property was loaded.
        private ComboBox valueBoxAwaitingProperties;
        private readonly System.Diagnostics.Stopwatch sinceValuesPublished = new System.Diagnostics.Stopwatch();
        private bool conditionsLoaded;
        private Document modelListDocument;
        private NavisSearchHelper.PropertyScanSession propertyScanSession;
        private int searchPropertiesLoadVersion;

        private static readonly string myDocumentsPath = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

        private static readonly string conditionDataPath = Path.Combine(myDocumentsPath, "SearchConditionData");


        public MainUserControl()
        {
            InitializeComponent();
            propertyLabels = (PropertyLabelConverter)Resources["PropertyLabelConverter"];
            DataContext = this;
            ReloadXmlTemplates();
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
            && !operations.IsActive(PaneOperation.Exporting)
            && SelectedExportFormat.HasValue;


        private string GetSelectedTemplateName()
        {
            return string.IsNullOrWhiteSpace(SelectedXmlTemplate)
                ? null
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
        public string SelectedXmlTemplate
        {
            get => selectedXmlTemplate;
            set
            {
                bool changed = selectedXmlTemplate != (value ?? string.Empty);
                selectedXmlTemplate = value ?? string.Empty;
                if (changed)
                {
                    // Deferred: reloading the template list clears and restores the selection in one go.
                    Dispatcher.InvokeAsync(RefreshListForTemplate, DispatcherPriority.Background);
                }

                OnPropertyChanged(nameof(SelectedXmlTemplate));
                OnPropertyChanged(nameof(CanExportReport));
            }
        }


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


        public ObservableCollection<ConditionModel> Conditions { get; } = new ObservableCollection<ConditionModel>();


        private bool isLoadingSearchProperties;
        public bool IsLoadingSearchProperties
        {
            get => isLoadingSearchProperties;
            private set
            {
                if (isLoadingSearchProperties != value)
                {
                    isLoadingSearchProperties = value;
                    OnPropertyChanged(nameof(IsLoadingSearchProperties));
                }
            }
        }


        private Dictionary<string, DataProperty> propertiesByName = new Dictionary<string, DataProperty>();
        private PropertyLabelConverter propertyLabels;
        private ObservableCollection<DataProperty> propertyDataCollection = new ObservableCollection<DataProperty>();
        public ObservableCollection<DataProperty> PropertyDataCollection
        {
            get => propertyDataCollection;
            set
            {
                if (propertyDataCollection != value)
                {
                    propertyDataCollection = value;
                    if (value.Count > 0 && Conditions.Count == 0) Conditions.Add(new ConditionModel());
                    propertiesByName = value.ToDictionary(item => item.Name);
                    propertyLabels.AmbiguousDisplayNames = NavisSearchHelper.GetAmbiguousDisplayNames(value);
                    OnPropertyChanged(nameof(PropertyDataCollection));
                    LogManager.Debug(nameof(MainUserControl), $"PropertyDataCollection count: {propertyDataCollection.Count}");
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
            });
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
            ResetReportSelectionForAnotherFile(document);
            List<ClashTestModel> tests = document != null && !document.IsClear
                ? ClashDetectHelpers.GetClashTestModelCollection(document, excludedReportTests)
                    .OrderBy(test => test.DisplayName, StringComparer.CurrentCulture)
                    .ToList()
                : new List<ClashTestModel>();

            ClashTests = WithUpcomingTests(document, tests);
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
            upcomingTestsKey = null;
            modelListDocument = document;
            ModelItemCollectionView = new ListCollectionView(itemViewModelList);
            CancelSearchPropertiesLoad();
            searchPropertiesDirty = true;
            valueSuggestionCache.Clear();
            DiscardValueScans();
            valueBoxAwaitingProperties = null;
            SearchStatus.ClearValue(TextBlock.TextProperty);
            PropertyDataCollection = new ObservableCollection<DataProperty>();
            if (SearchTab.IsSelected)
            {
                StartSearchPropertiesLoad();
            }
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


        private void EnsureConditionsLoaded()
        {
            if (conditionsLoaded)
            {
                return;
            }

            conditionsLoaded = true;
            try
            {
                var presets = SearchPreset.Load(NavisSearchHelper.ReservedNames(activeDocument));
                PresetList.ItemsSource = presets;
                if (File.Exists(SearchPreset.FilePath))
                {
                    if (presets.Count > 0) PresetList.SelectedIndex = 0;
                    return;
                }

                List<ConditionModel> saved = XmlHelper.DeserializeFromFile<ConditionModel>(conditionDataPath)
                    .Where(model => model.IsValidCondition()).ToList();
                // Files saved before AND/OR support have no OrWithPrevious element: their rows were alternatives to each other.
                bool legacy = saved.Count > 0 && !File.ReadAllText(conditionDataPath).Contains(nameof(ConditionModel.OrWithPrevious));
                foreach (ConditionModel model in saved)
                {
                    model.OrWithPrevious |= legacy;
                    Conditions.Add(model);
                }
            }
            catch (Exception ex)
            {
                // Unreadable saved conditions are reported once and never block the search tab.
                ShowCommandError("Сохранённые условия", ex);
            }
        }


        private void PauseSearchPropertiesLoad()
        {
            searchPropertiesLoadVersion++;
            IsLoadingSearchProperties = false;
        }


        private void CancelSearchPropertiesLoad()
        {
            searchPropertiesLoadVersion++;
            propertyScanSession?.Dispose();
            propertyScanSession = null;
            IsLoadingSearchProperties = false;
        }


        private void StartSearchPropertiesLoad()
        {
            EnsureConditionsLoaded();
            if (!searchPropertiesDirty || operations.IsBusy)
            {
                return;
            }

            Document targetDocument = activeDocument;
            if (targetDocument == null || targetDocument.IsDisposed || targetDocument.IsClear || targetDocument.Models.Count == 0)
            {
                CancelSearchPropertiesLoad();
                PropertyDataCollection = new ObservableCollection<DataProperty>();
                searchPropertiesDirty = false;
                return;
            }

            if (propertyScanSession == null)
            {
                propertyScanSession = NavisSearchHelper.CreatePropertyScan(targetDocument);
            }

            int version = ++searchPropertiesLoadVersion;
            IsLoadingSearchProperties = true;
            Dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(() => ContinueSearchPropertiesLoad(targetDocument, version)));
        }


        private void ContinueSearchPropertiesLoad(Document targetDocument, int version)
        {
            if (version != searchPropertiesLoadVersion || propertyScanSession == null)
            {
                return;
            }

            if (operations.IsBusy || SearchTab?.IsSelected != true)
            {
                PauseSearchPropertiesLoad();
                return;
            }

            if (!ReferenceEquals(targetDocument, activeDocument) || targetDocument.IsDisposed || targetDocument.IsClear)
            {
                CancelSearchPropertiesLoad();
                return;
            }

            try
            {
                if (!propertyScanSession.Step(35))
                {
                    Dispatcher.BeginInvoke(
                        DispatcherPriority.Background,
                        new Action(() => ContinueSearchPropertiesLoad(targetDocument, version)));
                    return;
                }

                CompleteSearchPropertiesLoad();

                ComboBox awaiting = valueBoxAwaitingProperties;
                valueBoxAwaitingProperties = null;
                if (awaiting?.IsKeyboardFocusWithin == true)
                {
                    ShowValueSuggestions(awaiting, true);
                }
            }
            catch (Exception ex)
            {
                LogManager.Error(nameof(MainUserControl), "Failed to load search properties.", ex);
                CancelSearchPropertiesLoad();
            }
        }


        private void CompleteSearchPropertiesLoad()
        {
            PropertyDataCollection = propertyScanSession.BuildResult();
            CancelSearchPropertiesLoad();
            searchPropertiesDirty = false;
            // Only the postponed-search message: a result count stays.
            if (SearchStatus.Text == PropertiesLoadingMessage) SearchStatus.ClearValue(TextBlock.TextProperty);
        }


        private const string PropertiesLoadingMessage = "Свойства модели ещё загружаются. Повторите через несколько секунд.";


        // A property the model lacks would otherwise be searched for through the whole model on the UI thread.
        private const int MaxSyncPropertyScanMs = 2000;


        // Properties for a search over `Conditions`, or null (with the status set) while they are still loading. An
        // unfinished load is scanned only until their properties turn up; the caller restarts it for the rest.
        private Dictionary<string, DataProperty> TryGetSearchProperties()
        {
            EnsureConditionsLoaded();
            if (!searchPropertiesDirty)
            {
                return propertiesByName;
            }

            if (propertyScanSession == null)
            {
                propertyScanSession = NavisSearchHelper.CreatePropertyScan(activeDocument);
            }

            try
            {
                List<string> required = Conditions.Select(row => row.SelectedDataPropertyName).ToList();
                if (!propertyScanSession.Step(MaxSyncPropertyScanMs, required))
                {
                    if (NavisSearchHelper.HasProperties(propertyScanSession.Found, required))
                    {
                        return propertyScanSession.Found;
                    }

                    LogManager.Info(nameof(MainUserControl), "Search postponed: condition properties are still loading.");
                    SearchStatus.Text = PropertiesLoadingMessage;
                    return null;
                }

                CompleteSearchPropertiesLoad();
            }
            catch
            {
                CancelSearchPropertiesLoad();
                throw;
            }

            return propertiesByName;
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
            List<string> projectModelPaths = null;
            List<string> failedNames = null;
            bool failed = false;
            CancelSearchPropertiesLoad();
            if (!operations.TryEnter(PaneOperation.LoadingModels))
            {
                return;
            }

            try
            {
                fileNames = ClashDetectHelpers.GetNavisModels(document, projectPath, out projectModelPaths, out failedNames);
            }
            catch (Exception ex)
            {
                failed = true;
                ShowCommandError("Загрузка моделей", ex);
            }
            finally
            {
                operations.Exit();
                if (failed || fileNames.Count > 0 || document.Models.Count != initialModelCount)
                {
                    InvalidateExportStatus();
                    UploadPluginAllStateData();
                }
            }

            if (failed)
            {
                return;
            }

            List<string> outdatedNames = ClashDetectHelpers.GetOutdatedModelNames(document);
            if (failedNames.Count > 0 || outdatedNames.Count > 0)
            {
                MessageBox.Show(NavisApplication.Gui.MainWindow,
                    DescribeMissingModels(failedNames, outdatedNames),
                    "Загрузка моделей", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }

            if (fileNames.Count == 0 && failedNames.Count > 0)
            {
                return;
            }

            if (fileNames.Count == 0)
            {
                MessageBox.Show(NavisApplication.Gui.MainWindow,
                    $"В папке \"{projectPath}\" не найдено новых моделей (.nwc) для загрузки.",
                    "Загрузка моделей", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (ReferenceEquals(document, activeDocument) && !document.IsClear)
            {
                try
                {
                    ClashDetectHelpers.SaveAssemblyAsNwf(projectPath, projectModelPaths, ConfirmNwfOverwrite);
                }
                catch (Exception ex)
                {
                    ShowCommandError("Сохранение NWF", ex);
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


        private static void SaveUpdatedDocument(Document document)
        {
            try
            {
                string filePath = ExportHelpers.GetDocumentFilePath(document);
                if (!Uri.TryCreate(filePath, UriKind.Absolute, out Uri fileUri) || !fileUri.IsFile)
                {
                    return;
                }

                string localPath = fileUri.LocalPath;
                string extension = Path.GetExtension(localPath);
                if (string.Equals(extension, ".nwf", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(extension, ".nwd", StringComparison.OrdinalIgnoreCase))
                {
                    document.SaveFile(localPath);
                    LogManager.Info(nameof(MainUserControl), $"Saved '{localPath}' after updating clash tests.");
                }
            }
            catch (Exception ex)
            {
                ShowCommandError("Автосохранение файла Navisworks", ex);
            }
        }


        private void ReloadXmlTemplates()
        {
            string previous = SelectedXmlTemplate;
            List<KeyValuePair<string, string>> files = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>(string.Empty, "(По умолчанию: 50 / 100 мм)")
            };
            files.AddRange(ClashTemplateImporter.GetTemplateFiles()
                .Select(path => new KeyValuePair<string, string>(path, Path.GetFileNameWithoutExtension(path))));
            XmlTemplateFiles = files;
            SelectedXmlTemplate = files.Any(file => file.Key == previous) ? previous : string.Empty;
        }


        private void XmlTemplates_DropDownOpened(object sender, EventArgs args)
        {
            ReloadXmlTemplates();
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
                    if (!ClashTemplateImporter.HasClashTests(dialog.FileName))
                    {
                        throw new InvalidOperationException("В файле нет проверок коллизий (clashtest).");
                    }

                    Directory.CreateDirectory(ClashTemplateImporter.TemplatesDirectory);
                    string target = Path.Combine(ClashTemplateImporter.TemplatesDirectory, Path.GetFileName(dialog.FileName));
                    if (!string.Equals(Path.GetFullPath(dialog.FileName), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                    {
                        if (File.Exists(target)
                            && MessageBox.Show(NavisApplication.Gui.MainWindow,
                                $"Шаблон «{Path.GetFileName(target)}» уже есть в папке шаблонов. Заменить?",
                                "Добавление шаблона", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                        {
                            return;
                        }

                        File.Copy(dialog.FileName, target, true);
                    }

                    SelectedXmlTemplate = target;
                    ReloadXmlTemplates();
                }
                catch (Exception ex)
                {
                    ShowCommandError("Добавление шаблона", ex);
                }
            }
        }


        /// <summary>Imports the XML template into the document and runs only the tests it brought in.</summary>
        private ClashRebuildResult RunXmlTemplate(Document document, DocumentClashTests clashData, string path, bool groupResults)
        {
            if (!File.Exists(path))
            {
                ReloadXmlTemplates();
                throw new FileNotFoundException(
                    $"XML-шаблон не найден. Положите файлы в папку:{Environment.NewLine}{ClashTemplateImporter.TemplatesDirectory}");
            }

            return ClashTemplateImporter.ImportAndRun(document, clashData, path, itemViewModelList, groupResults);
        }


        private void ExportFormat_SelectionChanged(object sender, SelectionChangedEventArgs args)
        {
            OnPropertyChanged(nameof(CanExportReport));
        }


        private bool IsCurrentDocument(Document document) =>
            ReferenceEquals(document, activeDocument) && !document.IsDisposed && !document.IsClear
            && ReferenceEquals(document, NavisApplication.ActiveDocument);


        private bool TryPrepareReport(Document document, out int removedDuplicates)
        {
            removedDuplicates = 0;
            DocumentClashTests clashData = document.GetClash()?.TestsData
                ?? throw new InvalidOperationException("Проверки коллизий недоступны.");

            // Only the built-in rebuild uses the item list that drops outdated models; XML templates use their own search sets.
            if (SelectedXmlTemplate.Length == 0)
            {
                List<string> outdatedNames = ClashDetectHelpers.GetOutdatedModelNames(document);
                if (outdatedNames.Count > 0 && MessageBox.Show(NavisApplication.Gui.MainWindow,
                        DescribeMissingModels(new List<string>(), outdatedNames)
                        + Environment.NewLine + Environment.NewLine + "Создать отчёт без них?",
                        "Проверка коллизий", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                {
                    return false;
                }
            }

            int manualCount = clashData.RootTests().OfType<ClashTest>()
                .Count(test => !ClashTestOptimizationHelper.TryExtractManagedTestKey(test.DisplayName, out _, out _));
            if (manualCount > 0 && MessageBox.Show(NavisApplication.Gui.MainWindow,
                    "Перед запуском будут удалены все текущие проверки и их результаты, "
                    + $"в том числе созданные не плагином: {manualCount}. Продолжить?",
                    "Проверка коллизий", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                return false;
            }

            string path = SelectedXmlTemplate;
            ClashRebuildResult update = path.Length > 0
                ? RunXmlTemplate(document, clashData, path, AutoGroupResults)
                : ClashDetectHelpers.RebuildClashTests(document, clashData, itemViewModelList,
                    skipComplete: false, groupResults: AutoGroupResults, clearExistingTests: true);

            if (!IsCurrentDocument(document))
            {
                return false;
            }

            if (!update.HasEnoughModels)
            {
                MessageBox.Show(NavisApplication.Gui.MainWindow, "Включите хотя бы две модели и назначьте им дисциплины.",
                    "Проверка коллизий", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }

            if (update.WasCanceled)
            {
                ExportStatusText = ClashStatusFormatter.ClashUpdateText(update);
                ExportStatusToolTip = ClashStatusFormatter.ClashUpdateToolTip(update);
                return false;
            }

            if (!update.CanExport(clashData.RootTests().Count))
            {
                throw new InvalidOperationException(update.PendingRunCount == 0
                    ? "Нет проверок для запуска. Проверьте выбранные модели и дисциплины."
                    : "Выполнены не все проверки документа. Отчёт не создан.");
            }

            if (update.WasProcessingCanceled && MessageBox.Show(NavisApplication.Gui.MainWindow,
                    "Все проверки выполнены, но обработка результатов прервана: "
                    + "в отчёте могут остаться дубли изоляции и несгруппированные коллизии. Создать отчёт?",
                    "Проверка коллизий", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                return false;
            }

            removedDuplicates = update.RemovedDuplicateCount;
            SaveUpdatedDocument(document);
            return IsCurrentDocument(document);
        }


        private void Export_Click(object sender, RoutedEventArgs args)
        {
            Document document = activeDocument;
            if (document == null || !IsCurrentDocument(document) || !CanExportReport
                || !(SelectedExportFormat is ClashExportFormat format))
            {
                return;
            }

            // Checked before the rebuild, which deletes the current tests.
            UploadClashTestCollectionView(document);
            if (ClashTests.Count > 0 && ClashTests.All(test => !test.IsInReport))
            {
                // With the upcoming tests listed, nothing checked means an empty report; otherwise new ones may appear.
                if (TestListNotice.Length == 0)
                {
                    MessageBox.Show(NavisApplication.Gui.MainWindow, "Отметьте хотя бы одну проверку для отчёта.",
                        "Экспорт отчёта", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                if (MessageBox.Show(NavisApplication.Gui.MainWindow,
                        "Все показанные проверки сняты с отчёта, в него попадут только новые. Продолжить?",
                        "Экспорт отчёта", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                {
                    return;
                }
            }

            if (!operations.TryEnter(PaneOperation.Exporting))
            {
                return;
            }

            try
            {
                OnPropertyChanged(nameof(CanExportReport));
                string templateName = GetSelectedTemplateName();
                if (!ExportHelpers.TryResolveDocumentReportTarget(ExportHelpers.GetDocumentFilePath(document), templateName, out _, out string error))
                {
                    MessageBox.Show(NavisApplication.Gui.MainWindow, error, "Экспорт отчёта", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                pendingClashTestsRefresh?.Abort();
                pendingClashTestsRefresh = null;
                PauseSearchPropertiesLoad();
                InvalidateExportStatus();
                if (!TryPrepareReport(document, out int removedDuplicates))
                {
                    return;
                }

                System.Windows.Input.Cursor previousCursor = Mouse.OverrideCursor;
                ClashReportBatchExportResult result;
                Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
                try
                {
                    result = ExportHelpers.ExportNextToDocument(document, format, templateName, removedDuplicates, excludedReportTests);
                }
                finally
                {
                    Mouse.OverrideCursor = previousCursor;
                }

                string timestamp = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                if (result.IsSuccess)
                {
                    ExportStatusText = ClashStatusFormatter.ExportSuccessText(result, timestamp);
                    ExportStatusToolTip = ClashStatusFormatter.FileListPreview(result.SavedFiles, 20);
                    LogManager.Info(nameof(MainUserControl), $"Exported {result.SavedFiles.Count} clash report(s) to '{result.TargetDirectory}'.");
                }
                else if (result.CancelNotice != null)
                {
                    ExportStatusText = ClashStatusFormatter.ExportCanceledText(result, timestamp);
                    ExportStatusToolTip = ClashStatusFormatter.ExportCanceledMessage(result);

                    MessageBox.Show(NavisApplication.Gui.MainWindow, ExportStatusToolTip, "Экспорт отчёта", MessageBoxButtons.OK,
                        result.Errors.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
                }
                else if (result.SavedFiles.Count > 0)
                {
                    ExportStatusText = ClashStatusFormatter.ExportPartialText(result, timestamp);
                    ExportStatusToolTip = ClashStatusFormatter.ExportPartialToolTip(result);
                    LogManager.Info(nameof(MainUserControl), $"Exported {result.SavedFiles.Count} clash report(s) to '{result.TargetDirectory}' with {result.Errors.Count} error(s).");

                    MessageBox.Show(NavisApplication.Gui.MainWindow, ClashStatusFormatter.ExportPartialMessage(result),
                        "Экспорт отчёта", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                else
                {
                    InvalidateExportStatus();
                    MessageBox.Show(NavisApplication.Gui.MainWindow, ClashStatusFormatter.ExportFailureMessage(result),
                        "Экспорт отчёта", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }

                string emptyWarning = ClashStatusFormatter.EmptySelectionWarning(result.EmptyTestNames);
                if (emptyWarning != null)
                {
                    MessageBox.Show(NavisApplication.Gui.MainWindow, emptyWarning,
                        "Экспорт отчёта", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            catch (Exception ex)
            {
                InvalidateExportStatus();
                ShowCommandError("Экспорт отчёта", ex);
            }
            finally
            {
                operations.Exit();
                if (activeDocument != null && !activeDocument.IsDisposed)
                {
                    UploadClashTestCollectionView(activeDocument);
                }

                OnPropertyChanged(nameof(CanExportReport));
            }
        }


        #endregion


        #region SearchConditionCommands

        private void AddCondition_Click(object sender, RoutedEventArgs args)
        {
            if (PropertyDataCollection.Count > 0)
            {
                Conditions.Add(new ConditionModel());
            }
            else
            {
                LogManager.Warn(nameof(MainUserControl),
                    $"Add condition ignored: no properties loaded (dirty={searchPropertiesDirty}, loading={IsLoadingSearchProperties}).");
            }
        }


        // WPF can replace the editor text and select it all when the list changes.
        private void UpdateSuggestions(ComboBox box, Action<string> update, bool openDropDown)
        {
            if (updatingSuggestions) return;
            updatingSuggestions = true;
            try
            {
                var editor = box.Template?.FindName("PART_EditableTextBox", box) as System.Windows.Controls.TextBox;
                string text = editor?.Text ?? box.Text ?? string.Empty;
                int caret = editor?.SelectionStart ?? text.Length;
                int length = editor?.SelectionLength ?? 0;
                update(text);
                box.SetCurrentValue(ComboBox.TextProperty, text);
                if (openDropDown || !box.HasItems)
                    box.IsDropDownOpen = box.HasItems;
                editor?.Select(caret, length);
            }
            finally
            {
                updatingSuggestions = false;
            }
        }

        private void SearchPropertyTextChanged(object sender, TextChangedEventArgs args)
        {
            var box = (ComboBox)sender;
            if (updatingSuggestions || !(box.ItemsSource is ListCollectionView view)
                || !(args.OriginalSource is System.Windows.Controls.TextBox editor) || !editor.IsKeyboardFocused)
                return;

            if (box.SelectedItem is DataProperty selected && selected.DisplayName == editor.Text)
                return;

            UpdateSuggestions(box, text =>
            {
                box.SetCurrentValue(ComboBox.SelectedIndexProperty, -1);
                string query = text.Trim();
                view.Filter = item =>
                {
                    var property = (DataProperty)item;
                    return property.DisplayName.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                        || property.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
                };
            }, true);
        }

        private void SearchPropertyLostFocus(object sender, KeyboardFocusChangedEventArgs args)
        {
            var box = (ComboBox)sender;
            if (!box.IsKeyboardFocusWithin && !box.IsDropDownOpen)
                ResetPropertyFilter(box);
        }

        private void SearchPropertyClosed(object sender, EventArgs args)
        {
            var box = (ComboBox)sender;
            if (box.HasItems || !box.IsKeyboardFocusWithin)
                ResetPropertyFilter(box);
        }

        private void ResetPropertyFilter(ComboBox box)
        {
            if (updatingSuggestions || !(box.ItemsSource is ListCollectionView view) || view.Filter == null)
                return;

            updatingSuggestions = true;
            try
            {
                view.Filter = null;
                box.GetBindingExpression(ComboBox.SelectedValueProperty)?.UpdateTarget();
                box.Text = (box.SelectedItem as DataProperty)?.DisplayName ?? string.Empty;
            }
            finally
            {
                updatingSuggestions = false;
            }
        }

        private void SearchDataPropertyChanged(object sender, SelectionChangedEventArgs args)
        {
            if (sender is ComboBox comboBox && comboBox.SelectedItem is DataProperty dataProperty)
            {
                if (comboBox.DataContext is ConditionModel condition)
                {
                    condition.SelectedDataPropertyName = dataProperty.Name;
                    List<SearchConditionComparison> comparisons = NavisSearchHelper.GetComparisons(dataProperty.Value);
                    if (!comparisons.Contains(condition.SearchConditionComparison))
                    {
                        condition.SearchConditionComparison = SearchConditionComparison.None;
                    }

                    condition.SearchConditionComparisonList = comparisons;
                }
            }
        }


        private void SearchComparisonChanged(object sender, SelectionChangedEventArgs args)
        {
            if (sender is ComboBox comboBox
                && comboBox.SelectedItem is SearchConditionComparison comparison
                && comboBox.DataContext is ConditionModel condition
                && condition.SearchConditionComparison != comparison)
            {
                condition.SearchConditionComparison = comparison;
            }
        }


        // Values depend on the other rows ANDed with this one, so the cache key carries them.
        private static string GetSuggestionKey(ConditionModel condition, List<List<ConditionModel>> filters)
        {
            // \u001d separates the clauses: «A или B» and «A и B» must not share a list.
            return condition.SelectedDataPropertyName + string.Concat(filters.Select(clause => "\u001d" + string.Concat(clause.Select(filter =>
                $"\u001f{filter.SelectedDataPropertyName}\u001e{filter.SearchConditionComparison}\u001e{filter.ConditionValue}"))));
        }


        // The cached values; while they are being scanned, the part published so far or null.
        private List<string> GetValueSuggestions(ComboBox waiter, ConditionModel condition)
        {
            string propertyName = condition.SelectedDataPropertyName;
            if (string.IsNullOrEmpty(propertyName) || operations.IsBusy
                || activeDocument == null || activeDocument.IsDisposed || activeDocument.IsClear)
            {
                return new List<string>();
            }

            List<List<ConditionModel>> filters = GetBoxFilters(waiter, condition);
            string key = GetSuggestionKey(condition, filters);
            if (valueSuggestionCache.TryGetValue(key, out List<string> values))
            {
                if (valueScan == null) ShowValueColumnState(values);
                return values;
            }

            if (valueScan != null && valueScanKey == key)
            {
                valueScanWaiters.Add(waiter);
                return valueScanPartial;
            }

            // The property scan may not have reached the property yet: nothing to cache then.
            propertiesByName.TryGetValue(propertyName, out DataProperty property);
            if (!NavisSearchHelper.SupportsSuggestions(property))
            {
                if (property == null && searchPropertiesDirty) valueBoxAwaitingProperties = waiter;
                return new List<string>();
            }

            NavisSearchHelper.ValueScanSession session = parkedValueScan.Take(key);
            if (session == null)
            {
                try
                {
                    session = new NavisSearchHelper.ValueScanSession(activeDocument, property, MaxValueSuggestions, filters, propertiesByName);
                }
                catch (Exception ex)
                {
                    // Suggestions are a convenience: a failed scan must not block typing the value by hand, and is retried next time.
                    LogManager.Error(nameof(MainUserControl), $"Failed to start value suggestions for '{propertyName}'.", ex);
                    return new List<string>();
                }
            }

            if (valueScan != null)
            {
                parkedValueScan.Park(valueScanKey, valueScan);
                valueScan = null;
            }

            CancelValueScan();
            valueScan = session;
            valueScanKey = key;
            // A resumed scan already has values to show; a new one has none.
            valueScanPartial = session.Count > 0 ? session.Snapshot() : null;
            valueScanWaiters.Add(waiter);
            sinceValuesPublished.Restart();
            ValueColumn.Header = "Подбираю…";
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => ContinueValueScan(session)));
            return valueScanPartial;
        }


        private void ContinueValueScan(NavisSearchHelper.ValueScanSession session)
        {
            if (session != valueScan)
            {
                return;
            }

            if (operations.IsBusy || activeDocument == null || activeDocument.IsDisposed || activeDocument.IsClear)
            {
                DiscardValueScans();
                return;
            }

            try
            {
                if (!session.Step(35))
                {
                    if (NavisSearchHelper.ShouldPublishPartial(session.Count, valueScanPartial?.Count ?? 0, sinceValuesPublished.ElapsedMilliseconds))
                    {
                        valueScanPartial = session.Snapshot();
                        sinceValuesPublished.Restart();
                        ShowScannedValues(valueScanWaiters.ToList(), valueScanKey, valueScanPartial, false);
                    }

                    Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => ContinueValueScan(session)));
                    return;
                }

                string key = valueScanKey;
                List<ComboBox> waiters = valueScanWaiters.ToList();
                if (valueSuggestionCache.Count >= MaxCachedValueLists)
                {
                    valueSuggestionCache.Clear();
                }

                List<string> values = session.BuildResult();
                valueSuggestionCache[key] = values;
                CancelValueScan();
                ShowValueColumnState(values);
                ShowScannedValues(waiters, key, values, true);
            }
            catch (Exception ex)
            {
                LogManager.Error(nameof(MainUserControl), $"Failed to load value suggestions for '{valueScan?.PropertyName}'.", ex);
                CancelValueScan();
            }
        }


        // Fills the boxes waiting for `key` from a running (`finished` false) or completed scan.
        private void ShowScannedValues(List<ComboBox> waiters, string key, List<string> values, bool finished)
        {
            foreach (ComboBox waiter in waiters)
            {
                if (!waiter.IsLoaded || !(waiter.DataContext is ConditionModel condition))
                {
                    continue;
                }

                if (GetSuggestionKey(condition, GetBoxFilters(waiter, condition)) != key)
                {
                    // The row changed mid-scan. Only the box in use may start the next scan: two would keep cancelling each other.
                    if (finished && waiter.IsKeyboardFocusWithin) ShowValueSuggestions(waiter, waiter.IsDropDownOpen);
                }
                else if (waiter.ItemsSource is ObservableCollection<string> shown && shown.Count > 0)
                {
                    // Filtered by the query in Tag: after picking with the arrows the box text is the picked value.
                    UpdateSuggestions(waiter, text => NavisSearchHelper.MergeSuggestions(shown,
                        NavisSearchHelper.FilterSuggestions(values, waiter.Tag as string, GetShownLimit(waiter))), false);
                }
                else
                {
                    ShowValueSuggestions(waiter, waiter.IsKeyboardFocusWithin);
                }
            }
        }


        private void ShowValueColumnState(List<string> values)
        {
            // The scan stops at the cap, so a value the user knows may be missing.
            ValueColumn.Header = values.Count >= MaxValueSuggestions ? "Значение (не все)" : "Значение";
        }


        // Both scans read the current model: neither survives its change.
        private void DiscardValueScans()
        {
            parkedValueScan.Dispose();
            CancelValueScan();
        }


        private void CancelValueScan()
        {
            valueScan?.Dispose();
            valueScan = null;
            valueScanKey = null;
            valueScanPartial = null;
            valueScanWaiters.Clear();
            ValueColumn.Header = "Значение";
        }


        // Fills the dropdown with the model values that match what is typed; ItemsSource swaps must not clobber the text.
        private void ShowValueSuggestions(ComboBox comboBox, bool openDropDown)
        {
            if (!(comboBox.DataContext is ConditionModel condition))
            {
                return;
            }

            List<string> all = GetValueSuggestions(comboBox, condition);
            // Clear stale suggestions while a different property is being scanned.
            if (all == null && comboBox.ItemsSource == null) return;

            UpdateSuggestions(comboBox, text =>
            {
                if (comboBox.Tag != null) comboBox.Tag = text;
                comboBox.ItemsSource = all == null ? null
                    : new ObservableCollection<string>(
                        NavisSearchHelper.FilterSuggestions(all, comboBox.Tag as string, GetShownLimit(comboBox)));
            }, openDropDown);
        }


        // A value box's Tag: null after the arrow (offer every value of the property), else the typed query, which also
        // narrows the values by the other rows.
        private List<List<ConditionModel>> GetBoxFilters(ComboBox box, ConditionModel condition)
        {
            return box.Tag == null
                ? new List<List<ConditionModel>>()
                : NavisSearchHelper.GetSuggestionFilters(Conditions, condition);
        }


        private static int GetShownLimit(ComboBox box) => box.Tag == null ? MaxValueSuggestions : MaxShownSuggestions;


        private void SearchValueTextChanged(object sender, TextChangedEventArgs args)
        {
            // Only react to typing: programmatic text changes and picking a suggestion must not reopen the list.
            if (updatingSuggestions
                || !(sender is ComboBox comboBox)
                || !comboBox.IsKeyboardFocusWithin
                || (comboBox.SelectedItem is string picked && picked == comboBox.Text))
            {
                return;
            }

            comboBox.Tag = comboBox.Text ?? string.Empty;
            ShowValueSuggestions(comboBox, true);
        }


        private void SearchValueDropDownOpened(object sender, EventArgs args)
        {
            // Opened by the user (arrow, F4), not by the typing above.
            if (!updatingSuggestions && sender is ComboBox comboBox)
            {
                comboBox.Tag = null;
                ShowValueSuggestions(comboBox, false);
            }
        }


        private void RemoveCondition_Click(object sender, RoutedEventArgs args)
        {
            if (sender is FrameworkElement button && button.DataContext is ConditionModel row)
                Conditions.Remove(row);
        }


        private void Search_Click(object sender, RoutedEventArgs args)
        {
            RunOverConditions("Search", "Поиск и сохранение заготовки", properties =>
            {
                var (saved, presets, presetExisted, matchCount) = NavisSearchHelper.SearchByConditions(activeDocument, Conditions, properties);
                string status = presetExisted ? "Заготовка уже сохранена" : "Заготовка сохранена";
                PresetList.ItemsSource = presets;
                // The editor already contains the saved rows. Keep its bindings and suggestion state.
                PresetList.SelectionChanged -= PresetChanged;
                try
                {
                    PresetList.SelectedItem = saved;
                }
                finally
                {
                    PresetList.SelectionChanged += PresetChanged;
                }
                SearchStatus.Text = $"Найдено: {matchCount}. {status}.";
            });
        }

        private void Isolate_Click(object sender, RoutedEventArgs args)
        {
            RunOverConditions("Isolate", "Изолирование найденного", properties =>
            {
                int matchCount = NavisSearchHelper.IsolateByConditions(activeDocument, Conditions, properties);
                SearchStatus.Text = matchCount == 0
                    ? "Ничего не найдено — вид не изменён."
                    : $"Изолировано: {matchCount}. Остальные элементы скрыты.";
            });
        }

        private void RunOverConditions(string logName, string errorCaption, Action<Dictionary<string, DataProperty>> command)
        {
            if (activeDocument == null || Conditions.Count == 0 || !operations.TryEnter(PaneOperation.Searching))
            {
                LogManager.Warn(nameof(MainUserControl),
                    $"{logName} ignored: document={(activeDocument == null ? "null" : "set")}, conditions={Conditions.Count}, active={operations.Active}.");
                return;
            }

            try
            {
                SearchStatus.ClearValue(TextBlock.TextProperty);
                var properties = TryGetSearchProperties();
                if (properties != null) command(properties);
            }
            catch (CanceledOperationException)
            {
                LogManager.Info(nameof(MainUserControl), $"{logName} by properties was canceled by the user.");
            }
            catch (Exception ex)
            {
                ShowCommandError(errorCaption, ex);
            }
            finally
            {
                operations.Exit();
                StartSearchPropertiesLoad();
            }
        }

        private static void ShowCommandError(string caption, Exception error)
        {
            LogManager.Error(nameof(MainUserControl), $"Command failed: {caption}", error);
            MessageBox.Show(NavisApplication.Gui.MainWindow, error.Message, caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }


        private void LoadConditionsXml_Click(object sender, RoutedEventArgs args)
        {
            using (OpenFileDialog dialog = new OpenFileDialog())
            {
                dialog.Filter = "XML (*.xml)|*.xml";
                dialog.Title = "Наборы поиска (selectionset)";
                if (dialog.ShowDialog() != DialogResult.OK)
                {
                    return;
                }

                try
                {
                    List<string> skipped = new List<string>();
                    List<ConditionModel> rows = ClashTemplateImporter.ReadSearchConditions(
                        activeDocument.Units, dialog.FileName, new HashSet<string>(PropertyDataCollection.Select(property => property.Name)), skipped);
                    if (rows.Count == 0)
                    {
                        throw new InvalidOperationException("Нет подходящих условий поиска (selectionset)."
                            + (skipped.Count > 0 ? "\n" + string.Join("\n", skipped) : string.Empty));
                    }

                    if (Conditions.Count == 1 && string.IsNullOrEmpty(Conditions[0].SelectedDataPropertyName)
                        && string.IsNullOrEmpty(Conditions[0].ConditionValue))
                        Conditions.Clear();
                    rows.ForEach(Conditions.Add);
                    if (skipped.Count > 0)
                    {
                        MessageBox.Show(NavisApplication.Gui.MainWindow, "Пропущено:\n" + string.Join("\n", skipped),
                            "Загрузка условий", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                }
                catch (Exception ex)
                {
                    ShowCommandError("Загрузка условий", ex);
                }
            }
        }


        private void PresetChanged(object sender, SelectionChangedEventArgs args)
        {
            if (!(PresetList.SelectedItem is SearchPreset preset)) return;
            SearchStatus.ClearValue(TextBlock.TextProperty);
            Conditions.Clear();
            foreach (var row in preset.Rows) Conditions.Add(row.Copy());
        }

        private void NewPreset_Click(object sender, RoutedEventArgs args)
        {
            SearchStatus.ClearValue(TextBlock.TextProperty);
            PresetList.SelectedIndex = -1;
            Conditions.Clear();
            Conditions.Add(new ConditionModel());
        }

        private void DeletePreset_Click(object sender, RoutedEventArgs args)
        {
            if (!(PresetList.SelectedItem is SearchPreset preset)) return;
            if (MessageBox.Show(NavisApplication.Gui.MainWindow, $"Удалить заготовку «{preset.Name}»?",
                "Исключения", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

            try
            {
                PresetList.ItemsSource = SearchPreset.Delete(preset.Name, NavisSearchHelper.ReservedNames(activeDocument));
                SearchStatus.ClearValue(TextBlock.TextProperty);
                Conditions.Clear();
                if (PresetList.Items.Count > 0) PresetList.SelectedIndex = 0;
                else Conditions.Add(new ConditionModel());
            }
            catch (Exception ex)
            {
                ShowCommandError("Удаление заготовки", ex);
            }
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
