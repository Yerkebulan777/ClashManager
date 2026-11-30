using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using GroupItem = Autodesk.Navisworks.Api.GroupItem;
using Model = Autodesk.Navisworks.Api.Model;
using NavisApplication = Autodesk.Navisworks.Api.Application;


namespace ClashManager.Helpers
{
    internal static class ClashDetectHelpers
    {
        private const double footToMm = 304.8;
        private const double criticalValue = 50 / footToMm;
        private const double standartValue = 100 / footToMm;

        private static readonly object syncLocker = new object();


        public static void ClearingAllClashTests(Document doc)
        {
            DocumentClash clashDocument = doc.GetClash();
            DocumentClashTests clashTestData = clashDocument.TestsData;
            if (clashTestData != null && clashTestData.Tests.Count > 0)
            {
                clashTestData.TestsClear();
            }
        }


        public static List<string> GetNavisModels(string projectPath)
        {
            List<string> fileNames = new List<string>(100);

            if (Directory.Exists(projectPath))
            {
                Document document = NavisApplication.ActiveDocument;

                List<FileInfo> collection = PathHelper.GetInfoList(projectPath, "NWC", "*.nwc");

                foreach (FileInfo nwcInfo in collection)
                {
                    lock (syncLocker)
                    {
                        if (document.TryAppendFile(nwcInfo.FullName))
                        {
                            fileNames.Add(nwcInfo.Name);
                        }
                    }
                }

            }

            return fileNames;
        }


        public static List<ItemFileModel> GetModelItemCollection(Document doc)
        {
            List<ItemFileModel> output = new List<ItemFileModel>();

            for (int idx = 0; idx < doc.Models.Count; idx++)
            {
                lock (syncLocker)
                {
                    Model model = doc.Models[idx];
                    ModelItem rootItem = model.RootItem;

                    if (rootItem != null && rootItem.HasModel)
                    {
                        ModelItem firstDescendant = rootItem.Descendants.First;

                        string modelPath = PathHelper.GetUNCPath(model.FileName);
                        string sourcePath = PathHelper.GetUNCPath(model.SourceFileName);

                        if (firstDescendant.IsLayer || firstDescendant.IsCollection)
                        {
                            output.Add(CreateItemModel(rootItem, modelPath));

                            if (File.Exists(sourcePath))
                            {
                                DateTime modelTime = File.GetLastAccessTime(modelPath);
                                DateTime sourceTime = File.GetLastWriteTime(sourcePath);

                                if (modelTime < sourceTime)
                                {
                                    try
                                    {
                                        doc.Models.SetHidden(rootItem.AncestorsAndSelf, true);
                                    }
                                    finally
                                    {
                                        output.RemoveAt(idx);
                                    }
                                }
                            }
                        }
                        else
                        {
                            foreach (ModelItem item in rootItem.Children)
                            {
                                if (item.IsLayer)
                                {
                                    output.Add(CreateItemModel(item, modelPath));
                                }
                            }
                        }
                    }
                }
            }

            return output;
        }


        private static ItemFileModel CreateItemModel(ModelItem rootItem, string fileName)
        {
            ItemFileModel itemModel = new ItemFileModel(rootItem, fileName);
            string sectionName = PathHelper.GetSectionName(fileName);
            Debug.WriteLine(sectionName);

            switch (sectionName)
            {
                case "AR":
                case "AS":
                case "APT":
                    itemModel.ProjectDiscipline = Discipline.Architecture;
                    break;
                case "KJ":
                case "KG":
                    itemModel.ProjectDiscipline = Discipline.StructuralDesign;
                    break;
                case "SS":
                case "PS":
                    itemModel.ProjectDiscipline = Discipline.LowVoltageSystems;
                    break;
                case "EM":
                case "EOM":
                    itemModel.ProjectDiscipline = Discipline.ElectricalSystems;
                    break;
                case "OV":
                    itemModel.ProjectDiscipline = Discipline.HeatingVentilation;
                    break;
                case "VK":
                    itemModel.ProjectDiscipline = Discipline.PlumbingSystems;
                    break;
                case "OViK":
                    itemModel.ProjectDiscipline = Discipline.HVACSystems;
                    break;
                default:
                    itemModel.IsEnabled = false;
                    break;
            }

            return itemModel;
        }


        public static List<ClashTestModel> GetClashTestModelCollection(Document document)
        {
            List<ClashTestModel> output = new List<ClashTestModel>();

            DocumentClash documentClash = document.GetClash();

            if (documentClash != null && documentClash.TestsData.Tests.Count > 0)
            {
                DocumentClashTests clashTestData = documentClash.TestsData;
                SavedItemCollection collection = clashTestData.Tests;

                foreach (SavedItem savedItem in collection)
                {
                    if (savedItem is ClashTest clashTest)
                    {
                        output.Add(new ClashTestModel(clashTest));
                    }
                }
            }

            return output;
        }


        public static void AddClashTestByDiscipline(in DocumentClashTests clashData, ItemFileModel model, List<ItemFileModel> itemData)
        {
            ModelItemCollection selectA = new ModelItemCollection();
            ModelItemCollection selectB = new ModelItemCollection();

            Dictionary<Discipline, List<ItemFileModel>> groupedData;

            Regex regex = new Regex(@"(S|P)\d{0,2}_[\p{L}\p{N}]{2,5}");

            Match matchResult = regex.Match(model.DisplayName);

            string sectionName = matchResult.Success ? matchResult.Value : model.DisplayName;

            groupedData = itemData.GroupBy(mod => mod.ProjectDiscipline).OrderBy(mod => mod.Key).ToDictionary(mod => mod.Key, mod => mod.ToList());

            foreach (KeyValuePair<Discipline, List<ItemFileModel>> item in groupedData)
            {
                string testDisplayName = $"{sectionName}  vs  {item.Key}";

                ModelItem currentItem = model.GetModelItem();

                if (model.IsEnabled && currentItem != null)
                {
                    ClashTest clash = new ClashTest();
                    List<ItemFileModel> itemList = item.Value;
                    ItemFileModel firstItem = item.Value.First();
                    if (!firstItem.ProjectDiscipline.Equals(Discipline.Undefined))
                    {
                        try
                        {
                            selectA.Clear();
                            selectB.Clear();

                            selectA.Add(currentItem);

                            foreach (ItemFileModel mod in itemList)
                            {
                                ModelItem modItem = mod.GetModelItem();
                                if (modItem != null && mod.IsEnabled)
                                {
                                    selectB.Add(modItem);
                                }
                            }

                            clash.SimulationStep = 0;
                            clash.MergeComposites = true;
                            clash.DisplayName = testDisplayName;
                            clash.TestType = ClashTestType.Hard;
                            clash.SimulationType = SimulationType.None;
                            clash.SelectionA.Selection.CopyFrom(selectA);
                            clash.SelectionB.Selection.CopyFrom(selectB);

                            clash.Tolerance = IsCriticalDiscipline(model) || IsCriticalDiscipline(firstItem) ? criticalValue : standartValue;

                            clashData.TestsAddCopy(clash);
                        }
                        catch (Exception ex)
                        {
                            IWin32Window owner = Autodesk.Navisworks.Api.Application.Gui.MainWindow;
                            DialogResult res = MessageBox.Show(owner, "Warning", ex.Message, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            if (res.Equals(DialogResult.OK))
                            {
                                Debug.WriteLine(ex);
                            }
                        }
                    }
                }
            }
        }


        private static bool IsCriticalDiscipline(in ItemFileModel model)
        {
            return model.ProjectDiscipline != Discipline.Architecture;
        }


        public static void RunAllClashTests(Document doc)
        {
            DocumentClash documentClash = doc.GetClash();

            DocumentClashTests clashTestData = documentClash.TestsData;

            IWin32Window owner = NavisApplication.Gui.MainWindow;

            try
            {
                clashTestData.TestsRunAllTests();
            }
            catch (Exception ex)
            {
                _ = MessageBox.Show(owner, ex.Message);
            }

            SavedItemCollection collection = clashTestData.Tests;

            for (int idx = 0; idx < collection.Count; idx++)
            {
                ClashTest test = (ClashTest)collection[idx];
                if (test == null || test.Children.Count <= 0)
                {
                    try
                    {
                        documentClash.TestsData.TestsRemoveAt(idx);
                        collection = documentClash.TestsData.Tests;
                        idx -= 1;
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine(ex.Message);
                    }
                }
            }

        }


        public static List<ClashResultModel> GetClashResults(Document doc, string caption = "Information")
        {
            DocumentClash documentClash = doc.GetClash();

            List<ClashResultModel> output = new List<ClashResultModel>();

            DocumentClashTests clashTestData = documentClash.TestsData;

            IWin32Window owner = NavisApplication.Gui.MainWindow;

            foreach (ClashTest test in clashTestData.Tests.OfType<ClashTest>())
            {
                string message = $"Add ( {test.DisplayName} ) firstDescendant to collection";

                DialogResult res = MessageBox.Show(owner, message, caption, MessageBoxButtons.OKCancel, MessageBoxIcon.Information);

                if (res.Equals(DialogResult.OK))
                {
                    output.AddRange(RecurseChildren(test));
                }
                else
                {
                    break;
                }
            }

            return output;
        }


        public static List<ClashResultModel> RecurseChildren(GroupItem group)
        {
            List<ClashResultModel> output = new List<ClashResultModel>();

            foreach (SavedItem child in group.Children)
            {
                if (child.IsGroup && child is GroupItem groupItem)
                {
                    output.AddRange(RecurseChildren(groupItem));
                }
                else if (child is ClashResult clash)
                {
                    output.Add(new ClashResultModel(clash));
                }
            }

            return output;
        }


        public static void PrintProperties(object obj)
        {
            Type objType = obj.GetType();

            StringBuilder builder = new StringBuilder();

            _ = builder.AppendLine($"Свойства объекта: {objType.Name}");

            foreach (PropertyInfo prop in objType.GetProperties())
            {
                _ = builder.AppendLine($"{prop.Name} => {prop.GetValue(obj)}");
            }
        }


    }
}
