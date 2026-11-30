using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Helpers;
using ClashManager.Models;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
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
        private static List<ItemFileModel> itemViewModelList { get; set; }
        private static List<ClashTestModel> сlashTestModelList { get; set; }

        private static readonly string myDocumentsPath = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

        private static readonly string conditionDataPath = Path.Combine(myDocumentsPath, "SearchConditionData");


        public MainUserControl()
        {
            InitializeComponent();
            DataContext = this;
            Loaded += OnLoaded;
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
                if (value is string inputPath && PathHelper.IsPath(inputPath))
                {
                    inputPath = PathHelper.GetUNCPath(Path.GetFullPath(inputPath));
                    projectPath = PathHelper.GetPathFromRoot(inputPath, "PROJECT");
                    OnPropertyChanged(nameof(InputPathText));
                }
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
            Loaded -= OnLoaded;

            Unloaded += OnUnloaded;

            activeDocument = NavisApplication.ActiveDocument;

            RegisterDocumentChanges();
        }


        private void OnUnloaded(object sender, RoutedEventArgs args)
        {
            UnRegisterChanges();
            Unloaded -= OnUnloaded;
        }

        #endregion


        #region ChangeHandlers

        private void RegisterDocumentChanges()
        {
            activeDocument = NavisApplication.ActiveDocument;
            NavisApplication.ActiveDocument.Models.CollectionChanged += ModelCollectionChanged;
        }


        private void UnRegisterChanges()
        {
            activeDocument = NavisApplication.ActiveDocument;
            NavisApplication.ActiveDocument.Models.CollectionChanged -= ModelCollectionChanged;
        }


        private void ModelCollectionChanged(object sender, EventArgs e)
        {
            Debug.WriteLine($"Document models changed...");

            Dispatcher.Invoke(() =>
            {
                UpdatePluginIntarface();
                UploadPluginAllStateData();
            });

        }


        private void UpdatePluginIntarface()
        {
            ClashTestListBox.UnselectAll();
            ClashTestListBox.UpdateLayout();
            ClashTestListBox.InvalidateVisual();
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
            if (document != null && document.Models.Count > 0)
            {
                сlashTestModelList = ClashDetectHelpers.GetClashTestModelCollection(document);
                ClashTestCollectionView = new ListCollectionView(сlashTestModelList);
            }
        }


        private void UploadItemModelCollectionView(Document document)
        {
            if (document != null && document.Models.Count > 0)
            {
                itemViewModelList = ClashDetectHelpers.GetModelItemCollection(document);
                ModelItemCollectionView = new ListCollectionView(itemViewModelList);

                LoadPropertyDataCollection();
                LoadConditionModelCollection();
            }
        }


        private void LoadPropertyDataCollection()
        {
            if (itemViewModelList != null && itemViewModelList.Count > 0)
            {
                PropertyDataCollection = NavisSearchHelper.GetPropertyData(itemViewModelList);

                foreach (DataProperty prop in propertyDataCollection)
                {
                    Debug.WriteLine(prop.DisplayName);
                }

            }
        }


        private void LoadConditionModelCollection()
        {
            List<ConditionModel> tempList = new List<ConditionModel>();

            if (PropertyDataCollection != null && PropertyDataCollection.Count > 0)
            {
                Debug.WriteLine(conditionDataPath);

                if (File.Exists(conditionDataPath))
                {
                    const string modelName = "ConditionViewModel";
                    const string modelValueName = "ConditionValue";

                    foreach (ConditionModel model in XmlHelper.DeserializeFromFile<ConditionModel>(conditionDataPath, modelName, modelValueName))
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
            UnRegisterChanges();

            if (!string.IsNullOrEmpty(projectPath) && Directory.Exists(projectPath))
            {
                List<string> fileNames = ClashDetectHelpers.GetNavisModels(projectPath);

                activeDocument = NavisApplication.ActiveDocument;

                if (!activeDocument.IsClear)
                {
                    UploadPluginAllStateData();

                    PathHelper.SaveAsemblyAsNWF(projectPath, fileNames);
                }
            }

            RegisterDocumentChanges();
        }


        private void SwitchLock_Click(object sender, RoutedEventArgs args)
        {
            IsReadOnly = !IsReadOnly;
        }


        private void Update_Click(object sender, RoutedEventArgs args)
        {
            if (itemViewModelList != null && itemViewModelList.Count > 0)
            {
                UnRegisterChanges();

                DocumentClash documentClash = activeDocument.GetClash();

                if (documentClash.TestsData is DocumentClashTests clashData)
                {
                    clashData.TestsClear();

                    foreach (ItemFileModel sequence in itemViewModelList)
                    {
                        ClashDetectHelpers.AddClashTestByDiscipline(clashData, sequence, itemViewModelList);
                    }
                }

                ClashDetectHelpers.RunAllClashTests(activeDocument);

                RegisterDocumentChanges();
            }
        }


        private void Export_Click(object sender, RoutedEventArgs args)
        {
            if (сlashTestModelList != null && сlashTestModelList.Count > 0)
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
                    condition.SearchConditionComparisonList = NavisSearchHelper.GetComparisons(dataProperty.Value);
                }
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
            NavisApplication.ActiveDocument.CurrentSelection.Clear();

            if (conditionViewData is null || conditionViewData.IsEmpty)
            {
                throw new InvalidOperationException("Search condition data empty!");
            }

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
            if (conditionViewData != null && conditionViewData.Count > 0)
            {
                List<ConditionModel> tempList = new List<ConditionModel>();

                foreach (object item in conditionViewData)
                {
                    if (item is ConditionModel model)
                    {
                        tempList.Add(model);
                    }
                }

                XmlHelper.UpdateToFile<ConditionModel>(tempList, conditionDataPath);

            }
        }

        #endregion


        #region SelectedChangedHandler

        private void Discipline_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            Dispatcher.Invoke(() =>
            {
                IList itemList = ModelDataGrid.SelectedItems;

                if (itemList.Count > 0 && sender is ComboBox comboBox)
                {
                    Discipline value = (Discipline)comboBox.SelectedItem;
                    for (int idx = 0; idx < itemList.Count; idx++)
                    {
                        if (itemList[idx] is ItemFileModel model)
                        {
                            model.ProjectDiscipline = value;
                        }
                    }
                }
            });
        }

        #endregion


    }


}
