using ClashManager.Helpers;
using System.Collections.Generic;
using Xunit;

namespace ClashManager.Tests
{
    public class PropertyScanStopTests
    {
        private static readonly Dictionary<string, int> Found = new Dictionary<string, int> { ["category"] = 1, ["name"] = 2 };

        [Fact]
        public void StopsOnceEveryRowPropertyIsFound()
        {
            Assert.True(NavisSearchHelper.HasProperties(Found, new[] { "category", "name" }));
            Assert.False(NavisSearchHelper.HasProperties(Found, new[] { "category", "level" }));
        }

        [Fact]
        public void ARowWithoutAPropertyDoesNotForceAFullScan()
        {
            Assert.True(NavisSearchHelper.HasProperties(Found, new[] { "name", null, "" }));
        }
    }
}
