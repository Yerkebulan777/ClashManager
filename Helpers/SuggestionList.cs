using System;
using System.Collections.Generic;
using System.Linq;


namespace ClashManager.Helpers
{
    // What the value box list shows while its values are being collected and typed over.
    internal static class SuggestionList
    {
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
    }
}
