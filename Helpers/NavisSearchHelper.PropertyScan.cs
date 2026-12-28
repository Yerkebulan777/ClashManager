using Autodesk.Navisworks.Api;
using ClashManager.Logging;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;


namespace ClashManager.Helpers
{
    internal static partial class NavisSearchHelper
    {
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
    }
}
