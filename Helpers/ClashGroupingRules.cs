using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace ClashManager.Helpers
{
    // What a side of a clash is in this project: the architecture and structure models are the "host" a clash is
    // described by, the other disciplines are MEP and carry systems.
    internal enum DisciplineKind
    {
        Unknown,
        Architectural,
        Structural,
        Mep
    }


    // One side of a clash result, read once from the document: the element that stands for it and what it is grouped by.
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
        public DisciplineKind Kind { get; internal set; }


        public bool IsHost => Kind == DisciplineKind.Architectural || Kind == DisciplineKind.Structural;

        public bool IsMep => Kind == DisciplineKind.Mep;


        public ClashGroupingKey ElementKey()
        {
            if (!HasElement)
            {
                return null;
            }

            bool identified = !string.IsNullOrEmpty(Id) && !string.IsNullOrEmpty(SourceFile);
            return ClashGroupingKey.Create(identified ? SourceFile + "|" + Id : NodeKey, ElementLabel(), string.Empty);
        }


        public ClashGroupingKey CategoryKey()
        {
            return HasElement && !string.IsNullOrEmpty(Category)
                ? ClashGroupingKey.Create("category" + Category, Category, string.Empty)
                : null;
        }


        public ClashGroupingKey SystemKey()
        {
            return HasElement && !string.IsNullOrEmpty(System)
                ? ClashGroupingKey.Create("system" + System, System, string.Empty)
                : null;
        }


        // The clash is described by its АР/КЖ element when exactly one side is one, otherwise by the element of Selection A.
        // null when neither side has an element.
        public static ClashGroupingSide Host(ClashGroupingSide first, ClashGroupingSide second)
        {
            ClashGroupingSide side;
            if (first.IsHost == second.IsHost)
            {
                side = first.HasElement ? first : second;
            }
            else
            {
                side = first.IsHost ? first : second;
            }

            return side.HasElement ? side : null;
        }


        // Only a MEP side carries a system: the only one of the clash, otherwise the one of Selection A; the other
        // side stands in when it has none. null when neither has a system.
        public static ClashGroupingSide WithSystem(ClashGroupingSide first, ClashGroupingSide second)
        {
            bool firstIsMep = first.IsMep;
            ClashGroupingSide side = firstIsMep == second.IsMep || firstIsMep ? first : second;
            if (!string.IsNullOrEmpty(side.System))
            {
                return side;
            }

            ClashGroupingSide other = side == first ? second : first;
            return string.IsNullOrEmpty(other.System) ? null : other;
        }


        // "Стены BI_фасадная_система (ID 123456)"
        private string ElementLabel()
        {
            string name = string.IsNullOrEmpty(Name) ? ClashGroupingRules.UnnamedElement : Name;
            string label = string.IsNullOrEmpty(Category) ? name : Category + " " + name;
            return string.IsNullOrEmpty(Id) ? label : label + " (ID " + Id + ")";
        }
    }


    // Rules of the grouping that need no document: the texts of the pane, the discipline codes,
    // and the keys of the storeys and of the grid.
    internal static class ClashGroupingRules
    {
        public const string StoreyUnclassified = "Без этажа";
        public const string LocationUnclassified = "Вне осей";
        public const string ElementUnclassified = "Без элемента";
        public const string CategoryUnclassified = "Без категории";
        public const string SystemUnclassified = "Без системы";
        // Joins the two modes in the name of a group.
        public const string LevelSeparator = "_";
        internal const string UnnamedElement = "Без имени";

        private const string UnnamedLevel = "Без имени";
        // Parent folders checked for a discipline code once the file name has none: the code of a model sits in one
        // of the nearest folders, the farther ones are not about the model.
        private const int FolderDepth = 3;
        // The lowest bit pattern of a sortable number is that of the most negative double.
        private const ulong SignBit = 0x8000000000000000UL;

        private static readonly char[] PathSeparators = { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, ':' };

        private static readonly Dictionary<string, DisciplineKind> KindsByCode = CreateKindsByCode();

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
                case GroupingMode.ElementCategory:
                    return "Категория АР/КЖ";
                case GroupingMode.MepSystem:
                    return "Система ВК/ОВ";
                default:
                    throw new ArgumentOutOfRangeException(nameof(mode), mode, "Not a grouping mode.");
            }
        }


        // Name of the group for the results the mode cannot classify.
        public static string UnclassifiedLabel(GroupingMode mode)
        {
            switch (mode)
            {
                case GroupingMode.Storey:
                    return StoreyUnclassified;
                case GroupingMode.Location:
                    return LocationUnclassified;
                case GroupingMode.ClashElement:
                    return ElementUnclassified;
                case GroupingMode.ElementCategory:
                    return CategoryUnclassified;
                case GroupingMode.MepSystem:
                    return SystemUnclassified;
                default:
                    throw new ArgumentOutOfRangeException(nameof(mode), mode, "Not a grouping mode.");
            }
        }


        public static DisciplineKind KindOf(Discipline discipline)
        {
            switch (discipline)
            {
                case Discipline.Architecture:
                    return DisciplineKind.Architectural;
                case Discipline.StructuralDesign:
                    return DisciplineKind.Structural;
                case Discipline.Undefined:
                    return DisciplineKind.Unknown;
                default:
                    return DisciplineKind.Mep;
            }
        }


        // The discipline code of a text as a whole word, so "AR" is found in "3240_01_03_S1_AR_01_M3.nwc"
        // and not inside another word.
        public static DisciplineKind KindFromText(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return DisciplineKind.Unknown;
            }

            int start = -1;
            for (int i = 0; i <= text.Length; i++)
            {
                if (i < text.Length && char.IsLetter(text[i]))
                {
                    if (start < 0)
                    {
                        start = i;
                    }
                }
                else if (start >= 0)
                {
                    DisciplineKind kind;
                    if (KindsByCode.TryGetValue(text.Substring(start, i - start), out kind))
                    {
                        return kind;
                    }

                    start = -1;
                }
            }

            return DisciplineKind.Unknown;
        }


        // The file name first, then the nearest parent folders: the code closest to the file is the most specific one.
        public static DisciplineKind KindFromPath(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return DisciplineKind.Unknown;
            }

            string[] parts = path.Split(PathSeparators);
            int last = Math.Max(0, parts.Length - 1 - FolderDepth);
            for (int i = parts.Length - 1; i >= last; i--)
            {
                DisciplineKind kind = KindFromText(parts[i]);
                if (kind != DisciplineKind.Unknown)
                {
                    return kind;
                }
            }

            return DisciplineKind.Unknown;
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


        // The section codes of the project structure, "MEP" as the selection sets have it, and the same disciplines
        // in Russian. The electrical and low voltage codes only matter here as "not АР/КЖ", so they are all MEP.
        // The codes are matched as whole words in upper case, or as the project structure spells them: a folder
        // like "ov" met on the way to a model is not a code.
        private static Dictionary<string, DisciplineKind> CreateKindsByCode()
        {
            Dictionary<string, DisciplineKind> kinds = new Dictionary<string, DisciplineKind>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, Discipline> section in ProjectStructureHelper.DisciplinesBySection)
            {
                kinds[section.Key] = KindOf(section.Value);
                kinds[section.Key.ToUpperInvariant()] = KindOf(section.Value);
            }

            kinds["MEP"] = DisciplineKind.Mep;
            kinds["АР"] = DisciplineKind.Architectural;
            kinds["КЖ"] = DisciplineKind.Structural;
            kinds["ОВ"] = DisciplineKind.Mep;
            kinds["ВК"] = DisciplineKind.Mep;
            kinds["ОВиК"] = DisciplineKind.Mep;
            kinds["ОВИК"] = DisciplineKind.Mep;
            kinds["ЭОМ"] = DisciplineKind.Mep;
            kinds["СС"] = DisciplineKind.Mep;
            return kinds;
        }
    }
}
