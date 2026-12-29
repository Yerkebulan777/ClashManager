using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ClashManager.Helpers
{
    // Reads the grouping keys of clash results from the document: the levels and the grid, and for both sides of a
    // result the element that stands for it with its properties. Elements are cached across the tests of one run.
    internal sealed class ClashGroupingKeyReader
    {
        // Internal names, which do not depend on the UI language: the Revit category of the element, and the
        // element identifiers in the order of the reports.
        private const string RevitCategoryProperty = "LcRevitPropertyElementCategory";
        private const string RevitElementNameProperty = "LcRevitPropertyElementName";

        private static readonly string[] StoreyProperties =
        {
            "lcldrevit_parameter_-1001952", // Level
            "lcldrevit_parameter_-1001352", // Family level
            "lcldrevit_parameter_-1001383", // Reference level
            "lcldrevit_parameter_-1114000", // MEP reference level
            "lcldrevit_parameter_-1001350", // Base level
            "lcldrevit_parameter_-1001107"  // Wall base constraint
        };

        private static readonly string[] StoreyDisplayNames =
        {
            "Level", "Уровень", "Reference Level", "Опорный уровень",
            "Base Level", "Базовый уровень", "Base Constraint", "Зависимость снизу"
        };

        private static readonly (string CategoryName, string PropertyName)[] IdentitySources =
        {
            (PropertyCategoryNames.RevitElementId, DataPropertyNames.RevitElementIdValue),
            (PropertyCategoryNames.AutoCadEntityHandle, DataPropertyNames.AutoCadEntityHandleValue),
            (PropertyCategoryNames.MicrostationElementId, DataPropertyNames.MicrostationElementIdValue)
        };

        // The internal names of these properties are not known, so they are searched by the names Revit gives them
        // in the Russian and in the English interface.
        private static readonly string[] SystemPropertyNames = { "Имя системы", "Сокращение системы", "System Name", "System Abbreviation" };

        // Whether the level elevations were proven to be measured the way the storey mode assumes.
        private enum FrameState
        {
            NotChecked,
            Verified,
            Rejected
        }

        // Positions and elevations are doubles: anything below this is rounding.
        private const double FrameTolerance = 1e-6;

        private readonly Document document;
        private readonly Dictionary<ModelItem, Discipline> disciplinesByModel = new Dictionary<ModelItem, Discipline>();
        private readonly Dictionary<ModelItem, ClashGroupingSide> firstSides = new Dictionary<ModelItem, ClashGroupingSide>();
        private readonly Dictionary<ModelItem, int> elementOrdinals = new Dictionary<ModelItem, int>();
        private readonly Dictionary<ModelItem, (ClashGroupingKey Key, string Source)> elementStoreys =
            new Dictionary<ModelItem, (ClashGroupingKey, string)>();
        private readonly Dictionary<string, (int Count, string Example)> storeyDecisions =
            new Dictionary<string, (int, string)>();

        // The levels of the grid by height and the frame their elevations are measured in; read when first needed.
        private bool gridRead;
        private GridSystem gridSystem;
        private List<GridLevel> levels = new List<GridLevel>();
        private readonly Dictionary<string, int> levelIndexByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private double[] levelElevations = new double[0];
        private Point3D origin;
        private UnitVector3D up;
        private FrameState frameState = FrameState.NotChecked;


        public ClashGroupingKeyReader(Document document, IEnumerable<ItemFileModel> models)
        {
            this.document = document;
            foreach (ItemFileModel model in models ?? Enumerable.Empty<ItemFileModel>())
            {
                ModelItem item = model.GetModelItem();
                if (!IsDisposed(item))
                {
                    disciplinesByModel[item] = model.ProjectDiscipline;
                }
            }
        }


        // The elements stay cached; the statistics, the grid and the check of its frame belong to one test.
        public void BeginTest()
        {
            storeyDecisions.Clear();
            gridRead = false;
            levels.Clear();
            levelIndexByName.Clear();
            frameState = FrameState.NotChecked;
        }


        public ClashGroupingKeySource<ClashResult> StoreyKeys()
        {
            return new ClashGroupingKeySource<ClashResult>(StoreyKey, ClashGroupingRules.StoreyUnclassified);
        }


        // The system for plumbing/HVAC, the element for architecture/structure, else the place of the clash.
        public ClashGroupingKeySource<ClashResult> DisciplineKeys()
        {
            return new ClashGroupingKeySource<ClashResult>(
                result => FirstSide(result).DisciplineKey() ?? SpatialKey(result.Center), null);
        }


        private ClashGroupingKey StoreyKey(ClashResult result)
        {
            var first = ElementStorey(result.Item1, result.CompositeItem1);
            var second = ElementStorey(result.Item2, result.CompositeItem2);
            ClashGroupingKey key = ClashGroupingRules.CombineStoreys(first.Key, second.Key) ?? StoreyAtClashCenter(result);

            string decision;
            if (first.Key == null && second.Key == null)
            {
                decision = key == null ? "no level" : "clash center";
            }
            else if (first.Key == null || second.Key == null)
            {
                decision = first.Key == null ? "B only" : "A only";
            }
            else
            {
                decision = first.Key.Id == second.Key.Id ? "same level" : "different levels";
            }

            storeyDecisions.TryGetValue(decision, out var entry);
            string example = entry.Example ?? $"{result.DisplayName}: "
                + $"A={first.Key?.Label ?? "?"} ({first.Source ?? "missing"}), "
                + $"B={second.Key?.Label ?? "?"} ({second.Source ?? "missing"}) → {key?.Label ?? "Без этажа"}";
            storeyDecisions[decision] = (entry.Count + 1, example);
            return key;
        }


        public string DescribeStoreyDecisions()
        {
            return string.Join(", ", storeyDecisions.Select(entry => $"{entry.Key}={entry.Value.Count} [{entry.Value.Example}]"));
        }


        private (ClashGroupingKey Key, string Source) ElementStorey(ModelItem item, ModelItem composite)
        {
            var level = ElementStorey(item);
            return level.Key != null || Equals(item, composite) ? level : ElementStorey(composite);
        }


        private (ClashGroupingKey Key, string Source) ElementStorey(ModelItem item)
        {
            if (IsDisposed(item))
            {
                return default;
            }

            if (!elementStoreys.TryGetValue(item, out var level))
            {
                (string name, string source) = ReadElementStorey(item);
                int gridLevel = name != null && ReadGrid() && levelIndexByName.TryGetValue(name, out int foundLevel)
                    ? foundLevel
                    : -1;
                ClashGroupingKey key = gridLevel >= 0
                    ? ClashGroupingRules.StoreyKey(gridLevel, levels[gridLevel].DisplayName)
                    : ClashGroupingRules.NamedStoreyKey(name);
                level = (key, source);
                elementStoreys.Add(item, level);
            }

            return level;
        }


        private static (string Name, string Source) ReadElementStorey(ModelItem item)
        {
            string treeStorey = null;
            foreach (ModelItem node in item.AncestorsAndSelf)
            {
                if (IsDisposed(node) || node.HasModel)
                {
                    break;
                }

                // Native objects are freed at once, only strings are kept. Never dispose `category.Properties`: the
                // category hands out the same collection again and frees it itself.
                using (PropertyCategoryCollection categories = node.PropertyCategories)
                {
                    if (categories == null)
                    {
                        continue;
                    }

                    using (PropertyCategory level = categories.FindCategoryByDisplayName("Level") ?? categories.FindCategoryByDisplayName("Уровень"))
                    using (PropertyCategory element = categories.FindCategoryByName(NavisSearchHelper.ElementCategoryName)
                        ?? categories.FindCategoryByDisplayName("Element") ?? categories.FindCategoryByDisplayName("Элемент"))
                    {
                        string name = ReadStoreyValue(level?.Properties.FindPropertyByName(RevitElementNameProperty))
                            ?? ReadStoreyParameter(element?.Properties);
                        if (name != null)
                        {
                            return (name, "element property");
                        }

                        // Revit exports the level branch as Item.Layer. CAD layers need not represent levels.
                        if (treeStorey == null && (element?.Name?.StartsWith("LcRevitData", StringComparison.Ordinal) == true
                            || node.ClassName?.StartsWith("LcRevit", StringComparison.Ordinal) == true))
                        {
                            treeStorey = ReadStoreyValue(categories.FindPropertyByName(PropertyCategoryNames.Item, DataPropertyNames.ItemLayer));
                        }
                    }
                }
            }

            return treeStorey == null ? default : (treeStorey, "model tree");
        }


        private static string ReadStoreyParameter(DataPropertyCollection properties)
        {
            if (properties == null)
            {
                return null;
            }

            foreach (string propertyName in StoreyProperties)
            {
                string value = ReadStoreyValue(properties.FindPropertyByName(propertyName));
                if (value != null)
                {
                    return value;
                }
            }

            foreach (string displayName in StoreyDisplayNames)
            {
                string value = ReadStoreyValue(properties.FindPropertyByDisplayName(displayName));
                if (value != null)
                {
                    return value;
                }
            }

            return null;
        }


        // Disposes `property`: every caller passes one it has just looked up.
        private static string ReadStoreyValue(DataProperty property)
        {
            using (property)
            using (VariantData value = property?.Value)
            {
                if (IsDisposed(value))
                {
                    return null;
                }

                if (value.IsNamedConstant)
                {
                    return ClashGroupingRules.StoreyName(value.ToNamedConstant()?.DisplayName);
                }

                return value.IsDisplayString ? ClashGroupingRules.StoreyName(value.ToDisplayString()) : null;
            }
        }


        private ClashGroupingKey StoreyAtClashCenter(ClashResult result)
        {
            if (!ReadGrid())
            {
                return null;
            }

            Point3D center = result.Center;
            if (IsDisposed(center))
            {
                return null;
            }

            if (frameState != FrameState.Verified)
            {
                GridIntersection intersection = gridSystem.ClosestIntersection(center);

                // The intersection lies on its level, so its position proves or disproves the assumption about the
                // elevations. The sample is the first result that has an intersection, and a single miss makes
                // every result trust the level Navisworks reports as the nearest.
                if (frameState == FrameState.NotChecked && intersection != null)
                {
                    frameState = LiesOnItsLevel(intersection) ? FrameState.Verified : FrameState.Rejected;
                }

                if (frameState != FrameState.Verified)
                {
                    if (IsDisposed(intersection?.Level))
                    {
                        return null;
                    }

                    return ClashGroupingRules.StoreyKey(
                        ClashGroupingRules.FindNearestIndex(levelElevations, intersection.Level.Elevation),
                        intersection.Level.DisplayName);
                }
            }

            int storey = ClashGroupingRules.FindStoreyIndex(levelElevations, ElevationOf(center));
            return ClashGroupingRules.StoreyKey(storey, levels[storey].DisplayName);
        }


        private ClashGroupingKey SpatialKey(Point3D center)
        {
            if (IsDisposed(center))
            {
                return null;
            }

            ClashGroupingKey location = LocationKey(center);
            if (location != null)
            {
                return location;
            }

            double toMeters = UnitConversion.ScaleFactor(document.Units, Units.Meters);
            return ClashGroupingRules.CoordinateZoneKey(center.X * toMeters, center.Y * toMeters, center.Z * toMeters);
        }


        private ClashGroupingKey LocationKey(Point3D center)
        {
            if (!ReadGrid() || IsDisposed(gridSystem))
            {
                return null;
            }

            GridIntersection intersection = gridSystem.ClosestIntersection(center);
            Point3D position = IsDisposed(intersection) ? null : intersection.Position;
            if (IsDisposed(position))
            {
                return null;
            }

            return ClashGroupingRules.LocationKey(
                intersection.DisplayName,
                IsDisposed(intersection.Line1) ? null : intersection.Line1.DisplayName,
                IsDisposed(intersection.Line2) ? null : intersection.Line2.DisplayName,
                position.X,
                position.Y);
        }


        // Returns false when the document has no grid with levels.
        private bool ReadGrid()
        {
            if (!gridRead)
            {
                gridRead = true;
                gridSystem = document.IsClear || document.Grids == null ? null : document.Grids.ActiveSystem;
                if (!IsDisposed(gridSystem))
                {
                    foreach (GridLevel level in gridSystem.Levels)
                    {
                        if (!IsDisposed(level))
                        {
                            levels.Add(level);
                        }
                    }

                    levels.Sort((left, right) => left.Elevation.CompareTo(right.Elevation));
                    for (int i = 0; i < levels.Count; i++)
                    {
                        string trimmedName = levels[i].DisplayName?.Trim();
                        if (trimmedName != null && !levelIndexByName.ContainsKey(trimmedName))
                        {
                            levelIndexByName.Add(trimmedName, i);
                        }
                    }

                    levelElevations = levels.Select(level => level.Elevation).ToArray();
                    origin = gridSystem.Origin;
                    up = gridSystem.UpDirection;
                }
            }

            return levels.Count > 0;
        }


        // Height above the origin of the grid along its up direction.
        private double ElevationOf(Point3D point)
        {
            return (point.X - origin.X) * up.X + (point.Y - origin.Y) * up.Y + (point.Z - origin.Z) * up.Z;
        }


        private bool LiesOnItsLevel(GridIntersection intersection)
        {
            return !IsDisposed(intersection.Level) && !IsDisposed(intersection.Position)
                && Math.Abs(ElevationOf(intersection.Position) - intersection.Level.Elevation) <= FrameTolerance;
        }





        private ClashGroupingSide FirstSide(ClashResult result)
        {
            ModelItem item = result.Item1;
            if (IsDisposed(item))
            {
                item = result.CompositeItem1;
            }

            if (IsDisposed(item))
            {
                return ClashGroupingSide.Empty;
            }

            if (!firstSides.TryGetValue(item, out ClashGroupingSide side))
            {
                side = ReadSide(item);
                firstSides.Add(item, side);
            }

            return side;
        }


        private ClashGroupingSide ReadSide(ModelItem start)
        {
            ModelItem composite;
            ModelItem element = FindElement(start, out composite);
            Discipline discipline = FindModelDiscipline(start);
            string sourceFile = FindSourceFile(start);
            string id = FindIdentity(start);
            string nodeKey = null;
            if (string.IsNullOrEmpty(sourceFile) || string.IsNullOrEmpty(id))
            {
                if (!elementOrdinals.TryGetValue(element, out int ordinal))
                {
                    ordinal = elementOrdinals.Count + 1;
                    elementOrdinals.Add(element, ordinal);
                }

                nodeKey = "node" + ordinal;
            }

            using (PropertyCategoryCollection categories = element.PropertyCategories)
            {
                return new ClashGroupingSide
                {
                    HasElement = true,
                    SourceFile = sourceFile,
                    Id = id,
                    NodeKey = nodeKey,
                    Name = ClashGroupingRules.FirstNonEmpty(composite?.DisplayName, element.DisplayName, start.DisplayName),
                    Category = ClashGroupingRules.FirstNonEmpty(
                        FindProperty(categories, NavisSearchHelper.ElementCategoryName, RevitCategoryProperty),
                        element.ClassDisplayName,
                        null),
                    System = ClashGroupingSide.UsesSystem(discipline) ? FindSystem(categories) : null,
                    ModelDiscipline = discipline
                };
            }
        }


        // The nearest node carrying Revit element data is the element itself. Without such data (IFC, DWG...) the
        // highest composite node stands for it.
        internal static ModelItem FindElement(ModelItem start, out ModelItem composite)
        {
            composite = null;
            foreach (ModelItem node in start.AncestorsAndSelf)
            {
                if (IsDisposed(node) || node.HasModel)
                {
                    break;
                }

                if (HasCategory(node, NavisSearchHelper.ElementCategoryName))
                {
                    return node;
                }

                if (node.IsComposite)
                {
                    composite = node;
                }
            }

            return composite ?? start;
        }


        internal static string FindSourceFile(ModelItem start, bool preferFileName = false)
        {
            foreach (ModelItem node in start.AncestorsAndSelf)
            {
                if (IsDisposed(node))
                {
                    break;
                }

                if (node.HasModel && node.Model != null)
                {
                    return preferFileName
                        ? ClashGroupingRules.FirstNonEmpty(node.Model.FileName, node.Model.SourceFileName, node.DisplayName)
                        : ClashGroupingRules.FirstNonEmpty(node.Model.SourceFileName, node.Model.FileName, node.DisplayName);
                }
            }

            return null;
        }


        // Searched from the item up to its model file, which stands for a whole model rather than for an element.
        internal static string FindIdentity(ModelItem start)
        {
            foreach (ModelItem node in start.AncestorsAndSelf)
            {
                if (IsDisposed(node) || node.HasModel)
                {
                    break;
                }

                // Every PropertyCategories read goes to Navisworks, so one serves all the sources.
                using (PropertyCategoryCollection categories = node.PropertyCategories)
                {
                    foreach ((string CategoryName, string PropertyName) source in IdentitySources)
                    {
                        string id = FindProperty(categories, source.CategoryName, source.PropertyName);
                        if (id != null)
                        {
                            return id;
                        }
                    }
                }
            }

            return null;
        }


        private static string FindProperty(PropertyCategoryCollection categories, string categoryName, string propertyName)
        {
            using (PropertyCategory category = categories?.FindCategoryByName(categoryName))
            {
                return ReadValue(category?.Properties.FindPropertyByName(propertyName));
            }
        }


        private static string FindSystem(PropertyCategoryCollection categories)
        {
            using (PropertyCategory category = categories?.FindCategoryByName(NavisSearchHelper.ElementCategoryName))
            {
                if (category == null)
                {
                    return null;
                }

                foreach (string propertyName in SystemPropertyNames)
                {
                    string system = ReadValue(category.Properties.FindPropertyByDisplayName(propertyName));
                    if (system != null)
                    {
                        return system;
                    }
                }

                return null;
            }
        }


        // Disposes `property`: every caller passes one it has just looked up.
        internal static string ReadValue(DataProperty property)
        {
            try
            {
                using (property)
                using (VariantData value = property?.Value)
                {
                    if (value == null || value.IsDisposed)
                    {
                        return null;
                    }

                    string text;
                    if (value.IsDisplayString)
                    {
                        text = value.ToDisplayString();
                    }
                    else if (value.IsNamedConstant)
                    {
                        text = value.ToNamedConstant()?.DisplayName;
                    }
                    else if (value.IsInt32)
                    {
                        text = value.ToInt32().ToString(CultureInfo.InvariantCulture);
                    }
                    else
                    {
                        return null;
                    }

                    return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
                }
            }
            catch (Exception ex)
            {
                // An odd property value must not stop the grouping: the result simply goes on without it.
                LogManager.Debug(nameof(ClashGroupingKeyReader), $"Failed to read a property value: {ex.Message}");
                return null;
            }
        }


        internal static bool HasCategory(ModelItem item, string categoryName)
        {
            if (IsDisposed(item))
            {
                return false;
            }

            using (PropertyCategoryCollection categories = item.PropertyCategories)
            using (PropertyCategory category = categories?.FindCategoryByName(categoryName))
            {
                return category != null;
            }
        }


        // The model list can show the model root or individual layers. The nearest listed ancestor owns the element.
        private Discipline FindModelDiscipline(ModelItem start)
        {
            foreach (ModelItem node in start.AncestorsAndSelf)
            {
                if (IsDisposed(node))
                {
                    break;
                }

                if (disciplinesByModel.TryGetValue(node, out Discipline discipline))
                {
                    return discipline;
                }
            }

            return Discipline.Undefined;
        }


        internal static bool IsDisposed(NativeHandle handle)
        {
            return handle == null || handle.IsDisposed;
        }


    }
}
