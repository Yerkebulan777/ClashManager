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
using Clipboard = System.Windows.Forms.Clipboard;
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
        private bool searchPropertiesDirty = true;
        private Document modelListDocument;

        private static readonly string myDocumentsPath = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

        private static readonly string conditionDataPath = Path.Combine(myDocumentsPath, "SearchConditionData");


        public MainUserControl()
        {
            InitializeComponent();
            DataContext = this;
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }


        #region Propeties

        private bool readOnly = true;
        public bool IsReadOnly
        {
            get => readOnly;
            set
            {
                readOnly = value;
                OnPropertyChanged(nameof(IsReadOnly));
            }
        }


        private string projectPath;
        public string InputPathText
        {
            get => projectPath;
            set
            {
                projectPath = NormalizeProjectPath(value);
                OnPropertyChanged(nameof(InputPathText));
            }
        }


        private static string NormalizeProjectPath(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            string trimmed = value.Trim().Trim('"').Trim();
            if (string.IsNullOrWhiteSpace(trimmed) || !PathHelper.IsPath(trimmed))
            {
                return null;
            }

            try
            {
                string fullPath = Path.GetFullPath(trimmed);
                if (File.Exists(fullPath))
                {
                    fullPath = Path.GetDirectoryName(fullPath);
                }

                return PathHelper.GetUNCPath(fullPath);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                LogManager.Warn(nameof(MainUserControl), $"Invalid project path '{value}'.", ex);
                return null;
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


        private ListCollectionView clashTestViewData;
        public ListCollectionView ClashTestCollectionView
        {
            get => clashTestViewData;
            set
            {
                clashTestViewData = value;
                if (value != null && value.CanGroup && value.CanSort)
                {
                    LogManager.Debug(nameof(MainUserControl), $"ClashTestCollectionView count: {clashTestViewData.Count}");

                    using (clashTestViewData.DeferRefresh())
                    {
                        clashTestViewData.SortDescriptions.Clear();
                        clashTestViewData.GroupDescriptions.Clear();
                        clashTestViewData.SortDescriptions.Add(new SortDescription(nameof(ClashTestModel.DisplayName), ListSortDirection.Ascending));
                    }
                }

                OnPropertyChanged(nameof(ClashTestCollectionView));
            }
        }


        private ListCollectionView conditionViewData;


        public ListCollectionView ConditionCollectionView
        {
            get => conditionViewData;
            set
            {
                if (conditionViewData != value)
                {
                    conditionViewData = value;
                    OnPropertyChanged(nameof(ConditionCollectionView));
                    LogManager.Debug(nameof(MainUserControl), $"ConditionCollectionView count: {conditionViewData.Count}");
                }
            }
        }


        private ObservableCollection<DataProperty> propertyDataCollection;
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


        private void SetActiveDocument(Document document)
        {
            if (activeDocument != null)
            {
                activeDocument.Models.CollectionChanged -= ModelCollectionChanged;
            }

            activeDocument = document;
            if (activeDocument != null)
            {
                activeDocument.Models.CollectionChanged += ModelCollectionChanged;
            }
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
                : new List<ClashTestModel>();
            ClashTestCollectionView = new ListCollectionView(tests);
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
            searchPropertiesDirty = true;
            PropertyDataCollection = new ObservableCollection<DataProperty>();
            if (SearchTab.IsSelected)
            {
                RefreshSearchProperties();
            }
        }


        private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs args)
        {
            if (ReferenceEquals(sender, args.Source) && SearchTab?.IsSelected == true)
            {
                RefreshSearchProperties();
            }
        }

        private void RefreshSearchProperties()
        {
            if (conditionViewData == null)
            {
                List<ConditionModel> savedConditions = XmlHelper.DeserializeFromFile<ConditionModel>(conditionDataPath)
                    .Where(model => model.IsValidCondition()).ToList();
                ConditionCollectionView = new ListCollectionView(savedConditions);
            }

            if (searchPropertiesDirty)
            {
                PropertyDataCollection = NavisSearchHelper.GetPropertyData(activeDocument);
                searchPropertiesDirty = false;
            }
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


        private void BrowseProjectPath_Click(object sender, RoutedEventArgs args)
        {
            if (isLoadingModels)
            {
                return;
            }

            if (TrySelectProjectFolder(out string selectedPath))
            {
                InputPathText = selectedPath;
            }
        }


        private void Run_Click(object sender, RoutedEventArgs args)
        {
            if (isLoadingModels)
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

            string currentInput = ProjectPathTextBox?.Text;
            if (!string.Equals(currentInput ?? string.Empty, projectPath ?? string.Empty, StringComparison.Ordinal))
            {
                InputPathText = currentInput;
            }

            if (string.IsNullOrEmpty(projectPath) || !Directory.Exists(projectPath))
            {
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
            }

            if (!ProjectStructureHelper.HasRequiredProjectFolder(projectPath))
            {
                ShowMissingProjectFolderWarning();
                return;
            }

            int initialModelCount = document.Models.Count;
            List<string> fileNames = new List<string>();
            bool failed = false;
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


        private void SwitchLock_Click(object sender, RoutedEventArgs args)
        {
            IsReadOnly = !IsReadOnly;
        }


        private void Update_Click(object sender, RoutedEventArgs args)
        {
            Document document = activeDocument;
            DocumentClashTests clashData = document?.GetClash()?.TestsData;
            if (clashData == null || isUpdatingClashes || isLoadingModels)
            {
                return;
            }

            isUpdatingClashes = true;
            try
            {
                if (!ClashDetectHelpers.RebuildClashTests(document, clashData, itemViewModelList))
                {
                    MessageBox.Show(NavisApplication.Gui.MainWindow, "Включите хотя бы две модели и назначьте им дисциплины.",
                        "Проверка коллизий", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (Exception ex)
            {
                ShowCommandError("Проверка коллизий", ex);
            }
            finally
            {
                isUpdatingClashes = false;
                UploadClashTestCollectionView(activeDocument);
            }
        }


        private void Export_Click(object sender, RoutedEventArgs args)
        {
            if (activeDocument != null && ClashTestCollectionView?.IsEmpty == false)
            {
                ExportHelpers.ExportToExcel(activeDocument, out string message);

                IWin32Window owner = NavisApplication.Gui.MainWindow;

                if (MessageBox.Show(owner, message) == DialogResult.OK)
                {
                    Clipboard.SetText(message);
                    LogManager.Info(nameof(MainUserControl), $"Excel export result: {message}");
                }
            }
        }

        #endregion


        #region SearchConditionCommands

        private void AddCondition_Click(object sender, RoutedEventArgs args)
        {
            if (PropertyDataCollection != null && PropertyDataCollection.Count > 0)
            {
                object newItem = ConditionCollectionView.AddNewItem(new ConditionModel());

                if (newItem != null)
                {
                    ConditionCollectionView.CommitNew();
                }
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
            if (conditionViewData != null && conditionViewData.Count > 0)
            {
                int index = ConditionDataGrid.SelectedIndex;

                if (index == -1)
                {
                    index = conditionViewData.Count - 1;
                }

                ConditionCollectionView.RemoveAt(index);
            }
        }


        private void Search_Click(object sender, RoutedEventArgs args)
        {
            if (activeDocument == null || conditionViewData == null || conditionViewData.IsEmpty)
            {
                return;
            }

            try
            {
                RefreshSearchProperties();
                NavisSearchHelper.SearchByConditions(activeDocument, conditionViewData.OfType<ConditionModel>(), PropertyDataCollection);
            }
            catch (Exception ex)
            {
                ShowCommandError("Поиск по свойствам", ex);
            }
        }

        private static void ShowCommandError(string caption, Exception error)
        {
            LogManager.Error(nameof(MainUserControl), $"Command failed: {caption}", error);
            MessageBox.Show(NavisApplication.Gui.MainWindow, error.Message, caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }


        private void SaveConditionBtn_Click(object sender, RoutedEventArgs args)
        {
            if (conditionViewData != null && PropertyDataCollection?.Count > 0)
            {
                XmlHelper.SaveToFile(conditionViewData.OfType<ConditionModel>().ToList(), conditionDataPath);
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
