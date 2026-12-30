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
                private readonly ModelItem container;
                private readonly IEnumerator<ModelItem> children;
                private ModelItem next;
                public bool CanEarlyBreak { get; }
                public int MatchedSamples;
                public int MatchedInspected;
                public int SameNameMatches;
                public int NonMatchingLeaves;
                public string FirstMatchedName;
                public HashSet<string> SeenNames;

                public ContainerFrame(ModelItem container)
                {
                    this.container = container;
                    CanEarlyBreak = !container.HasModel && !container.IsLayer;
                    children = container.Children.GetEnumerator();
                    if (children.MoveNext())
                    {
                        next = children.Current;
                    }
                }


                // Navisworks needs the current item alive to find its sibling. Advance before handing it off.
                public ModelItem TakeNext()
                {
                    ModelItem item = next;
                    if (item != null)
                    {
                        next = children.MoveNext() ? children.Current : null;
                    }

                    return item;
                }


                public void Dispose()
                {
                    children.Dispose();
                    next?.Dispose();
                    container.Dispose();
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

                try
                {
                    for (int i = document.Models.Count - 1; i >= 0; i--)
                    {
                        using (Model model = document.Models[i])
                        {
                            VisitRoot(model.RootItem, i);
                        }
                    }
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }


            // Supported properties collected so far: all of them only after Step returns true.
            public Dictionary<string, DataProperty> Found => properties;

            // With `required`, also stops once those properties are collected; the next call resumes the scan.
            public bool Step(int timeBudgetMs, IReadOnlyCollection<string> required = null)
            {
                Stopwatch stopwatch = Stopwatch.StartNew();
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

                        try
                        {
                            activeFrame = new ContainerFrame(container);
                        }
                        catch
                        {
                            container.Dispose();
                            throw;
                        }
                    }

                    ModelItem child = activeFrame.TakeNext();
                    if (child == null || !VisitChild(child))
                    {
                        activeFrame.Dispose();
                        activeFrame = null;
                    }

                    if ((++itemsChecked & 15) == 0 && stopwatch.ElapsedMilliseconds >= timeBudgetMs)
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
                // Transfer the retained properties to the panel before disposing the session.
                var result = new ObservableCollection<DataProperty>(properties.Values
                    .OrderBy(property => property.DisplayName, StringComparer.CurrentCulture)
                    .ThenBy(property => property.Name, StringComparer.CurrentCulture));
                properties.Clear();
                return result;
            }


            public void Dispose()
            {
                activeFrame?.Dispose();
                activeFrame = null;
                while (pendingContainers.Count > 0)
                {
                    pendingContainers.Pop().Dispose();
                }

                foreach (DataProperty property in properties.Values)
                {
                    property.Dispose();
                }

                properties.Clear();
            }


            // A model root is always read: its category, or else its children.
            private void VisitRoot(ModelItem item, int modelIndex)
            {
                if (item == null || item.IsDisposed)
                {
                    LogManager.Warn(nameof(NavisSearchHelper), $"Property scan: model #{modelIndex} has no usable root item.");
                    return;
                }

                bool queued = false;
                try
                {
                    using (var categories = item.PropertyCategories)
                    using (PropertyCategory category = FindElementCategory(categories))
                    {
                        if (category != null)
                        {
                            CollectProperties(category);
                            return;
                        }
                    }

                    queued = TryQueueContainer(item);
                    if (!queued)
                    {
                        LogManager.Warn(nameof(NavisSearchHelper), $"Property scan: model #{modelIndex} '{item.DisplayName}' has no category and no children.");
                    }
                }
                finally
                {
                    if (!queued)
                    {
                        item.Dispose();
                    }
                }
            }


            // False when the rest of the container is not worth reading.
            private bool VisitChild(ModelItem item)
            {
                if (item == null || item.IsDisposed)
                {
                    return true;
                }

                bool queued = false;
                try
                {
                    using (var categories = item.PropertyCategories)
                    using (PropertyCategory category = FindElementCategory(categories))
                    {
                        if (category != null)
                        {
                            return SampleCategory(category, item.DisplayName ?? string.Empty);
                        }
                    }

                    queued = TryQueueContainer(item);

                    // Skip large flat geometry-leaf containers that have no Revit element data.
                    return queued
                        || !activeFrame.CanEarlyBreak
                        || ++activeFrame.NonMatchingLeaves < MaxNonMatchingLeavesPerContainer
                        || activeFrame.MatchedSamples != 0;
                }
                finally
                {
                    if (!queued)
                    {
                        item.Dispose();
                    }
                }
            }


            // Only a queued container outlives its visit. The frame owns it until its enumeration ends.
            private bool TryQueueContainer(ModelItem item)
            {
                using (ModelItem first = item.Children.First)
                {
                    if (first == null)
                    {
                        return false;
                    }

                    pendingContainers.Push(item);
                    return true;
                }
            }


            // Preserve the sampling limits for homogeneous and mixed containers.
            private bool SampleCategory(PropertyCategory category, string displayName)
            {
                activeFrame.MatchedInspected++;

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

                return !activeFrame.CanEarlyBreak
                    || (activeFrame.MatchedSamples < MaxDistinctMatchedSamplesPerContainer
                        && activeFrame.MatchedInspected < MaxMatchedInspectedPerContainer);
            }


            // Retain only the first supported property for each internal name.
            private void CollectProperties(PropertyCategory category)
            {
                using (var collection = category.Properties)
                {
                    foreach (DataProperty property in collection)
                    {
                        using (property)
                        {
                            string name = property.Name;
                            if (properties.ContainsKey(name))
                            {
                                continue;
                            }

                            using (VariantData value = property.Value)
                            {
                                if (SupportsComparison(value))
                                {
                                    // A property from the collection borrows its native parent. Keep an independent copy.
                                    properties.Add(name, new DataProperty(name, property.DisplayName, value));
                                }
                            }
                        }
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
