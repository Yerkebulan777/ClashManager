using Autodesk.Navisworks.Api;
using ClashManager.ViewModels;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;


namespace ClashManager.Models
{
    public enum Discipline
    {
        Undefined,             // Неопределенная дисциплина
        Architecture,          // Архитектура
        StructuralDesign,      // Конструктивный дизайн
        ElectricalSystems,     // Электрические системы
        LowVoltageSystems,     // Системы низкого напряжения
        HeatingVentilation,    // Отопление и вентиляция (ОВ)
        PlumbingSystems,       // Водопровод и канализация (ВК)
        HVACSystems            // Отопление, вентиляция и кондиционирование (ОВиК)
    }


    internal sealed class ItemFileModel : ViewModelBase
    {

        public string DisplayName { get; private set; }
        public string SortedName { get; private set; }
        public int DigitName { get; private set; }
        public long FileSize { get; private set; }


        private readonly ModelItem NativeModelItem;
        public ItemFileModel(ModelItem modelItem, string filename)
        {
            NativeModelItem = modelItem;
            DisplayName = Path.GetFileNameWithoutExtension(modelItem.DisplayName);
            DigitName = GetDigitalValue(DisplayName);
            SortedName = GetSortedName(DisplayName);

            FileInfo fileInfo = new FileInfo(filename);
            if (fileInfo != null && fileInfo.Exists)
            {
                FileSize = fileInfo.Length;
            }
        }


        private bool enabled = true;
        public bool IsEnabled
        {
            get => enabled;
            set
            {
                enabled = value;
                OnPropertyChanged(nameof(IsEnabled));
            }
        }


        private Discipline discipline;
        public Discipline ProjectDiscipline
        {
            get => discipline;
            set
            {
                discipline = value;
                OnPropertyChanged(nameof(ProjectDiscipline));
            }
        }


        public ModelItem GetModelItem()
        {
            return NativeModelItem;
        }


        private int GetDigitalValue(in string displayName)
        {
            int length = displayName.Length;
            string digitName = new string(displayName.Where(char.IsDigit).ToArray());
            return int.TryParse(digitName, out int result) ? result + length : length;
        }


        private string GetSortedName(string displayName)
        {
            CultureInfo culture = new CultureInfo("en-US", false);
            displayName = new string(displayName.Where(char.IsLetterOrDigit).ToArray());
            return culture.TextInfo.ToTitleCase(displayName).Normalize();
        }


        public IEnumerable<Discipline> GetProjectDisciplines()
        {
            return Enum.GetValues(typeof(Discipline)).Cast<Discipline>();
        }
    }
}
