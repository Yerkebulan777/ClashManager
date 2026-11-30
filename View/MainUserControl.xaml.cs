using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Helpers;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Forms;
using System.Windows.Threading;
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
        private bool isLoadingModels;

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
                projectPath = null;
                if (!string.IsNullOrWhiteSpace(value) && PathHelper.IsPath(value))
                {
                    try
                    {
                        string inputPath = PathHelper.GetUNCPath(Path.GetFullPath(value));
                        projectPath = PathHelper.GetPathFromRoot(inputPath, "PROJECT");
                    }
                    catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
                    {
                        Debug.WriteLine(ex.Message);
                    }
                }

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
                OnPropertyChanged(nameof(ModelItemCollectionView));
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
            }
        }


        private ListCollectionView clashTestViewData;
        public ListCollectionView ClashTestCollectionView
        {
            get => clashTestViewData;
            set
            {
                clashTestViewData = value;
                OnPropertyChanged(nameof(ClashTestCollectionView));
                if (value != null && value.CanGroup && value.CanSort)
                {
                    Debug.WriteLine($"ClashTestCollectionView count {clashTestViewData.Count}");

                    using (clashTestViewData.DeferRefresh())
                    {
                        clashTestViewData.SortDescriptions.Clear();
                        clashTestViewData.GroupDescriptions.Clear();
                        clashTestViewData.SortDescriptions.Add(new SortDescription(nameof(ClashTestModel.DisplayName), ListSortDirection.Ascending));
                    }
                }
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
                    Debug.WriteLine($"ConditionCollectionView count {conditionViewData.Count}");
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
                    Debug.WriteLine($"PropertyDataCollection count {propertyDataCollection.Count}");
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
            List<ClashTestModel> tests = document != null && document.Models.Count > 0
                ? ClashDetectHelpers.GetClashTestModelCollection(document)
                : new List<ClashTestModel>();
            ClashTestCollectionView = new ListCollectionView(tests);
        }


        private void UploadItemModelCollectionView(Document document)
        {
            itemViewModelList = document != null && document.Models.Count > 0
                ? ClashDetectHelpers.GetModelItemCollection(document)
                : new List<ItemFileModel>();
            ModelItemCollectionView = new ListCollectionView(itemViewModelList);
            PropertyDataCollection = NavisSearchHelper.GetPropertyData(itemViewModelList);
            LoadConditionModelCollection();
        }


        private void LoadConditionModelCollection()
        {
            List<ConditionModel> tempList = new List<ConditionModel>();

            if (PropertyDataCollection != null && PropertyDataCollection.Count > 0)
            {
                Debug.WriteLine(conditionDataPath);

                if (File.Exists(conditionDataPath))
                {
                    foreach (ConditionModel model in XmlHelper.DeserializeFromFile<ConditionModel>(conditionDataPath))
                    {
                        if (model.IsValidCondition())
                        {
                            tempList.Add(model);
                        }
                    }

                }
            }

            ConditionCollectionView = new ListCollectionView(tempList);
        }

        #endregion


        #region General Commands

        private void Run_Click(object sender, RoutedEventArgs args)
        {
            if (activeDocument == null || !Directory.Exists(projectPath))
            {
                return;
            }

            List<string> fileNames;
            isLoadingModels = true;
            try
            {
                fileNames = ClashDetectHelpers.GetNavisModels(projectPath);
            }
            finally
            {
                isLoadingModels = false;
            }

            UploadPluginAllStateData();
            if (fileNames.Count > 0 && activeDocument != null && !activeDocument.IsClear)
            {
                PathHelper.SaveAsemblyAsNWF(projectPath, fileNames);
            }
        }


        private void SwitchLock_Click(object sender, RoutedEventArgs args)
        {
            IsReadOnly = !IsReadOnly;
        }


        private void Update_Click(object sender, RoutedEventArgs args)
        {
            DocumentClashTests clashData = activeDocument?.GetClash()?.TestsData;
            if (clashData == null || itemViewModelList.Count == 0)
            {
                return;
            }

            clashData.TestsClear();
            foreach (ItemFileModel sequence in itemViewModelList)
            {
                ClashDetectHelpers.AddClashTestByDiscipline(clashData, sequence, itemViewModelList);
            }

            ClashDetectHelpers.RunAllClashTests(activeDocument);
            UploadClashTestCollectionView(activeDocument);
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
                    Console.WriteLine(message);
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

            activeDocument.CurrentSelection.Clear();
            foreach (object item in conditionViewData)
            {
                if (item is ConditionModel condition)
                {
                    NavisSearchHelper.SearchByPropertyValue(activeDocument, condition, itemViewModelList);
                }
            }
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
