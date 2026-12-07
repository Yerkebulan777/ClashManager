using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ClashManager.Helpers
{
    // The element on side A and the properties used to group its clash results.
    internal sealed class ClashGroupingSide
    {
        public static readonly ClashGroupingSide Empty = new ClashGroupingSide();


        // false when nothing is left on this side of the result.
        public bool HasElement { get; internal set; }
        // Model file of the element: elements of different models can share an Id.
        public string SourceFile { get; internal set; }
        // Revit Element Id or the identifier of a CAD element; null when the element has none.
        public string Id { get; internal set; }
        // What tells the element apart when it has no Id.
        public string NodeKey { get; internal set; }
        public string Name { get; internal set; }
        // Revit category of the element, else its class.
        public string Category { get; internal set; }
        // System of a MEP element.
        public string System { get; internal set; }
        public Discipline ModelDiscipline { get; internal set; }


        private bool IsArchitectureOrStructure => ModelDiscipline == Discipline.Architecture
            || ModelDiscipline == Discipline.StructuralDesign;


        public ClashGroupingKey ElementKey()
        {
            if (!HasElement)
            {
                return null;
            }

            bool identified = !string.IsNullOrEmpty(Id) && !string.IsNullOrEmpty(SourceFile);
            return ClashGroupingKey.Create(identified ? SourceFile + "|" + Id : NodeKey, ElementLabel(), string.Empty);
        }


        public ClashGroupingKey ArchitectureOrStructureElementKey()
        {
            return IsArchitectureOrStructure ? ElementKey() : null;
        }


        public ClashGroupingKey CategoryKey()
        {
            return HasElement && IsArchitectureOrStructure && !string.IsNullOrEmpty(Category)
                ? ClashGroupingKey.Create("category" + Category, Category, string.Empty)
                : null;
        }


        public ClashGroupingKey SystemKey()
        {
            bool isPlumbingOrHvac = ModelDiscipline == Discipline.PlumbingSystems
                || ModelDiscipline == Discipline.HeatingVentilation || ModelDiscipline == Discipline.HVACSystems;
            return HasElement && isPlumbingOrHvac && !string.IsNullOrEmpty(System)
                ? ClashGroupingKey.Create("system" + System, System, string.Empty)
                : null;
        }


        // "Стены BI_фасадная_система (ID 123456)"
        private string ElementLabel()
        {
            string name = string.IsNullOrEmpty(Name) ? ClashGroupingRules.UnnamedElement : Name;
            string label = string.IsNullOrEmpty(Category) ? name : Category + " " + name;
            return string.IsNullOrEmpty(Id) ? label : label + " (ID " + Id + ")";
        }
    }


    // Grouping mode names and keys for storeys and grid intersections.
    internal static class ClashGroupingRules
    {
        public const string StoreyUnclassified = "Без этажа";
        public const string LocationUnclassified = "Вне осей";
        // Joins the two modes in the name of a group.
        public const string LevelSeparator = "_";
        internal const string UnnamedElement = "Без имени";

        private const string UnnamedLevel = "Без имени";
        // The lowest bit pattern of a sortable number is that of the most negative double.
        private const ulong SignBit = 0x8000000000000000UL;

        // The modes of both levels of grouping with their names, as the pane lists them.
        public static readonly List<KeyValuePair<GroupingMode, string>> GroupByModes = CreateModeList(false);
        public static readonly List<KeyValuePair<GroupingMode, string>> ThenByModes = CreateModeList(true);


        public static string ModeLabel(GroupingMode mode)
        {
            switch (mode)
            {
                case GroupingMode.None:
                    return "нет";
                case GroupingMode.Storey:
                    return "Этаж";
                case GroupingMode.Location:
                    return "Пересечение осей";
                case GroupingMode.ClashElement:
                    return "Элемент АР/КЖ";
                case GroupingMode.ElementA:
                    return "Элемент A";
                case GroupingMode.ElementCategory:
                    return "Категория АР/КЖ";
                case GroupingMode.MepSystem:
                    return "Система ВК/ОВ";
                default:
                    throw new ArgumentOutOfRangeException(nameof(mode), mode, "Not a grouping mode.");
            }
        }


        // Name of the group for results without a key, or null to keep them separate.
        public static string UnclassifiedLabel(GroupingMode mode)
        {
            switch (mode)
            {
                case GroupingMode.Storey:
                    return StoreyUnclassified;
                case GroupingMode.Location:
                    return LocationUnclassified;
                case GroupingMode.ClashElement:
                case GroupingMode.ElementA:
                case GroupingMode.ElementCategory:
                case GroupingMode.MepSystem:
                    return null;
                default:
                    throw new ArgumentOutOfRangeException(nameof(mode), mode, "Not a grouping mode.");
            }
        }


        // The storey is the level the clash lies on or above: a clash under a ceiling stays on its own floor,
        // whereas the nearest level would send it to the floor above. The elevations are sorted by height.
        public static int FindStoreyIndex(IList<double> elevations, double elevation)
        {
            int index = 0;
            for (int i = 0; i < elevations.Count; i++)
            {
                if (elevations[i] > elevation)
                {
                    break;
                }

                index = i;
            }

            return index;
        }


        public static int FindNearestIndex(IList<double> elevations, double elevation)
        {
            int index = 0;
            double best = double.MaxValue;
            for (int i = 0; i < elevations.Count; i++)
            {
                double distance = Math.Abs(elevations[i] - elevation);
                if (distance < best)
                {
                    best = distance;
                    index = i;
                }
            }

            return index;
        }


        public static ClashGroupingKey StoreyKey(int levelIndex, string levelName)
        {
            return ClashGroupingKey.Create(
                "level" + levelIndex.ToString(CultureInfo.InvariantCulture),
                string.IsNullOrEmpty(levelName) ? UnnamedLevel : levelName,
                LevelSortKey(levelIndex));
        }


        public static ClashGroupingKey NamedStoreyKey(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }

            string normalized = name.ToUpperInvariant();
            return ClashGroupingKey.Create("named-level:" + normalized, name, "\ufffe" + normalized);
        }


        public static ClashGroupingKey CombineStoreys(ClashGroupingKey first, ClashGroupingKey second)
        {
            if (first == null || second == null || first.Id == second.Id)
            {
                return first ?? second;
            }

            string firstLength = first.Id.Length.ToString(CultureInfo.InvariantCulture);
            return ClashGroupingKey.Create(
                "level-pair:" + firstLength + ":" + first.Id + second.Id,
                first.Label + " → " + second.Label,
                first.SortKey + "\0" + second.SortKey);
        }


        public static string StoreyName(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            // Revit element references can be exported as Level "name", #id instead of plain text.
            int start = text.IndexOf('"');
            int end = text.LastIndexOf("\", #", StringComparison.Ordinal);
            string name = (start >= 0 && end > start ? text.Substring(start + 1, end - start - 1) : text).Trim();
            switch (name.Trim('<', '>').Trim().ToUpperInvariant())
            {
                case "":
                case "NO LEVEL":
                case "NONE":
                case "БЕЗ УРОВНЯ":
                case "НЕТ":
                    return null;
                default:
                    return name;
            }
        }


        // A location is one crossing of grid axes at one level. Its groups go by level, then by the place of the
        // crossing in the plan; the crossing is named by its level too when the location is all the group says.
        public static ClashGroupingKey LocationKey(
            int levelIndex,
            string levelName,
            string crossingName,
            string firstAxis,
            string secondAxis,
            double x,
            double y,
            bool withLevel)
        {
            string crossing = FirstNonEmpty(crossingName, JoinAxes(firstAxis, secondAxis), UnnamedLevel);
            string label = withLevel && !string.IsNullOrEmpty(levelName) ? crossing + " : " + levelName : crossing;
            string id = "location" + levelIndex.ToString(CultureInfo.InvariantCulture)
                + "|" + (levelName ?? string.Empty) + "|" + (firstAxis ?? string.Empty) + "|" + (secondAxis ?? string.Empty);
            return ClashGroupingKey.Create(id, label, LevelSortKey(levelIndex) + SortableNumber(y) + SortableNumber(x));
        }


        // A number as text that sorts like the number, whatever its size and sign.
        public static string SortableNumber(double value)
        {
            if (double.IsNaN(value))
            {
                value = 0;
            }

            // Negative zero would otherwise sort above every number.
            if (value == 0)
            {
                value = 0;
            }

            ulong bits = BitConverter.ToUInt64(BitConverter.GetBytes(value), 0);
            // The bits of a positive double already grow with its value; a negative one is flipped so that it
            // sorts before every positive one and backwards among the negatives.
            bits = (bits & SignBit) != 0 ? ~bits : bits ^ SignBit;
            return bits.ToString("X16", CultureInfo.InvariantCulture);
        }


        private static string LevelSortKey(int levelIndex)
        {
            return levelIndex.ToString("0000", CultureInfo.InvariantCulture);
        }


        private static string JoinAxes(string firstAxis, string secondAxis)
        {
            if (string.IsNullOrEmpty(firstAxis))
            {
                return secondAxis;
            }

            return string.IsNullOrEmpty(secondAxis) ? firstAxis : firstAxis + "-" + secondAxis;
        }


        internal static string FirstNonEmpty(params string[] values)
        {
            foreach (string value in values)
            {
                if (!string.IsNullOrEmpty(value))
                {
                    return value;
                }
            }

            return null;
        }


        private static List<KeyValuePair<GroupingMode, string>> CreateModeList(bool withNone)
        {
            IEnumerable<GroupingMode> modes = Enum.GetValues(typeof(GroupingMode)).Cast<GroupingMode>();
            if (!withNone)
            {
                modes = modes.Where(mode => mode != GroupingMode.None);
            }

            return modes.Select(mode => new KeyValuePair<GroupingMode, string>(mode, ModeLabel(mode))).ToList();
        }
    }
}
