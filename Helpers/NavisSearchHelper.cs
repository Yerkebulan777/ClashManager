using Autodesk.Navisworks.Api;
using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;


namespace ClashManager.Helpers
{
    internal static class NavisSearchHelper
    {
        internal const string ElementCategoryName = "LcRevitData_Element";
        internal const string LegacyElementCategoryName = "LcRevitData";

        private static PropertyCategory FindElementCategory(ModelItem item)
        {
            var categories = item.PropertyCategories;
            return categories.FindCategoryByName(ElementCategoryName)
                ?? categories.FindCategoryByName(LegacyElementCategoryName);
        }

        private const int MaxDistinctMatchedSamplesPerContainer = 8;
        private const int MaxHomogeneousSamplesPerContainer = 2;
        private const int MaxMatchedInspectedPerContainer = 32;
        private const int MaxNonMatchingLeavesPerContainer = 8;


        internal sealed class PropertyScanSession : IDisposable
        {
            private sealed class ContainerFrame : IDisposable
            {
                public IEnumerator<ModelItem> Children { get; }
                public bool CanEarlyBreak { get; }
                public int MatchedSamples;
                public int MatchedInspected;
                public int SameNameMatches;
                public int NonMatchingLeaves;
                public string FirstMatchedName;
                public HashSet<string> SeenNames;

                public ContainerFrame(ModelItem container)
                {
                    Children = container.Children.GetEnumerator();
                    CanEarlyBreak = !container.HasModel && !container.IsLayer;
                }

                public void Dispose()
                {
                    Children.Dispose();
                }
            }

            private readonly Stack<ModelItem> pendingContainers = new Stack<ModelItem>();
            private readonly Dictionary<string, DataProperty> properties = new Dictionary<string, DataProperty>(StringComparer.Ordinal);
            private ContainerFrame activeFrame;

            public PropertyScanSession(Document document)
            {
                if (document == null)
                {
                    LogManager.Warn(nameof(NavisSearchHelper), "Property scan: document is null.");
                    return;
                }

                for (int i = document.Models.Count - 1; i >= 0; i--)
                {
                    ModelItem root = document.Models[i].RootItem;
                    if (root == null || root.IsDisposed)
                    {
                        LogManager.Warn(nameof(NavisSearchHelper), $"Property scan: model #{i} has no usable root item.");
                        continue;
                    }

                    PropertyCategory rootCategory = FindElementCategory(root);
                    if (rootCategory != null)
                    {
                        CollectProperties(rootCategory);
                    }
                    else if (root.Children.First != null)
                    {
                        pendingContainers.Push(root);
                    }
                    else
                    {
                        LogManager.Warn(nameof(NavisSearchHelper), $"Property scan: model #{i} '{root.DisplayName}' has no category and no children.");
                    }
                }
            }

            // Supported properties collected so far: all of them only after Step returns true.
            public Dictionary<string, DataProperty> Found => properties;

            // With `required`, also stops once those properties are collected; the next call resumes the scan.
            public bool Step(int timeBudgetMs, IReadOnlyCollection<string> required = null)
            {
                Stopwatch stopwatch = timeBudgetMs > 0 ? Stopwatch.StartNew() : null;
                int itemsChecked = 0;
                int checkedCount = -1;

                while (activeFrame != null || pendingContainers.Count > 0)
                {
                    // The answer changes only when a property is added: asking for every item would allocate for nothing.
                    if (required != null && properties.Count != checkedCount)
                    {
                        checkedCount = properties.Count;
                        if (HasProperties(properties, required))
                        {
                            LogManager.Info(nameof(NavisSearchHelper), $"Property scan paused: required properties found, properties={properties.Count}.");
                            break;
                        }
                    }

                    if (activeFrame == null)
                    {
                        ModelItem container = pendingContainers.Pop();
                        if (container == null || container.IsDisposed)
                        {
                            continue;
                        }

                        activeFrame = new ContainerFrame(container);
                    }

                    if (!AdvanceActiveFrame())
                    {
                        activeFrame.Dispose();
                        activeFrame = null;
                    }

                    if (stopwatch != null && (++itemsChecked & 15) == 0 && stopwatch.ElapsedMilliseconds >= timeBudgetMs)
                    {
                        break;
                    }
                }

                bool finished = activeFrame == null && pendingContainers.Count == 0;
                if (finished)
                {
                    if (properties.Count == 0)
                        LogManager.Warn(nameof(NavisSearchHelper), $"Property scan: no supported properties in {ElementCategoryName} or {LegacyElementCategoryName}.");
                    else
                        LogManager.Info(nameof(NavisSearchHelper), $"Property scan finished: properties={properties.Count}.");
                }

                return finished;
            }

            public ObservableCollection<DataProperty> BuildResult()
            {
                return new ObservableCollection<DataProperty>(properties.Values
                    .OrderBy(property => property.DisplayName, StringComparer.CurrentCulture)
                    .ThenBy(property => property.Name, StringComparer.CurrentCulture));
            }

            public void Dispose()
            {
                activeFrame?.Dispose();
                activeFrame = null;
                pendingContainers.Clear();
            }

            private bool AdvanceActiveFrame()
            {
                if (!activeFrame.Children.MoveNext())
                {
                    return false;
                }

                ModelItem child = activeFrame.Children.Current;
                if (child == null || child.IsDisposed)
                {
                    return true;
                }

                PropertyCategory category = FindElementCategory(child);
                if (category != null)
                {
                    activeFrame.MatchedInspected++;
                    string displayName = child.DisplayName ?? string.Empty;

                    if (activeFrame.MatchedSamples == 0)
                    {
                        CollectProperties(category);
                        activeFrame.FirstMatchedName = displayName;
                        activeFrame.MatchedSamples = 1;
                        activeFrame.SameNameMatches = 1;
                    }
                    else if (activeFrame.SeenNames == null
                        && string.Equals(displayName, activeFrame.FirstMatchedName, StringComparison.Ordinal))
                    {
                        if (activeFrame.SameNameMatches < MaxHomogeneousSamplesPerContainer)
                        {
                            CollectProperties(category);
                            activeFrame.SameNameMatches++;
                        }
                        else if (activeFrame.CanEarlyBreak)
                        {
                            // Homogeneous Revit Type container: sibling instances share the same schema.
                            return false;
                        }
                    }
                    else
                    {
                        if (activeFrame.SeenNames == null)
                        {
                            activeFrame.SeenNames = new HashSet<string>(StringComparer.Ordinal) { activeFrame.FirstMatchedName };
                        }

                        if (activeFrame.SeenNames.Add(displayName))
                        {
                            CollectProperties(category);
                            activeFrame.MatchedSamples++;
                        }
                    }

                    if (activeFrame.CanEarlyBreak
                        && (activeFrame.MatchedSamples >= MaxDistinctMatchedSamplesPerContainer
                            || activeFrame.MatchedInspected >= MaxMatchedInspectedPerContainer))
                    {
                        return false;
                    }

                    return true;
                }

                if (child.Children.First != null)
                {
                    pendingContainers.Push(child);
                }
                else if (activeFrame.CanEarlyBreak
                    && ++activeFrame.NonMatchingLeaves >= MaxNonMatchingLeavesPerContainer
                    && activeFrame.MatchedSamples == 0)
                {
                    // Skip large flat geometry-leaf containers that have no Revit element data.
                    return false;
                }

                return true;
            }

            private void CollectProperties(PropertyCategory category)
            {
                foreach (DataProperty property in category.Properties)
                {
                    string name = property.Name;
                    if (!properties.ContainsKey(name) && SupportsComparison(property.Value))
                    {
                        properties.Add(name, property);
                    }
                }
            }
        }


        public static PropertyScanSession CreatePropertyScan(Document document)
        {
            return new PropertyScanSession(document);
        }


        // An empty name is a row with no property picked: the search rejects it, so it must not keep the scan going.
        internal static bool HasProperties<T>(IReadOnlyDictionary<string, T> found, IEnumerable<string> names)
        {
            return names.All(name => string.IsNullOrEmpty(name) || found.ContainsKey(name));
        }


        // One search for all rows: conditions are ANDed, a row with OrWithPrevious starts a new OR group (see GroupRows
        // for the rows of one property, which are bracketed instead). The saved preset is resolved here so the Navisworks folder and the UI preset list share one name.
        public static (SearchPreset Saved, List<SearchPreset> Presets, bool PresetExisted, int MatchCount) SearchByConditions(Document document, IList<ConditionModel> conditions,
            Dictionary<string, DataProperty> propertiesByName)
        {
            if (conditions.Count == 0) throw new InvalidOperationException("Добавьте условие поиска.");
            using (var search = new Search())
            {
                search.PruneBelowMatch = false;
                search.Selection.SelectAll();
                var query = new ElementQuery();
                var (rows, firstProperty, description) = BuildRows(conditions, propertiesByName, query);
                query.Apply(search);
                string legacyName = description;
                Stopwatch findTime = Stopwatch.StartNew();
                using (ModelItemCollection results = search.FindAll(document, true))
                {
                    long findMs = findTime.ElapsedMilliseconds;
                    // The preset is written before the folder is applied: exclusions read from the XML, and a
                    // failed apply heals itself when the same conditions are searched again (the reuse keeps the name).
                    var reserved = ReservedNames(document).ToList();
                    var presets = SearchPreset.Load(reserved);
                    int previousCount = presets.Count;
                    var saved = SearchPreset.Save(presets, firstProperty, rows, reserved);
                    long presetMs = findTime.ElapsedMilliseconds - findMs;
                    if (results.Count > 0)
                    {
                        ApplySearchResults(document, saved.Name, results, legacyName);
                    }
                    LogManager.Info(nameof(NavisSearchHelper),
                        $"Property search: preset='{saved.Name}', rows={rows.Count}, matches={results.Count}, findMs={findMs}, presetMs={presetMs}, applyMs={findTime.ElapsedMilliseconds - findMs}.");
                    return (saved, presets, presets.Count == previousCount, results.Count);
                }
            }
        }


        // Validates the rows, queues them in the query and returns saved copies with the type bound.
        // `description` mirrors the legacy folder title: first property, comparison and value of every row.
        private static (List<ConditionModel> Rows, string FirstProperty, string Description) BuildRows(
            IList<ConditionModel> conditions, Dictionary<string, DataProperty> propertiesByName, ElementQuery query)
        {
            var rows = new List<ConditionModel>(conditions.Count);
            var terms = new List<(ConditionModel, VariantData)>(conditions.Count);
            var description = new StringBuilder();
            string firstProperty = null;
            foreach (var condition in conditions)
            {
                if (!TryReadValue(condition, propertiesByName, out var value, out var property, out var error))
                    throw new InvalidOperationException($"Строка {rows.Count + 1}: {error}");

                bool startsGroup = rows.Count > 0 && condition.OrWithPrevious;
                terms.Add((condition, value));
                if (rows.Count == 0) firstProperty = property.DisplayName;
                else description.Append(startsGroup ? " ИЛИ " : " И ");
                description.Append(property.DisplayName).Append(' ').Append(condition.SearchConditionComparison)
                    .Append(' ').Append(condition.ConditionValue);

                var saved = condition.Copy();
                saved.SavedValueType = property.DataType;
                rows.Add(saved);
            }

            query.AddRows(terms);
            return (rows, firstProperty, description.ToString());
        }


        // Isolated view: everything without a match is hidden, matches stay visible and selected. No preset is saved.
        public static int IsolateByConditions(Document document, IList<ConditionModel> conditions,
            Dictionary<string, DataProperty> propertiesByName)
        {
            if (conditions.Count == 0) throw new InvalidOperationException("Добавьте условие поиска.");
            using (var search = new Search())
            {
                search.PruneBelowMatch = false;
                search.Selection.SelectAll();
                var query = new ElementQuery();
                var (rows, _, _) = BuildRows(conditions, propertiesByName, query);
                query.Apply(search);
                using (ModelItemCollection results = search.FindAll(document, true))
                {
                    if (results.Count > 0)
                    {
                        ApplyIsolation(document, results);
                    }
                    LogManager.Info(nameof(NavisSearchHelper),
                        $"Isolate: rows={rows.Count}, matches={results.Count}.");
                    return results.Count;
                }
            }
        }


        // False with the reason (a fragment: callers add the row) when the row cannot be searched.
        private static bool TryReadValue(ConditionModel condition, Dictionary<string, DataProperty> propertiesByName,
            out VariantData value, out (string DisplayName, VariantDataType DataType) metadata, out string error)
        {
            value = null;
            metadata = default;
            error = null;
            if (!condition.IsValidCondition())
            {
                error = "заполните свойство, сравнение и значение.";
                return false;
            }

            if (!propertiesByName.TryGetValue(condition.SelectedDataPropertyName, out var property))
            {
                error = "свойство недоступно в текущем документе.";
                return false;
            }

            SearchConditionComparison comparison = condition.SearchConditionComparison;
            var sample = property.Value;
            if (!GetComparisons(sample).Contains(comparison))
            {
                error = "сравнение недоступно для этого свойства.";
                return false;
            }

            try
            {
                metadata = (property.DisplayName, sample.DataType);
                value = GetVariantData(metadata.DataType, condition.ConditionValue, CultureInfo.CurrentCulture);
            }
            catch (Exception ex) when (ex is FormatException || ex is OverflowException)
            {
                error = $"неверное значение для свойства «{property.DisplayName}».";
                return false;
            }

            return true;
        }

        // Repeat the complete expression per schema: (A AND B) OR (legacy A AND legacy B).
        // Alternating schemas per row would break the AND groups.
        private sealed class ElementQuery
        {
            // Any alternative is a match; the terms of one must all hold.
            private readonly List<List<(ConditionModel Row, VariantData Value)>> alternatives =
                new List<List<(ConditionModel, VariantData)>>();

            // One expression as its rows show it. Separate calls are alternatives: presets never share a bracket.
            public void AddRows(IList<(ConditionModel Row, VariantData Value)> rows)
            {
                foreach (var group in GroupRows(rows, term => term.Row.OrWithPrevious, term => term.Row.SelectedDataPropertyName,
                    term => term.Row.StartsImportedGroup))
                    AddClauses(group);
            }

            public void AddClauses(IEnumerable<List<(ConditionModel Row, VariantData Value)>> clauses)
            {
                alternatives.AddRange(Expand(clauses));
            }

            public void Apply(Search search, string requiredProperty = null)
            {
                Append(search, ElementCategoryName, requiredProperty);
                Append(search, LegacyElementCategoryName, requiredProperty);
            }

            private void Append(Search search, string category, string requiredProperty)
            {
                foreach (var terms in alternatives)
                {
                    var conditions = terms.Select(term =>
                    {
                        var condition = SearchCondition.HasPropertyByName(category, term.Row.SelectedDataPropertyName)
                            .CompareWith(term.Row.SearchConditionComparison, term.Value);
                        return term.Value.IsDisplayString ? condition.IgnoreStringValueCase() : condition;
                    }).ToList();
                    if (requiredProperty != null) conditions.Add(SearchCondition.HasPropertyByName(category, requiredProperty));

                    // Every alternative is its own OR group; the very first one needs no mark.
                    if (search.SearchConditions.Count > 0) conditions[0] = conditions[0].StartGroup();
                    foreach (var condition in conditions) search.SearchConditions.Add(condition);
                }
            }
        }

        internal static ModelItemCollection FindExclusions(Document document)
        {
            var timer = Stopwatch.StartNew();
            var presets = SearchPreset.Load(ReservedNames(document));
            if (presets.Count == 0)
            {
                LogManager.Info(nameof(NavisSearchHelper), "Exclusions: no saved presets.");
                return null;
            }

            using (var search = new Search())
            {
                search.Selection.SelectAll();
                // Hiding a parent hides its descendants as well.
                search.PruneBelowMatch = true;
                var query = new ElementQuery();
                int rowCount = 0;
                foreach (var (preset, rows) in SearchPreset.RowsPerPreset(presets, p => p.Rows))
                {
                    var culture = preset.CultureName == null ? CultureInfo.CurrentCulture : CultureInfo.GetCultureInfo(preset.CultureName);
                    var terms = new List<(ConditionModel, VariantData)>(rows.Count);
                    foreach (ConditionModel row in rows)
                    {
                        if (!row.IsValidCondition())
                            throw new InvalidOperationException($"Неполное условие в заготовке «{preset.Name}».");
                        terms.Add((row, GetVariantData(row.SavedValueType, row.ConditionValue, culture)));
                    }

                    rowCount += rows.Count;
                    query.AddRows(terms);
                }

                query.Apply(search);
                var matches = search.FindAll(document, false);
                // Preset names name the document sets the hiding is expected to match, so they go into the log.
                LogManager.Info(nameof(NavisSearchHelper),
                    $"Exclusions: presets={presets.Count} [{string.Join("; ", presets.Select(p => p.Name))}], rows={rowCount}, matches={matches.Count}, elapsedMs={timer.ElapsedMilliseconds}.");
                return matches;
            }
        }


        // The filled rows that narrow `target`, as clauses that must all hold (the rows of one clause are alternatives).
        internal static List<List<ConditionModel>> GetSuggestionFilters(IList<ConditionModel> conditions, ConditionModel target)
        {
            return NarrowingRows(conditions, target, row => row.OrWithPrevious, row => row.SelectedDataPropertyName,
                    row => row.StartsImportedGroup)
                .Select(clause => clause.Where(row => row.IsValidCondition()).ToList())
                .Where(clause => clause.Count > 0)
                .ToList();
        }


        // The clauses of `target`'s OR group: other groups are alternatives to it. Rows on the same property do not
        // narrow it: «Категория = Оборудование» would leave nothing else to pick.
        internal static IEnumerable<List<T>> NarrowingRows<T>(IList<T> rows, T target, Func<T, bool> orWithPrevious,
            Func<T, string> property, Func<T, bool> startsImportedGroup)
        {
            // A row removed while its values are still loading is in no group: nothing narrows it.
            return GroupRows(rows, orWithPrevious, property, startsImportedGroup)
                .Where(group => group.Any(clause => clause.Contains(target)))
                .SelectMany(group => group)
                .Where(clause => property(clause[0]) != property(target));
        }


        // OR groups of AND clauses of alternative rows. AND binds tighter than OR, except that neighbouring rows of one
        // property joined only by OR are one clause: «Категория A, or Категория B, and Имя» is (A or B) and Имя.
        // Rows of one property that mix AND and OR (two number ranges) keep the usual precedence, and so do the sets of
        // an imported file. Generic so tests run without the Navisworks assemblies.
        internal static List<List<List<T>>> GroupRows<T>(IList<T> rows, Func<T, bool> orWithPrevious, Func<T, string> property,
            Func<T, bool> startsImportedGroup)
        {
            var groups = new List<List<List<T>>>();
            for (int start = 0, end; start < rows.Count; start = end)
            {
                bool onlyOr = true;
                for (end = start + 1; end < rows.Count && property(rows[end]) == property(rows[start])
                    && !(orWithPrevious(rows[end]) && startsImportedGroup(rows[end])); end++)
                {
                    onlyOr &= orWithPrevious(rows[end]);
                }

                List<T> run = rows.Skip(start).Take(end - start).ToList();
                foreach (List<T> clause in onlyOr ? new[] { run } : run.Select(row => new List<T> { row }))
                {
                    if (groups.Count == 0 || orWithPrevious(clause[0])) groups.Add(new List<List<T>>());
                    groups[groups.Count - 1].Add(clause);
                }
            }

            return groups;
        }


        // Every way to take one alternative from each clause (Navisworks search has no brackets).
        internal static List<List<T>> Expand<T>(IEnumerable<List<T>> clauses)
        {
            var combinations = new List<List<T>> { new List<T>() };
            foreach (List<T> clause in clauses)
            {
                combinations = combinations.SelectMany(head => clause.Select(term => new List<T>(head) { term })).ToList();
            }

            return combinations;
        }


        // Property display names shared by several properties (the same Revit parameter in different parameter groups, for example).
        internal static HashSet<string> GetAmbiguousDisplayNames(IEnumerable<DataProperty> properties)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var ambiguous = new HashSet<string>(StringComparer.Ordinal);
            foreach (DataProperty property in properties)
            {
                string name = property.DisplayName;
                if (!seen.Add(name)) ambiguous.Add(name);
            }
            return ambiguous;
        }


        // Isolate: show everything, hide what is outside the matches and select them. Manual hiding is dropped on
        // purpose (a failure leaves everything shown): parts hidden earlier inside a match would otherwise stay hidden.
        private static void ApplyIsolation(Document document, ModelItemCollection results)
        {
            var roots = new List<ModelItem>();
            for (int i = document.Models.Count - 1; i >= 0; i--)
            {
                ModelItem root = document.Models[i].RootItem;
                if (root == null || root.IsDisposed)
                {
                    LogManager.Warn(nameof(NavisSearchHelper), $"Isolate: model #{i} has no usable root item.");
                    continue;
                }

                roots.Add(root);
            }

            List<ModelItem> hidden = PlanIsolation(
                roots,
                new HashSet<ModelItem>(results),
                item => item.Parent,
                branch => branch.Children.Where(child => child != null && !child.IsDisposed));

            List<ModelItem> previousSelection = document.CurrentSelection.SelectedItems.ToList();
            try
            {
                document.CurrentSelection.CopyFrom(results);
                document.Models.ResetAllHidden();
                if (hidden.Count > 0)
                {
                    document.Models.SetHidden(hidden, true);
                }
            }
            catch
            {
                document.CurrentSelection.CopyFrom(previousSelection);
                if (hidden.Count > 0)
                {
                    document.Models.SetHidden(hidden, false);
                }

                throw;
            }
        }


        // What to hide: the roots and the neighbours of the paths to the matches. Only those paths are opened: walking
        // match-free subtrees or a match's own geometry froze Navisworks on a federated model.
        // `parent` returns null at a root; each node above the matches is climbed once.
        internal static List<T> PlanIsolation<T>(IEnumerable<T> roots, HashSet<T> matches,
            Func<T, T> parent, Func<T, IEnumerable<T>> children)
        {
            // An ancestor of some match -> whether it is itself a match or lies under one.
            var ancestors = new Dictionary<T, bool>();
            var path = new List<T>();
            foreach (T match in matches)
            {
                bool inside = false;
                path.Clear();
                for (T node = parent(match); node != null; node = parent(node))
                {
                    if (ancestors.TryGetValue(node, out inside)) break;
                    path.Add(node);
                }

                for (int i = path.Count - 1; i >= 0; i--)
                {
                    inside = inside || matches.Contains(path[i]);
                    ancestors.Add(path[i], inside);
                }
            }

            // Nothing under a match is opened: the match is already shown whole.
            return roots.Concat(ancestors.Where(node => !node.Value).SelectMany(node => children(node.Key)))
                .Where(item => !matches.Contains(item) && !ancestors.ContainsKey(item))
                .ToList();
        }


        // Saves the matches as a selection set, selects them and hides them; undoes all of it if any step fails.
        // `legacyName` is the pre-short-name folder title: folders with it are stale duplicates to remove.
        private static void ApplySearchResults(Document document, string name, ModelItemCollection results, string legacyName)
        {
            var timer = Stopwatch.StartNew();
            long Lap()
            {
                long ms = timer.ElapsedMilliseconds;
                timer.Restart();
                return ms;
            }

            using (FolderItem folder = CreateSelectionSet(name, results))
            {
                long setsMs = Lap();
                List<ModelItem> previousSelection = document.CurrentSelection.SelectedItems.ToList();
                List<ModelItem> visibleMatches = results.Where(item => !item.IsHidden).ToList();
                long stateMs = Lap();
                try
                {
                    document.CurrentSelection.CopyFrom(results);
                    long selectMs = Lap();
                    if (visibleMatches.Count > 0)
                    {
                        document.Models.SetHidden(visibleMatches, true);
                    }
                    long hideMs = Lap();
                    SaveSearchFolder(document, folder, legacyName);
                    LogManager.Info(nameof(NavisSearchHelper),
                        $"Apply search: matches={results.Count}, hidden={visibleMatches.Count}, sets={folder.Children.Count}, setsMs={setsMs}, stateMs={stateMs}, selectMs={selectMs}, hideMs={hideMs}, folderMs={Lap()}.");
                }
                catch
                {
                    document.CurrentSelection.CopyFrom(previousSelection);
                    if (visibleMatches.Count > 0)
                    {
                        document.Models.SetHidden(visibleMatches, false);
                    }

                    throw;
                }
            }
        }


        private static void SaveSearchFolder(Document document, FolderItem folder, string legacyName)
        {
            var sets = document.SelectionSets;
            var items = sets.Value;
            var matches = new List<int>();
            var stale = new List<int>();
            for (int i = 0; i < items.Count; i++)
            {
                // Search results contain only static sets, one per model.
                if (items[i] is FolderItem existing && existing.Children.Count > 0
                    && existing.Children.All(child => child is SelectionSet set && !set.HasSearch))
                {
                    if (existing.DisplayName == folder.DisplayName) matches.Add(i);
                    else if (existing.DisplayName == legacyName) stale.Add(i);
                }
            }

            if (matches.Count == 0 && stale.Count == 0)
            {
                sets.AddCopy(folder);
                return;
            }

            // Remove older duplicates from the end so the first folder keeps its position.
            var doomed = new List<int>(stale);
            if (matches.Count > 0) doomed.AddRange(matches.Skip(1));
            doomed.Sort((a, b) => b.CompareTo(a));
            var removed = new Stack<(int Index, SavedItem Copy)>();
            try
            {
                foreach (int index in doomed)
                {
                    var copy = sets.Value[index].CreateCopy();
                    try
                    {
                        int count = sets.Value.Count;
                        sets.RemoveAt(index);
                        if (sets.Value.Count == count)
                            throw new InvalidOperationException($"Не удалось удалить дубликат «{folder.DisplayName}».");
                    }
                    catch
                    {
                        copy.Dispose();
                        throw;
                    }
                    removed.Push((index, copy));
                }
                if (matches.Count > 0)
                {
                    // Removals below the first match shift it: compensate before replacing.
                    int target = matches[0] - doomed.Count(index => index < matches[0]);
                    sets.ReplaceWithCopy(target, folder);
                }
                else sets.AddCopy(folder);
            }
            catch
            {
                foreach (var item in removed)
                    sets.InsertCopy(item.Index, item.Copy);
                throw;
            }
            finally
            {
                foreach (var item in removed)
                    item.Copy.Dispose();
            }
        }

        // Document names a new preset must avoid: SaveSearchFolder replaces same-named folders and must never touch a foreign one.
        internal static IEnumerable<string> ReservedNames(Document document)
        {
            if (document == null) yield break;
            foreach (SavedItem item in document.SelectionSets.Value)
            {
                yield return item.DisplayName;
            }
        }

        // Only text, integer and boolean properties get value suggestions: exact doubles and dates are not worth picking from a list.
        internal static bool SupportsSuggestions(DataProperty property)
        {
            return ToSuggestion(property?.Value) != null;
        }


        // Distinct values of one property across the model, for the value box suggestions.
        // Time-sliced like PropertyScanSession: Step(budgetMs) runs on the dispatcher so the UI stays responsive.
        internal sealed class ValueScanSession : IDisposable
        {
            public string PropertyName { get; }
            private readonly int maxValues;
            private readonly HashSet<string> values = new HashSet<string>(StringComparer.Ordinal);
            private readonly Search search;
            private readonly IEnumerator<ModelItem> items;
            // Runs inside Step only, so a parked scan is not counted.
            private readonly Stopwatch scanTime = new Stopwatch();
#if DEBUG
            private readonly Stopwatch totalTime = Stopwatch.StartNew();
#endif

            // `filters` are the clauses from GetSuggestionFilters: only items that pass them are scanned. Rows that cannot be built are skipped.
            public ValueScanSession(Document document, DataProperty property, int maxValues,
                IEnumerable<List<ConditionModel>> filters, Dictionary<string, DataProperty> propertiesByName)
            {
                PropertyName = property.Name;
                // A boolean has two values at most: stop as soon as both are seen.
                this.maxValues = property.Value.IsBoolean ? 2 : maxValues;
                search = new Search { PruneBelowMatch = false };
                try
                {
                    search.Selection.SelectAll();
                    var query = new ElementQuery();
                    var clauses = new List<List<(ConditionModel, VariantData)>>();
                    foreach (List<ConditionModel> filter in filters)
                    {
                        // A half-typed row does not narrow the suggestions.
                        var terms = new List<(ConditionModel, VariantData)>();
                        foreach (ConditionModel row in filter)
                        {
                            if (TryReadValue(row, propertiesByName, out var value, out _, out _)) terms.Add((row, value));
                        }

                        if (terms.Count > 0) clauses.Add(terms);
                    }

                    query.AddClauses(clauses);
                    query.Apply(search, PropertyName);
                    items = search.FindIncremental(document, false).GetEnumerator();
                }
                catch
                {
                    search.Dispose();
                    throw;
                }
            }

            // True when the scan is over (all items seen or the value cap reached).
            public bool Step(int timeBudgetMs)
            {
                long startMs = scanTime.ElapsedMilliseconds;
                scanTime.Start();
                bool finished = true;
                int itemsChecked = 0;
                while (items.MoveNext())
                {
                    // Each of these is a new native wrapper with a finalizer: free them now, not on the finalizer thread.
                    using (ModelItem item = items.Current)
                    using (var categories = item.PropertyCategories)
                    using (DataProperty property = categories.FindPropertyByName(ElementCategoryName, PropertyName)
                        ?? categories.FindPropertyByName(LegacyElementCategoryName, PropertyName))
                    using (VariantData value = property?.Value)
                    {
                        string text = ToSuggestion(value);
                        if (!string.IsNullOrEmpty(text) && values.Add(text) && values.Count >= maxValues)
                        {
                            break;
                        }
                    }

                    if ((++itemsChecked & 15) == 0 && scanTime.ElapsedMilliseconds - startMs >= timeBudgetMs)
                    {
                        finished = false;
                        break;
                    }
                }

                scanTime.Stop();
                return finished;
            }

            // Distinct values collected so far.
            public int Count => values.Count;

            public List<string> Snapshot() => values.OrderBy(value => value, StringComparer.CurrentCulture).ToList();

            public List<string> BuildResult()
            {
#if DEBUG
                LogManager.Debug(nameof(NavisSearchHelper),
                    $"Property values '{PropertyName}': distinct={values.Count}, capped={values.Count >= maxValues}, scanMs={scanTime.ElapsedMilliseconds}, elapsedMs={totalTime.ElapsedMilliseconds}.");
#endif
                return Snapshot();
            }

            public void Dispose()
            {
                items.Dispose();
                search.Dispose();
            }
        }


        // Text as the value box expects it (bool.Parse / int.Parse / DisplayString), or null when the type has no suggestions.
        private static string ToSuggestion(VariantData value)
        {
            if (value == null)
            {
                return null;
            }

            if (value.IsDisplayString)
            {
                return value.ToDisplayString();
            }

            if (value.IsInt32)
            {
                return value.ToInt32().ToString(CultureInfo.CurrentCulture);
            }

            return value.IsBoolean ? value.ToBoolean().ToString() : null;
        }


        // Whether to rebuild the open list from a scan that is still running. `found` values are collected by now,
        // `published` of them are in the list (0 before the first time), `msSinceLastPublish` counts from the scan start at first.
        internal static bool ShouldPublishPartial(int found, int published, long msSinceLastPublish)
        {
            // The first values at once, then at most twice a second: each update sorts everything found so far.
            return found > published && (published == 0 || msSinceLastPublish >= 500);
        }


        // Turns `shown` into `next` by inserting and removing: a new list would drop the highlight and reset the scroll.
        internal static void MergeSuggestions(IList<string> shown, IReadOnlyList<string> next)
        {
            for (int i = 0; i < next.Count; i++)
            {
                if (i >= shown.Count || shown[i] != next[i]) shown.Insert(i, next[i]);
            }

            while (shown.Count > next.Count) shown.RemoveAt(shown.Count - 1);
        }


        // Keep the model's sort order within each match group.
        internal static List<string> FilterSuggestions(IReadOnlyList<string> all, string typed, int maxCount)
        {
            if (maxCount <= 0) return new List<string>();
            string query = typed?.Trim();
            if (string.IsNullOrEmpty(query))
            {
                return all.Take(maxCount).ToList();
            }

            var exact = new List<string>();
            var prefixes = new List<string>();
            var contains = new List<string>();
            foreach (string value in all)
            {
                int index = value.IndexOf(query, StringComparison.CurrentCultureIgnoreCase);
                if (index < 0) continue;
                var group = index > 0 ? contains : value.Length == query.Length ? exact : prefixes;
                if (group.Count < maxCount) group.Add(value);
                if (exact.Count == maxCount) break;
            }
            return exact.Concat(prefixes).Concat(contains).Take(maxCount).ToList();
        }


        private static FolderItem CreateSelectionSet(string displayName, ModelItemCollection searchResults)
        {
            FolderItem folder = new FolderItem { DisplayName = displayName };
            // Only a model's own node has a Model, so an element is grouped by the nearest such node above it.
            foreach (var group in GroupByNearest(searchResults, item => item.Parent, node => node.HasModel))
            {
                using (ModelItemCollection collection = new ModelItemCollection())
                {
                    collection.AddRange(group.Distinct());
                    folder.Children.Add(new SelectionSet(collection)
                    {
                        DisplayName = group.Key.DisplayName ?? "Элементы"
                    });
                }
            }

            return folder;
        }

        // Groups items by the nearest node at or above each that passes `isTop` (the item itself when none does).
        // `parent` returns null at a root. Each ancestor is asked once: every step up is a call into Navisworks.
        internal static IEnumerable<IGrouping<T, T>> GroupByNearest<T>(IEnumerable<T> items, Func<T, T> parent, Func<T, bool> isTop)
            where T : class
        {
            var tops = new Dictionary<T, T>();
            T TopOf(T node)
            {
                if (node == null) return null;
                if (tops.TryGetValue(node, out T top)) return top;
                top = isTop(node) ? node : TopOf(parent(node));
                tops.Add(node, top);
                return top;
            }

            return items.GroupBy(item => TopOf(item) ?? item);
        }


        private static VariantData GetVariantData(VariantDataType dataType, string value, CultureInfo culture)
        {
            switch (dataType)
            {
                case VariantDataType.Boolean:
                    return VariantData.FromBoolean(bool.Parse(value));
                case VariantDataType.Int32:
                    return VariantData.FromInt32(int.Parse(value, culture));
                case VariantDataType.DisplayString:
                    return VariantData.FromDisplayString(value);
                case VariantDataType.DateTime:
                    return VariantData.FromDateTime(DateTime.Parse(value, culture));
                case VariantDataType.Double:
                    return VariantData.FromDouble(ParseNumber(value, culture));
                case VariantDataType.DoubleLength:
                    return VariantData.FromDoubleLength(ParseNumber(value, culture));
                case VariantDataType.DoubleAngle:
                    return VariantData.FromDoubleAngle(ParseNumber(value, culture));
                case VariantDataType.DoubleArea:
                    return VariantData.FromDoubleArea(ParseNumber(value, culture));
                case VariantDataType.DoubleVolume:
                    return VariantData.FromDoubleVolume(ParseNumber(value, culture));
                default:
                    throw new FormatException("Неподдерживаемый тип свойства.");
            }
        }


        private static double ParseNumber(string value, CultureInfo culture)
        {
            double number = double.Parse(value, NumberStyles.Float, culture);
            if (double.IsNaN(number) || double.IsInfinity(number))
            {
                throw new FormatException("Требуется конечное число.");
            }

            return number;
        }


        private static bool SupportsComparison(VariantData value)
        {
            return value != null
                && (value.IsBoolean || value.IsDisplayString || value.IsAnyDouble || value.IsInt32 || value.IsDateTime);
        }

        public static List<SearchConditionComparison> GetComparisons(VariantData variantData)
        {
            if (variantData.IsBoolean)
            {
                return new List<SearchConditionComparison>
                {
                    SearchConditionComparison.Equal,
                    SearchConditionComparison.NotEqual
                };
            }

            if (variantData.IsDisplayString)
            {
                return new List<SearchConditionComparison>
                {
                    SearchConditionComparison.Equal,
                    SearchConditionComparison.NotEqual,
                    SearchConditionComparison.DisplayStringContains,
                    SearchConditionComparison.DisplayStringWildcard
                };
            }

            if (variantData.IsAnyDouble || variantData.IsInt32)
            {
                return new List<SearchConditionComparison>
                {
                    SearchConditionComparison.Equal,
                    SearchConditionComparison.NotEqual,
                    SearchConditionComparison.NumericLessThan,
                    SearchConditionComparison.NumericLessThanOrEqual,
                    SearchConditionComparison.NumericGreaterThanOrEqual,
                    SearchConditionComparison.NumericGreaterThan
                };
            }

            if (variantData.IsDateTime)
            {
                return new List<SearchConditionComparison>
                {
                    SearchConditionComparison.Equal,
                    SearchConditionComparison.NotEqual,
                    SearchConditionComparison.DateTimeWithinDay,
                    SearchConditionComparison.DateTimeWithinWeek
                };
            }

            return new List<SearchConditionComparison>();
        }
    }
}
