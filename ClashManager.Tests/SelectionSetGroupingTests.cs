using ClashManager.Helpers;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace ClashManager.Tests
{
    public class SelectionSetGroupingTests
    {
        // model -> level -> a, b; nested model under level -> c; d has no model above it.
        private static readonly Dictionary<string, string> Parents = new Dictionary<string, string>
        {
            ["level"] = "model", ["a"] = "level", ["b"] = "level", ["nested"] = "level", ["c"] = "nested", ["d"] = "layer"
        };

        [Fact]
        public void GroupsByTheNearestModelAndAsksEachAncestorOnce()
        {
            var climbed = new List<string>();

            var groups = NavisSearchHelper.GroupByNearest(
                    new[] { "a", "c", "b", "d", "model" },
                    node => { climbed.Add(node); return Parents.TryGetValue(node, out string parent) ? parent : null; },
                    node => node == "model" || node == "nested")
                .Select(group => group.Key + ": " + string.Join(" ", group))
                .ToList();

            Assert.Equal(new[] { "model: a b model", "nested: c", "d: d" }, groups);
            Assert.Equal(new[] { "a", "level", "c", "b", "d", "layer" }, climbed);
        }
    }
}
