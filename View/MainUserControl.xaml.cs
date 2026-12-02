using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Helpers;
using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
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
using UserControl = System.Windows.Controls.UserControl;


namespace ClashManager
{
    public partial class MainUserControl : UserControl, INotifyPropertyChanged
    {
        private Document activeDocument { get; set; }
        private List<ItemFileModel> itemViewModelList = new List<ItemFileModel>();
        private volatile bool isLoadingModels;
        private bool isUpdatingClashes;
        private bool isSearching;
        private bool isExporting;
        private bool isReportExported;
        private bool searchPropertiesDirty = true;
        private bool conditionsLoaded;
        private Document modelListDocument;
        private NavisSearchHelper.PropertyScanSession propertyScanSession;
        private int searchPropertiesLoadVersion;

        private static readonly string myDocumentsPath = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

        private static readonly string conditionDataPath = Path.Combine(myDocumentsPath, "SearchConditionData");


        public MainUserControl()
        {
            InitializeComponent();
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
                        modelItemlViewData.GroupDescriptions.Clear();
                        modelItemlViewData.SortDescriptions.Add(new SortDescription(nameof(ItemFileModel.ProjectDiscipline), ListSortDirection.Ascending));
                        modelItemlViewData.SortDescriptions.Add(new SortDescription(nameof(ItemFileModel.SortedName), ListSortDirection.Ascending));
                        modelItemlViewData.SortDescriptions.Add(new SortDescription(nameof(ItemFileModel.DigitName), ListSortDirection.Ascending));
                        modelItemlViewData.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ItemFileModel.ProjectDiscipline)));
                    }
                }

                UpdateModelGridGrouping(value != null && value.Count > 0);
                OnPropertyChanged(nameof(ModelItemCollectionView));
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
                OnPropertyChanged(nameof(CanExportReport));
            }
        }


        public bool CanExportReport => ClashTests.Count > 0 && !isExporting && !isUpdatingClashes && !isReportExported;


        private void SetReportExported(bool value)
        {
            if (isReportExported != value)
            {
                isReportExported = value;
                OnPropertyChanged(nameof(CanExportReport));
            }
        }


        private List<KeyValuePair<Guid, string>> templateTestOptions = new List<KeyValuePair<Guid, string>>();
        public List<KeyValuePair<Guid, string>> TemplateTestOptions
        {
            get => templateTestOptions;
            set
            {
                templateTestOptions = value;
                OnPropertyChanged(nameof(TemplateTestOptions));
            }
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


        private string selectedXmlTemplate;
        public string SelectedXmlTemplate
        {
            get => selectedXmlTemplate;
            set
            {
                selectedXmlTemplate = value;
                OnPropertyChanged(nameof(SelectedXmlTemplate));
            }
        }


        private Guid selectedTemplateId = Guid.Empty;
        public Guid SelectedTemplateId
        {
            get => selectedTemplateId;
            set
            {
                if (selectedTemplateId != value)
                {
                    selectedTemplateId = value;
                    OnPropertyChanged(nameof(SelectedTemplateId));
                }
            }
        }


        private bool skipCompleteTests = true;
        public bool SkipCompleteTests
        {
            get => skipCompleteTests;
            set
            {
                if (skipCompleteTests != value)
                {
                    skipCompleteTests = value;
                    OnPropertyChanged(nameof(SkipCompleteTests));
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


        private ObservableCollection<DataProperty> propertyDataCollection = new ObservableCollection<DataProperty>();
        public ObservableCollection<DataProperty> PropertyDataCollection
        {
            get => propertyDataCollection;
            set
            {
                if (propertyDataCollection != value)
                {
                    propertyDataCollection = value;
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


        private void ClearExportStatus()
        {
            SetReportExported(false);
            ExportStatusText = string.Empty;
            ExportStatusToolTip = null;
        }


        private void SetActiveDocument(Document document)
        {
            if (!ReferenceEquals(activeDocument, document))
            {
                ClearExportStatus();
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
            }
        }


        private void DocumentFileNameChanged(object sender, EventArgs e)
        {
            Dispatcher.Invoke(ClearExportStatus);
        }


        private void ModelCollectionChanged(object sender, EventArgs e)
        {
            if (isLoadingModels)
            {
                return;
            }

            Dispatcher.Invoke(() =>
            {
                if (!isLoadingModels)
                {
                    UploadPluginAllStateData();
                }
            });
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
            List<ClashTestModel> tests = document != null && !document.IsClear
                ? ClashDetectHelpers.GetClashTestModelCollection(document)
                    .OrderBy(test => test.DisplayName)
                    .ToList()
                : new List<ClashTestModel>();

            ClashTests = tests;

            List<KeyValuePair<Guid, string>> options = new List<KeyValuePair<Guid, string>>(tests.Count + 1)
            {
                new KeyValuePair<Guid, string>(Guid.Empty, "(По умолчанию: 50 / 100 мм)")
            };
            options.AddRange(tests.Select(test => new KeyValuePair<Guid, string>(test.Guid, test.DisplayName)));

            Guid previousTemplateId = SelectedTemplateId;
            TemplateTestOptions = options;
            SelectedTemplateId = options.Any(option => option.Key == previousTemplateId)
                ? previousTemplateId
                : Guid.Empty;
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
            modelListDocument = document;
            ModelItemCollectionView = new ListCollectionView(itemViewModelList);
            CancelSearchPropertiesLoad();
            searchPropertiesDirty = true;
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

            foreach (ConditionModel model in XmlHelper.DeserializeFromFile<ConditionModel>(conditionDataPath)
                .Where(model => model.IsValidCondition()))
            {
                Conditions.Add(model);
            }

            conditionsLoaded = true;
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
            if (!searchPropertiesDirty || isLoadingModels || isUpdatingClashes || isSearching || isExporting)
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

            if (isLoadingModels || isUpdatingClashes || isSearching || isExporting || SearchTab?.IsSelected != true)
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

                PropertyDataCollection = propertyScanSession.BuildResult();
                CancelSearchPropertiesLoad();
                searchPropertiesDirty = false;
            }
            catch (Exception ex)
            {
                LogManager.Error(nameof(MainUserControl), "Failed to load search properties.", ex);
                CancelSearchPropertiesLoad();
            }
        }


        private void CompleteSearchPropertiesSync()
        {
            EnsureConditionsLoaded();
            if (!searchPropertiesDirty)
            {
                return;
            }

            searchPropertiesLoadVersion++;
            IsLoadingSearchProperties = false;
            NavisSearchHelper.PropertyScanSession session = propertyScanSession
                ?? NavisSearchHelper.CreatePropertyScan(activeDocument);
            propertyScanSession = null;

            using (session)
            {
                session.Step(0);
                PropertyDataCollection = session.BuildResult();
            }

            searchPropertiesDirty = false;
        }

        #endregion


        #region General Commands

        private bool TrySelectProjectFolder(out string selectedPath)
        {
            selectedPath = null;
            using (FolderBrowserDialog dialog = new FolderBrowserDialog
            {
                Description = ProjectStructureHelper.SelectProjectFolderDescription,
                ShowNewFolderButton = false
            })
            {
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
            if (isLoadingModels || isUpdatingClashes || isSearching || isExporting)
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
            bool failed = false;
            CancelSearchPropertiesLoad();
            isLoadingModels = true;
            try
            {
                fileNames = ClashDetectHelpers.GetNavisModels(document, projectPath);
            }
            catch (Exception ex)
            {
                failed = true;
                ShowCommandError("Загрузка моделей", ex);
            }
            finally
            {
                isLoadingModels = false;
                if (failed || fileNames.Count > 0 || document.Models.Count != initialModelCount)
                {
                    UploadPluginAllStateData();
                }
            }

            if (failed)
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
                ClashDetectHelpers.SaveAssemblyAsNwf(projectPath, fileNames);
            }
        }


        private void Update_Click(object sender, RoutedEventArgs args)
        {
            Document document = activeDocument;
            DocumentClashTests clashData = document?.GetClash()?.TestsData;
            if (clashData == null || isUpdatingClashes || isLoadingModels || isSearching || isExporting)
            {
                return;
            }

            bool forceRerun = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            bool skipComplete = SkipCompleteTests && !forceRerun;
            Guid? templateTestId = SelectedTemplateId != Guid.Empty
                ? SelectedTemplateId
                : (Guid?)null;

            PauseSearchPropertiesLoad();
            isUpdatingClashes = true;
            OnPropertyChanged(nameof(CanExportReport));
            try
            {
                ClashRebuildResult result = ClashDetectHelpers.RebuildClashTests(
                    document,
                    clashData,
                    itemViewModelList,
                    skipComplete,
                    templateTestId);

                SetReportExported(false);

                if (!result.HasEnoughModels)
                {
                    MessageBox.Show(NavisApplication.Gui.MainWindow, "Включите хотя бы две модели и назначьте им дисциплины.",
                        "Проверка коллизий", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else if (result.WasCanceled)
                {
                    LogManager.Info(nameof(MainUserControl), $"Clash update was canceled by user ({result.ExecutedCount}/{result.PendingRunCount}).");
                    ExportStatusText = result.PendingRunCount > 0
                        ? $"Проверка отменена: выполнено {result.ExecutedCount} из {result.PendingRunCount} ({result.Elapsed.TotalSeconds:F1} с)."
                        : $"Проверка отменена пользователем ({result.Elapsed.TotalSeconds:F1} с).";
                    ExportStatusToolTip = BuildClashUpdateStatusToolTip(result);
                }
                else if (result.AllUpToDate)
                {
                    MessageBox.Show(
                        NavisApplication.Gui.MainWindow,
                        "Все проверки уже актуальны. Удерживайте Ctrl при нажатии «Обновить проверки» или снимите галочку «Пропускать актуальные» для принудительного перезапуска.",
                        "Проверка коллизий",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }
                else
                {
                    string renamedPart = result.RenamedCount > 0
                        ? $", переименовано: {result.RenamedCount}"
                        : string.Empty;
                    string nonOverlappingPart = result.SkippedNonOverlappingTests > 0
                        ? $", без пересечения: {result.SkippedNonOverlappingTests}"
                        : string.Empty;
                    ExportStatusText = $"Проверки обновлены за {result.Elapsed.TotalSeconds:F1} с: выполнено {result.ExecutedCount}, актуальных {result.SkippedUpToDateCount}{renamedPart}{nonOverlappingPart}.";
                    ExportStatusToolTip = BuildClashUpdateStatusToolTip(result);
                }
            }
            catch (Exception ex)
            {
                ShowCommandError("Проверка коллизий", ex);
            }
            finally
            {
                isUpdatingClashes = false;
                OnPropertyChanged(nameof(CanExportReport));
                if (activeDocument != null && !activeDocument.IsDisposed)
                {
                    UploadClashTestCollectionView(activeDocument);
                }
            }
        }


        private void ReloadXmlTemplates()
        {
            string previous = SelectedXmlTemplate;
            XmlTemplateFiles = ClashTemplateImporter.GetTemplateFiles()
                .Select(path => new KeyValuePair<string, string>(path, Path.GetFileNameWithoutExtension(path)))
                .ToList();
            SelectedXmlTemplate = XmlTemplateFiles.Any(file => file.Key == previous)
                ? previous
                : XmlTemplateFiles.FirstOrDefault().Key;
        }


        private void XmlTemplates_DropDownOpened(object sender, EventArgs args)
        {
            ReloadXmlTemplates();
        }


        private void ImportTemplate_Click(object sender, RoutedEventArgs args)
        {
            Document document = activeDocument;
            string path = SelectedXmlTemplate;
            if (document == null || isUpdatingClashes || isLoadingModels || isSearching || isExporting)
            {
                return;
            }

            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                MessageBox.Show(NavisApplication.Gui.MainWindow,
                    $"XML-шаблон не найден. Положите файлы в папку:{Environment.NewLine}{ClashTemplateImporter.TemplatesDirectory}",
                    "Импорт проверок", MessageBoxButtons.OK, MessageBoxIcon.Information);
                ReloadXmlTemplates();
                return;
            }

            try
            {
                var (sets, tests, skipped) = ClashTemplateImporter.Import(document, path);
                ExportStatusText = $"Импортировано из «{Path.GetFileName(path)}»: наборов {sets}, проверок {tests}.";
                ExportStatusToolTip = path;
                LogManager.Info(nameof(MainUserControl), $"Imported {sets} set(s) and {tests} test(s) from '{path}', skipped {skipped.Count}.");

                if (skipped.Count > 0)
                {
                    string skippedList = FormatFileListPreview(skipped, 20);
                    ExportStatusText = ExportStatusText.TrimEnd('.') + $", пропущено {skipped.Count}.";
                    ExportStatusToolTip = path + Environment.NewLine + skippedList;
                    MessageBox.Show(NavisApplication.Gui.MainWindow,
                        $"Импорт завершён. Пропущено (дубль не удалён): {skipped.Count}{Environment.NewLine}{Environment.NewLine}{skippedList}",
                        "Импорт проверок", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            catch (Exception ex)
            {
                ShowCommandError("Импорт проверок", ex);
            }
            finally
            {
                UploadClashTestCollectionView(document);
            }
        }


        private static string BuildClashUpdateStatusToolTip(ClashRebuildResult result)
        {
            return string.Join(Environment.NewLine, new[]
            {
                $"Выполнено проверок: {result.ExecutedCount} из {result.PendingRunCount}",
                $"Добавлено: {result.AddedCount}",
                $"Обновлено: {result.UpdatedCount}",
                $"Переименовано: {result.RenamedCount}",
                $"Перезапущено: {result.RerunCount}",
                $"Пропущено актуальных: {result.SkippedUpToDateCount}",
                $"Исключено непересекающихся проверок: {result.SkippedNonOverlappingTests}",
                $"Отсечено непересекающихся пар моделей: {result.PrunedTargetPairs}",
                $"Удалено устаревших: {result.RemovedCount}",
                $"Время: {result.Elapsed.TotalSeconds:F2} с"
            });
        }


        private static string FormatFileListPreview(IReadOnlyList<string> paths, int maxItems)
        {
            if (paths == null || paths.Count == 0)
            {
                return string.Empty;
            }

            if (paths.Count <= maxItems)
            {
                return string.Join(Environment.NewLine, paths);
            }

            return string.Join(Environment.NewLine, paths.Take(maxItems))
                + Environment.NewLine
                + $"... и ещё {paths.Count - maxItems}";
        }


        private void Export_Click(object sender, RoutedEventArgs args)
        {
            Document document = activeDocument;
            if (document == null || !CanExportReport || isLoadingModels || isUpdatingClashes || isSearching)
            {
                return;
            }

            isExporting = true;
            OnPropertyChanged(nameof(CanExportReport));
            System.Windows.Input.Cursor previousCursor = Mouse.OverrideCursor;
            try
            {
                ClashReportBatchExportResult result;
                Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
                try
                {
                    result = ExportHelpers.ExportAllNextToDocument(document);
                }
                finally
                {
                    Mouse.OverrideCursor = previousCursor;
                }

                string timestamp = DateTime.Now.ToString("HH:mm:ss");
                if (result.IsSuccess)
                {
                    SetReportExported(true);
                    ExportStatusText = $"Отчёты сохранены ({result.SavedFiles.Count}) в {timestamp}: {result.TargetDirectory}";
                    ExportStatusToolTip = FormatFileListPreview(result.SavedFiles, 20);
                    LogManager.Info(nameof(MainUserControl), $"Exported {result.SavedFiles.Count} clash report(s) to '{result.TargetDirectory}'.");
                }
                else if (result.SavedFiles.Count > 0)
                {
                    string errorList = string.Join(Environment.NewLine, result.Errors);
                    string savedPreview = FormatFileListPreview(result.SavedFiles, 10);

                    ExportStatusText = $"Отчёты сохранены частично (файлов: {result.SavedFiles.Count}, ошибок: {result.Errors.Count}) в {timestamp}: {result.TargetDirectory}";
                    ExportStatusToolTip = $"Ошибки:{Environment.NewLine}{errorList}{Environment.NewLine}{Environment.NewLine}Сохранено файлов ({result.SavedFiles.Count}):{Environment.NewLine}{savedPreview}";
                    LogManager.Info(nameof(MainUserControl), $"Exported {result.SavedFiles.Count} clash report(s) to '{result.TargetDirectory}' with {result.Errors.Count} error(s).");

                    string message = $"Часть отчётов не удалось сохранить.{Environment.NewLine}{Environment.NewLine}Ошибки:{Environment.NewLine}{errorList}{Environment.NewLine}{Environment.NewLine}Сохранено файлов ({result.SavedFiles.Count}):{Environment.NewLine}{savedPreview}";
                    MessageBox.Show(NavisApplication.Gui.MainWindow, message, "Экспорт отчёта", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                else
                {
                    ClearExportStatus();
                    string errorDetails = result.Errors.Count > 0
                        ? string.Join(Environment.NewLine, result.Errors)
                        : "Не удалось экспортировать отчёты.";
                    MessageBox.Show(NavisApplication.Gui.MainWindow, errorDetails, "Экспорт отчёта", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            catch (Exception ex)
            {
                ClearExportStatus();
                ShowCommandError("Экспорт отчёта", ex);
            }
            finally
            {
                isExporting = false;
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


        private void RemoveCondition_Click(object sender, RoutedEventArgs args)
        {
            if (Conditions.Count > 0)
            {
                int index = ConditionDataGrid.SelectedIndex;
                Conditions.RemoveAt(index >= 0 ? index : Conditions.Count - 1);
            }
        }


        private void Search_Click(object sender, RoutedEventArgs args)
        {
            if (activeDocument == null || Conditions.Count == 0 || isSearching || isLoadingModels || isUpdatingClashes || isExporting)
            {
                return;
            }

            isSearching = true;
            try
            {
                CompleteSearchPropertiesSync();
                NavisSearchHelper.SearchByConditions(activeDocument, Conditions, PropertyDataCollection);
            }
            catch (CanceledOperationException)
            {
                LogManager.Info(nameof(MainUserControl), "Search by properties was canceled by the user.");
            }
            catch (Exception ex)
            {
                ShowCommandError("Поиск по свойствам", ex);
            }
            finally
            {
                isSearching = false;
            }
        }

        private static void ShowCommandError(string caption, Exception error)
        {
            LogManager.Error(nameof(MainUserControl), $"Command failed: {caption}", error);
            MessageBox.Show(NavisApplication.Gui.MainWindow, error.Message, caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }


        private void SaveConditionBtn_Click(object sender, RoutedEventArgs args)
        {
            if (PropertyDataCollection.Count > 0)
            {
                XmlHelper.SaveToFile(Conditions.ToList(), conditionDataPath);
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

            foreach (ItemFileModel model in ModelDataGrid.SelectedItems)
            {
                model.ProjectDiscipline = discipline;
            }

            comboBox.SelectedIndex = -1;
            ModelItemCollectionView.Refresh();
        }

        #endregion


    }


}
