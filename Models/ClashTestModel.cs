using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.ViewModels;
using System;
using System.Linq;


namespace ClashManager.Models
{
    internal sealed class ClashTestModel : ViewModelBase
    {
        public string DisplayName { get; }
        public double Tolerance { get; }
        public int Lenght => clashTest.Children.Count;
        public string Date  => clashTest.LastRun.Value.ToShortDateString(); 
        public string SelectionAName => GetSelectedItem(clashTest.SelectionA);
        public string SelectionBName => GetSelectedItem(clashTest.SelectionB);


        private readonly ClashTest clashTest;
        public ClashTestModel(ClashTest test)
        {
            Tolerance = GetTolerance(in test);
            DisplayName = test.DisplayName;
            clashTest = test;
        }


        private bool enabled;
        public bool IsEnabled
        {
            get => enabled;
            set
            {
                enabled = value;
                OnPropertyChanged(nameof(IsEnabled));
            }
        }


        private double GetTolerance(in ClashTest test)
        {
            return Math.Round(test.Tolerance * 0.3048, 3);
        }


        private string GetSelectedItem(in ClashSelection selection)
        {
            string result = string.Empty;
            if (selection.Selection.HasSelectionSources)
            {
                SelectionSource source = selection.Selection.SelectionSources.FirstOrDefault();
                if (source != null && selection.Selection.SelectionSources.Count > 0)
                {
                    result = source.ToString();
                }
            }
            else
            {
                ModelItemCollection items = selection.Selection.GetSelectedItems();
                if (items != null && items.FirstOrDefault() is ModelItem item)
                {
                    result = item.DisplayName;
                }
            }

            return result;
        }

    }
}
