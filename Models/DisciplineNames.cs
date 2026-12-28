namespace ClashManager.Models
{
    internal static class DisciplineNames
    {
        public static string GetDisplayName(Discipline discipline)
        {
            switch (discipline)
            {
                case Discipline.Architecture:
                    return "Архитектура";
                case Discipline.StructuralDesign:
                    return "Конструктивные решения";
                case Discipline.ElectricalSystems:
                    return "Электроснабжение";
                case Discipline.CommunicationSystems:
                    return "Системы связи";
                case Discipline.HeatingVentilation:
                    return "Отопление и вентиляция";
                case Discipline.PlumbingSystems:
                    return "Водоснабжение и канализация";
                case Discipline.HVACSystems:
                    return "Отопление, вентиляция и кондиционирование";
                case Discipline.FireAlarmSystems:
                    return "Пожарная сигнализация";
                case Discipline.FireSuppressionSystems:
                    return "Автоматическое пожаротушение";
                default:
                    return "Не определена";
            }
        }
    }
}
