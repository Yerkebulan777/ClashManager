using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ClashManager.Helpers
{
    // Reads the grouping keys of the results of one clash test from the document: the levels and the grid,
    // and for both sides of a result the element that stands for it with its properties.
    internal sealed class ClashGroupingKeyReader
    {
        // Internal names, which do not depend on the UI language: the Revit category of the element, and the
        // element identifiers in the order of the reports.
        private const string RevitCategoryProperty = "LcRevitPropertyElementCategory";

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
        private readonly ClashTest test;
        // Discipline given to the models in the pane, by the items the model list shows for them.
        private readonly Dictionary<Guid, DisciplineKind> kindsByItem = new Dictionary<Guid, DisciplineKind>();
        // A node can be met on both sides of a clash, so the side is part of what is remembered about it.
        private readonly Dictionary<ModelItem, ClashGroupingSide> firstSides = new Dictionary<ModelItem, ClashGroupingSide>();
        private readonly Dictionary<ModelItem, ClashGroupingSide> secondSides = new Dictionary<ModelItem, ClashGroupingSide>();
        private DisciplineKind? selectionKindFirst;
        private DisciplineKind? selectionKindSecond;
        private int sideCount;

        // The levels of the grid by height and the frame their elevations are measured in; read when first needed.
        private bool gridRead;
        private GridSystem gridSystem;
        private List<GridLevel> levels = new List<GridLevel>();
        private double[] levelElevations = new double[0];
        private Point3D origin;
        private UnitVector3D up;
        private FrameState frameState = FrameState.NotChecked;


        public ClashGroupingKeyReader(Document document, ClashTest test, IEnumerable<ItemFileModel> models)
        {
            this.document = document;
            this.test = test;

            foreach (ItemFileModel model in models ?? Enumerable.Empty<ItemFileModel>())
            {
                ModelItem item = model.GetModelItem();
                if (model.ProjectDiscipline != Discipline.Undefined && !IsDisposed(item))
                {
                    kindsByItem[item.InstanceGuid] = ClashGroupingRules.KindOf(model.ProjectDiscipline);
                }
            }
        }


        // isTopLevel tells the location mode that its groups have no group above them, so they name their level too.
        public ClashGroupingKeySource<ClashResult> KeysFor(GroupingMode mode, bool isTopLevel)
        {
            Func<ClashResult, ClashGroupingKey> keyOf;
            switch (mode)
            {
                case GroupingMode.Storey:
                    keyOf = StoreyKey;
                    break;
                case GroupingMode.Location:
                    keyOf = result => LocationKey(result, isTopLevel);
                    break;
                case GroupingMode.ClashElement:
                    keyOf = ElementKey;
                    break;
                case GroupingMode.ElementCategory:
                    keyOf = CategoryKey;
                    break;
                case GroupingMode.MepSystem:
                    keyOf = SystemKey;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(mode), mode, "Not a grouping mode.");
            }

            return new ClashGroupingKeySource<ClashResult>(keyOf, ClashGroupingRules.UnclassifiedLabel(mode));
        }



        private ClashGroupingKey StoreyKey(ClashResult result)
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


        private ClashGroupingKey LocationKey(ClashResult result, bool withLevel)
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

            GridIntersection intersection = gridSystem.ClosestIntersection(center);
            if (intersection == null)
            {
                return null;
            }

            // The level the intersection reports, as its place among the levels by height.
            GridLevel level = intersection.Level;
            bool hasLevel = !IsDisposed(level);
            Point3D position = intersection.Position;
            bool hasPosition = !IsDisposed(position);
            return ClashGroupingRules.LocationKey(
                hasLevel ? ClashGroupingRules.FindNearestIndex(levelElevations, level.Elevation) : 0,
                hasLevel ? level.DisplayName : null,
                intersection.DisplayName,
                IsDisposed(intersection.Line1) ? null : intersection.Line1.DisplayName,
                IsDisposed(intersection.Line2) ? null : intersection.Line2.DisplayName,
                hasPosition ? position.X : 0,
                hasPosition ? position.Y : 0,
                withLevel);
        }


        // Returns false when the document has no grid with levels.
        private bool ReadGrid()
        {
            if (!gridRead)
            {
                gridRead = true;
                gridSystem = document.IsClear || document.Grids == null ? null : document.Grids.ActiveSystem;
                if (gridSystem != null)
                {
                    foreach (GridLevel level in gridSystem.Levels)
                    {
                        if (!IsDisposed(level))
                        {
                            levels.Add(level);
                        }
                    }

                    levels.Sort((left, right) => left.Elevation.CompareTo(right.Elevation));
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





        private ClashGroupingKey ElementKey(ClashResult result)
        {
            return ClashGroupingSide.Host(FirstSide(result), SecondSide(result))?.ElementKey();
        }


        private ClashGroupingKey CategoryKey(ClashResult result)
        {
            return ClashGroupingSide.Host(FirstSide(result), SecondSide(result))?.CategoryKey();
        }


        private ClashGroupingKey SystemKey(ClashResult result)
        {
            return ClashGroupingSide.WithSystem(FirstSide(result), SecondSide(result))?.SystemKey();
        }


        private ClashGroupingSide FirstSide(ClashResult result)
        {
            return Side(result.Item1, result.CompositeItem1, firstSides, true);
        }


        private ClashGroupingSide SecondSide(ClashResult result)
        {
            return Side(result.Item2, result.CompositeItem2, secondSides, false);
        }


        private ClashGroupingSide Side(ModelItem item, ModelItem compositeItem, Dictionary<ModelItem, ClashGroupingSide> sides, bool isFirst)
        {
            ModelItem start = !IsDisposed(item) ? item : (!IsDisposed(compositeItem) ? compositeItem : null);
            if (start == null)
            {
                return ClashGroupingSide.Empty;
            }

            ClashGroupingSide side;
            if (!sides.TryGetValue(start, out side))
            {
                side = ReadSide(start, ++sideCount, isFirst);
                sides.Add(start, side);
            }

            return side;
        }


        private ClashGroupingSide ReadSide(ModelItem start, int ordinal, bool isFirst)
        {
            ModelItem composite;
            ModelItem element = FindElement(start, out composite);
            string sourceFile = FindSourceFile(start);

            return new ClashGroupingSide
            {
                HasElement = true,
                SourceFile = sourceFile,
                Id = FindIdentity(start),
                NodeKey = "node" + ordinal,
                Name = FirstNonEmpty(composite?.DisplayName, element.DisplayName, start.DisplayName),
                Category = FirstNonEmpty(
                    FindProperty(element, NavisSearchHelper.ElementCategoryName, RevitCategoryProperty),
                    element.ClassDisplayName),
                System = FindSystem(element),
                Kind = FindKind(start, sourceFile, isFirst)
            };
        }


        // The nearest node carrying Revit element data is the element itself. Without such data (IFC, DWG...) the
        // highest composite node stands for it.
        private static ModelItem FindElement(ModelItem start, out ModelItem composite)
        {
            composite = null;
            foreach (ModelItem node in start.AncestorsAndSelf)
            {
                if (IsDisposed(node))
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


        private static string FindSourceFile(ModelItem start)
        {
            foreach (ModelItem node in start.AncestorsAndSelf)
            {
                if (IsDisposed(node))
                {
                    break;
                }

                if (node.HasModel && node.Model != null)
                {
                    return FirstNonEmpty(node.Model.SourceFileName, node.Model.FileName, node.DisplayName);
                }
            }

            return null;
        }


        // Searched from the item up to its model file, which stands for a whole model rather than for an element.
        private static string FindIdentity(ModelItem start)
        {
            foreach (ModelItem node in start.AncestorsAndSelf)
            {
                if (IsDisposed(node) || node.HasModel)
                {
                    break;
                }

                foreach ((string CategoryName, string PropertyName) source in IdentitySources)
                {
                    string id = FindProperty(node, source.CategoryName, source.PropertyName);
                    if (id != null)
                    {
                        return id;
                    }
                }
            }

            return null;
        }


        private static string FindProperty(ModelItem item, string categoryName, string propertyName)
        {
            if (IsDisposed(item) || item.PropertyCategories == null)
            {
                return null;
            }

            PropertyCategory category = item.PropertyCategories.FindCategoryByName(categoryName);
            return category == null ? null : ReadValue(category.Properties.FindPropertyByName(propertyName));
        }


        private static string FindSystem(ModelItem element)
        {
            if (IsDisposed(element) || element.PropertyCategories == null)
            {
                return null;
            }

            PropertyCategory category = element.PropertyCategories.FindCategoryByName(NavisSearchHelper.ElementCategoryName);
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


        private static string ReadValue(DataProperty property)
        {
            try
            {
                VariantData value = property == null ? null : property.Value;
                if (value == null || value.IsDisposed)
                {
                    return null;
                }

                string text = value.ToDisplayString();
                return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
            }
            catch (Exception ex)
            {
                // An odd property value must not stop the grouping: the result simply goes on without it.
                LogManager.Debug(nameof(ClashGroupingKeyReader), $"Failed to read a property value: {ex.Message}");
                return null;
            }
        }


        private static bool HasCategory(ModelItem item, string categoryName)
        {
            return !IsDisposed(item) && item.PropertyCategories != null
                && item.PropertyCategories.FindCategoryByName(categoryName) != null;
        }


        // The discipline given to the model in the pane is the most precise; then the code in the path of the model
        // file; the selection of the test stands in for the models without one.
        private DisciplineKind FindKind(ModelItem start, string sourceFile, bool isFirst)
        {
            foreach (ModelItem node in start.AncestorsAndSelf)
            {
                if (IsDisposed(node))
                {
                    break;
                }

                DisciplineKind kind;
                if (kindsByItem.TryGetValue(node.InstanceGuid, out kind))
                {
                    return kind;
                }
            }

            DisciplineKind codeKind = ClashGroupingRules.KindFromPath(sourceFile);
            return codeKind != DisciplineKind.Unknown ? codeKind : FindSelectionKind(isFirst);
        }


        private DisciplineKind FindSelectionKind(bool isFirst)
        {
            if (selectionKindFirst == null)
            {
                selectionKindFirst = ReadSelectionKind(test == null ? null : test.SelectionA);
                selectionKindSecond = ReadSelectionKind(test == null ? null : test.SelectionB);
            }

            return isFirst ? selectionKindFirst.Value : selectionKindSecond.Value;
        }


        // The selection of a test is named by its discipline, like the selection sets "АР Стены" or "MEP Воздуховоды".
        private DisciplineKind ReadSelectionKind(ClashSelection clashSelection)
        {
            try
            {
                Selection selection = clashSelection == null ? null : clashSelection.Selection;
                if (selection == null)
                {
                    return DisciplineKind.Unknown;
                }

                if (selection.HasSelectionSources)
                {
                    foreach (SelectionSource source in selection.SelectionSources)
                    {
                        if (source == null)
                        {
                            continue;
                        }

                        SavedItem selectionSet = document.SelectionSets.ResolveSelectionSource(source);
                        DisciplineKind kind = ClashGroupingRules.KindFromText(selectionSet == null ? source.ToString() : selectionSet.DisplayName);
                        if (kind != DisciplineKind.Unknown)
                        {
                            return kind;
                        }
                    }
                }

                if (selection.HasExplicitSelection)
                {
                    foreach (ModelItem item in selection.ExplicitSelection)
                    {
                        DisciplineKind kind = ClashGroupingRules.KindFromPath(FindSourceFile(item));
                        if (kind != DisciplineKind.Unknown)
                        {
                            return kind;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                // The discipline is a hint only: without it the element modes fall back to Selection A.
                LogManager.Debug(nameof(ClashGroupingKeyReader), $"Failed to read the discipline of a selection: {ex.Message}");
            }

            return DisciplineKind.Unknown;
        }


        private static string FirstNonEmpty(params string[] values)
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


        private static bool IsDisposed(NativeHandle handle)
        {
            return handle == null || handle.IsDisposed;
        }


    }
}
