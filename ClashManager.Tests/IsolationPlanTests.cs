using ClashManager.Helpers;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace ClashManager.Tests
{
    public class IsolationPlanTests
    {
        private static readonly Dictionary<string, string[]> Tree = new Dictionary<string, string[]>
        {
            ["model"] = new[] { "floor1", "floor2" },
            ["floor1"] = new[] { "duct", "wall" },
            ["duct"] = new[] { "ductGeometry", "ductLining" },
            ["ductGeometry"] = new[] { "ductMesh" },
            ["floor2"] = new[] { "slab" },
        };

        private static (List<string> Hide, List<string> Opened, List<string> Climbed) Plan(params string[] matches)
        {
            var opened = new List<string>();
            var climbed = new List<string>();
            var hide = NavisSearchHelper.PlanIsolation(
                new[] { "model", "otherModel" },
                new HashSet<string>(matches),
                node =>
                {
                    climbed.Add(node);
                    return Tree.FirstOrDefault(pair => pair.Value.Contains(node)).Key;
                },
                node =>
                {
                    opened.Add(node);
                    return Tree[node];
                });
            return (hide, opened, climbed);
        }

        private static IEnumerable<string> Sorted(IEnumerable<string> nodes) => nodes.OrderBy(n => n, System.StringComparer.Ordinal);

        [Fact]
        public void HidesOnlyTheNeighboursOfMatchPaths()
        {
            var plan = Plan("duct");

            Assert.Equal(new[] { "floor2", "otherModel", "wall" }, Sorted(plan.Hide));
            // Neither the match's geometry nor the match-free floor is walked.
            Assert.Equal(new[] { "floor1", "model" }, Sorted(plan.Opened));
        }

        [Fact]
        public void SharedAncestorsAreClimbedOnce()
        {
            var plan = Plan("duct", "wall", "slab");

            Assert.Equal(new[] { "otherModel" }, plan.Hide);
            Assert.Equal(new[] { "duct", "floor1", "floor2", "model", "slab", "wall" }, Sorted(plan.Climbed));
        }

        [Theory]
        [InlineData("duct", "ductMesh")]
        [InlineData("ductMesh", "duct")]
        public void AMatchInsideAMatchKeepsTheWholeOuterElement(string first, string second)
        {
            var plan = Plan(first, second);

            Assert.Equal(new[] { "floor2", "otherModel", "wall" }, Sorted(plan.Hide));
            Assert.Equal(new[] { "floor1", "model" }, Sorted(plan.Opened));
        }
    }
}
