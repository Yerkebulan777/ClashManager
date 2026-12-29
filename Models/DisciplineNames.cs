namespace ClashManager.Models
{
    internal static class DisciplineNames
    {
        // Full Russian display name for overview rows and UI labels.
        public static string GetDisplayName(Discipline discipline) => GetInfo(discipline).DisplayName;


        // Short discipline code for compact matrix columns and filter tables.
        public static string GetCode(Discipline discipline) => GetInfo(discipline).Code;


        // Keep display names and short codes paired so new disciplines stay in sync.
        private static (string DisplayName, string Code) GetInfo(Discipline discipline)
        {
            switch (discipline)
            {
                case Discipline.Architecture:
                    return ("Архитектура", "АР");
                case Discipline.StructuralDesign:
                    return ("Конструктивные решения", "КР");
                case Discipline.ElectricalSystems:
                    return ("Электроснабжение", "ЭОМ");
                case Discipline.CommunicationSystems:
                    return ("Системы связи", "СС");
                case Discipline.HeatingVentilation:
                    return ("Отопление и вентиляция", "ОВ");
                case Discipline.PlumbingSystems:
                    return ("Водоснабжение и канализация", "ВК");
                case Discipline.HVACSystems:
                    return ("Отопление, вентиляция и кондиционирование", "ОВиК");
                case Discipline.FireAlarmSystems:
                    return ("Пожарная сигнализация", "ПС");
                case Discipline.FireSuppressionSystems:
                    return ("Автоматическое пожаротушение", "АПТ");
                default:
                    return ("Не определена", "?");
            }
        }
    }
}
