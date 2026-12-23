using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Globalization;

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


        public ClashGroupingKey SystemKey()
        {
            return HasElement && UsesSystem(ModelDiscipline) && !string.IsNullOrWhiteSpace(System)
                ? ClashGroupingKey.Create("system|" + ModelDiscipline + "|" + System, System, string.Empty)
                : null;
        }


        public ClashGroupingKey DisciplineKey()
        {
            return UsesSystem(ModelDiscipline) ? SystemKey() ?? ElementKey() : ArchitectureOrStructureElementKey();
        }


        public static bool UsesSystem(Discipline discipline)
        {
            return discipline == Discipline.PlumbingSystems || discipline == Discipline.HeatingVentilation
                || discipline == Discipline.HVACSystems;
        }


        // "Стены BI_фасадная_система (ID 123456)"
        private string ElementLabel()
        {
            string name = string.IsNullOrEmpty(Name) ? ClashGroupingRules.UnnamedElement : Name;
            string label = string.IsNullOrEmpty(Category) ? name : Category + " " + name;
            return string.IsNullOrEmpty(Id) ? label : label + " (ID " + Id + ")";
        }
    }


    // Keys for storeys, grid intersections and coordinate zones.
    internal static class ClashGroupingRules
    {
        public const string StoreyUnclassified = "Без этажа";
        // Joins the two levels of grouping in the name of a group.
        public const string LevelSeparator = "_";
        internal const string UnnamedElement = "Без имени";

        private const string UnnamedLevel = "Без имени";
        private const double CoordinateZoneSizeMeters = 5;
        // The lowest bit pattern of a sortable number is that of the most negative double.
        private const ulong SignBit = 0x8000000000000000UL;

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


        // One crossing of grid axes. The storey key already names the level, and the same crossing in plan can be
        // reported from an adjacent grid level when a clash is near the ceiling, so the level is not part of the key.
        public static ClashGroupingKey LocationKey(string crossingName, string firstAxis, string secondAxis, double x, double y)
        {
            string crossing = FirstNonEmpty(JoinAxes(firstAxis, secondAxis), crossingName, UnnamedLevel);
            string position = SortableNumber(y) + SortableNumber(x);
            return ClashGroupingKey.Create("location|" + position + "|" + crossing, crossing, position, keepSeparate: true);
        }


        // Each zone includes its lower X, Y and Z boundaries and excludes its upper boundaries.
        public static ClashGroupingKey CoordinateZoneKey(double xMeters, double yMeters, double zMeters)
        {
            if (double.IsNaN(xMeters) || double.IsNaN(yMeters) || double.IsNaN(zMeters)
                || double.IsInfinity(xMeters) || double.IsInfinity(yMeters) || double.IsInfinity(zMeters))
            {
                return null;
            }

            double x = Math.Floor(xMeters / CoordinateZoneSizeMeters) * CoordinateZoneSizeMeters;
            double y = Math.Floor(yMeters / CoordinateZoneSizeMeters) * CoordinateZoneSizeMeters;
            double z = Math.Floor(zMeters / CoordinateZoneSizeMeters) * CoordinateZoneSizeMeters;
            string sortKey = SortableNumber(z) + SortableNumber(y) + SortableNumber(x);
            string label = FormattableString.Invariant($"Зона X={x:0}, Y={y:0}, Z={z:0} м");
            return ClashGroupingKey.Create("zone|" + sortKey, label, sortKey, keepSeparate: true);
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


        // Fixed arity, not params: this runs per element and a params array would be allocated on every call.
        internal static string FirstNonEmpty(string first, string second, string third)
        {
            return !string.IsNullOrEmpty(first) ? first
                : !string.IsNullOrEmpty(second) ? second
                : !string.IsNullOrEmpty(third) ? third
                : null;
        }
    }
}
