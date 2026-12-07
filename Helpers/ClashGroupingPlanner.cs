using System;
using System.Collections.Generic;
using System.Globalization;

namespace ClashManager.Helpers
{
    // What a result is grouped by: the identity of its bucket, the text its group is named after and its place in the list.
    internal sealed class ClashGroupingKey
    {
        private ClashGroupingKey(string id, string label, string sortKey, bool keepSeparate)
        {
            Id = id;
            Label = label;
            SortKey = sortKey;
            KeepSeparate = keepSeparate;
        }


        // Results with the same Id share a group.
        public string Id { get; }
        public string Label { get; }
        // Compared as text before the label is; the buckets come by it.
        public string SortKey { get; }
        // Spatial parts keep their own label and never contribute to a group of otherwise unrelated singletons.
        public bool KeepSeparate { get; }


        public static ClashGroupingKey Create(string id, string label, string sortKey, bool keepSeparate = false)
        {
            return new ClashGroupingKey(id ?? string.Empty, label ?? string.Empty, sortKey ?? string.Empty, keepSeparate);
        }


        // Bucket of the results the mode cannot classify. It closes the list whatever the other keys are.
        public static ClashGroupingKey Unclassified(string label)
        {
            return new ClashGroupingKey("\0unclassified", label, "\uffff", false);
        }
    }


    // One group of results: the name it shows and the results it holds.
    internal sealed class ClashGroupingBucket<T>
    {
        public ClashGroupingBucket(string label, List<T> items, bool keepSeparate = false)
        {
            Label = label;
            Items = items;
            KeepSeparate = keepSeparate;
        }


        public string Label { get; }
        public List<T> Items { get; }
        public bool KeepSeparate { get; }
    }


    // The keys of one grouping mode: the key of every result and the name of the bucket for the results without one.
    internal sealed class ClashGroupingKeySource<T>
    {
        public ClashGroupingKeySource(Func<T, ClashGroupingKey> keyOf, string unclassifiedLabel)
        {
            KeyOf = keyOf;
            UnclassifiedLabel = unclassifiedLabel;
        }


        // A null key means the result cannot be classified by this mode.
        public Func<T, ClashGroupingKey> KeyOf { get; }
        // A null label leaves items without a key in separate buckets.
        public string UnclassifiedLabel { get; }
    }


    // The groups of one clash test.
    internal sealed class ClashGroupingPlan<T>
    {
        public ClashGroupingPlan(List<ClashGroupingBucket<T>> groups, List<T> looseItems)
        {
            Groups = groups;
            LooseItems = looseItems;
        }


        // In list order, each with a name of its own and at least two results.
        public List<ClashGroupingBucket<T>> Groups { get; }
        // Results that stay outside the groups.
        public List<T> LooseItems { get; }
    }


    // Decides which groups the results of a clash test get.
    // Pure: the results are read only through the key functions of the key sources.
    internal static class ClashGroupingPlanner
    {
        // Puts every item into the bucket of its key. Without a key and a fallback label, an item stays alone.
        // The buckets come by sort key, then by name, each with a name of its own: the second use of a name
        // gets " (2)", the third " (3)"...
        public static List<ClashGroupingBucket<T>> Bucket<T>(IEnumerable<T> items, Func<T, ClashGroupingKey> keyOf, string unclassifiedLabel)
        {
            List<ClashGroupingKey> keys = new List<ClashGroupingKey>();
            List<List<T>> members = new List<List<T>>();
            Dictionary<string, int> bucketByKey = new Dictionary<string, int>(StringComparer.Ordinal);
            List<T> separateItems = new List<T>();

            foreach (T item in items)
            {
                ClashGroupingKey key = keyOf(item);
                if (key == null && unclassifiedLabel == null)
                {
                    separateItems.Add(item);
                    continue;
                }

                key = key ?? ClashGroupingKey.Unclassified(unclassifiedLabel);
                int index;
                if (!bucketByKey.TryGetValue(key.Id, out index))
                {
                    index = keys.Count;
                    bucketByKey.Add(key.Id, index);
                    keys.Add(key);
                    members.Add(new List<T>());
                }

                members[index].Add(item);
            }

            int[] order = new int[keys.Count];
            for (int i = 0; i < order.Length; i++)
            {
                order[i] = i;
            }

            Array.Sort(order, (left, right) => Compare(keys[left], keys[right]));

            List<ClashGroupingBucket<T>> buckets = new List<ClashGroupingBucket<T>>(keys.Count + separateItems.Count);
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            foreach (int index in order)
            {
                ClashGroupingKey key = keys[index];
                buckets.Add(new ClashGroupingBucket<T>(UniqueName(key.Label, names), members[index], key.KeepSeparate));
            }

            foreach (T item in separateItems)
            {
                buckets.Add(new ClashGroupingBucket<T>(string.Empty, new List<T> { item }));
            }

            return buckets;
        }


        // Groups the items by the first mode and, inside every group, by the second one.
        // A null first key source leaves every item outside the groups.
        public static ClashGroupingPlan<T> Plan<T>(IEnumerable<T> items, ClashGroupingKeySource<T> first, ClashGroupingKeySource<T> second)
        {
            List<ClashGroupingBucket<T>> groups = new List<ClashGroupingBucket<T>>();
            List<T> looseItems = new List<T>();
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);

            if (first == null)
            {
                looseItems.AddRange(items);
            }
            else
            {
                foreach (ClashGroupingBucket<T> bucket in Bucket(items, first.KeyOf, first.UnclassifiedLabel))
                {
                    PlanBucket(bucket, second, groups, looseItems, names);
                }
            }

            return new ClashGroupingPlan<T>(groups, looseItems);
        }


        // Clash Detective keeps one level of groups, so the second mode goes into the group name: "01 Этаж_A-1".
        // Ordinary parts can fall back to the first mode's name. Spatial parts keep their label, or stay loose
        // if they contain just one result.
        private static void PlanBucket<T>(
            ClashGroupingBucket<T> bucket,
            ClashGroupingKeySource<T> second,
            List<ClashGroupingBucket<T>> groups,
            List<T> looseItems,
            HashSet<string> names)
        {
            List<ClashGroupingBucket<T>> parts = second == null ? null : Bucket(bucket.Items, second.KeyOf, second.UnclassifiedLabel);
            List<ClashGroupingBucket<T>> kept = new List<ClashGroupingBucket<T>>();
            List<T> alone = new List<T>();
            if (parts != null)
            {
                foreach (ClashGroupingBucket<T> part in parts)
                {
                    if (part.Items.Count == 1 && !part.KeepSeparate)
                    {
                        alone.Add(part.Items[0]);
                    }
                    else
                    {
                        kept.Add(part);
                    }
                }
            }

            if (kept.Count == 0 || (parts.Count == 1 && !parts[0].KeepSeparate))
            {
                AddGroup(bucket.Label, bucket.Items, groups, looseItems, names);
                return;
            }

            foreach (ClashGroupingBucket<T> part in kept)
            {
                AddGroup(bucket.Label + ClashGroupingRules.LevelSeparator + part.Label, part.Items, groups, looseItems, names);
            }

            if (alone.Count > 0)
            {
                AddGroup(bucket.Label, alone, groups, looseItems, names);
            }
        }


        // A group needs at least two results: a single one stays outside the groups.
        private static void AddGroup<T>(string label, List<T> items, List<ClashGroupingBucket<T>> groups, List<T> looseItems, HashSet<string> names)
        {
            if (items.Count < 2)
            {
                looseItems.AddRange(items);
            }
            else
            {
                groups.Add(new ClashGroupingBucket<T>(UniqueName(label, names), items));
            }
        }


        private static string UniqueName(string label, HashSet<string> names)
        {
            string name = label;
            for (int use = 2; !names.Add(name); use++)
            {
                name = label + " (" + use.ToString(CultureInfo.InvariantCulture) + ")";
            }

            return name;
        }


        // By sort key, then by name.
        private static int Compare(ClashGroupingKey left, ClashGroupingKey right)
        {
            int result = string.CompareOrdinal(left.SortKey, right.SortKey);
            if (result != 0)
            {
                return result;
            }

            result = string.Compare(left.Label, right.Label, StringComparison.OrdinalIgnoreCase);
            return result != 0 ? result : string.CompareOrdinal(left.Label, right.Label);
        }
    }
}
