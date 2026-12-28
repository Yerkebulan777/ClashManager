using Autodesk.Navisworks.Api;
using ClashManager.ViewModels;
using System;
using System.Globalization;
using System.IO;
using System.Text;


namespace ClashManager.Models
{
    public enum Discipline
    {
        Undefined,             // Неопределенная дисциплина
        Architecture,          // Архитектура
        StructuralDesign,      // Конструктивный дизайн
        ElectricalSystems,     // Электрические системы
        CommunicationSystems,  // Системы связи (СС)
        HeatingVentilation,    // Отопление и вентиляция (ОВ)
        PlumbingSystems,       // Водопровод и канализация (ВК)
        HVACSystems,           // Отопление, вентиляция и кондиционирование (ОВиК)
        FireAlarmSystems,      // Пожарная сигнализация (ПС)
        FireSuppressionSystems // Автоматическое пожаротушение (АПТ)
    }


    internal sealed class ItemFileModel : ViewModelBase
    {

        public string DisplayName { get; private set; }
        public string SortedName { get; private set; }
        public int DigitName { get; private set; }
        public string FilePath { get; }
        public (Guid Model, Guid Item, int LayerIndex) Key { get; }


        private readonly ModelItem NativeModelItem;
        public ItemFileModel(ModelItem modelItem, Guid modelGuid, int layerIndex, string filePath)
        {
            NativeModelItem = modelItem;
            Key = (modelGuid, modelItem.InstanceGuid, layerIndex);
            FilePath = filePath;
            DisplayName = Path.GetFileNameWithoutExtension(modelItem.DisplayName) ?? string.Empty;
            var digits = new StringBuilder(DisplayName.Length);
            var name = new StringBuilder(DisplayName.Length);
            foreach (char character in DisplayName)
            {
                if (char.IsDigit(character))
                    digits.Append(character);
                if (char.IsLetterOrDigit(character))
                    name.Append(character);
            }

            DigitName = int.TryParse(digits.ToString(), out int number)
                ? number + DisplayName.Length
                : DisplayName.Length;
            SortedName = SortingCulture.TextInfo.ToTitleCase(name.ToString()).Normalize();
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


        private static readonly CultureInfo SortingCulture =
            CultureInfo.ReadOnly(new CultureInfo("en-US", false));
    }
}
