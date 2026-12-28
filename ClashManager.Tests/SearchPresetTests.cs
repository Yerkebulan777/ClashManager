using ClashManager.Models;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace ClashManager.Tests
{
    public class SearchPresetTests
    {
        [Fact]
        public void CombiningPresetsPreservesAndOrAndStartsEachFollowingPresetWithOr()
        {
            var first = new List<bool> { true, false, true };
            var second = new List<bool> { false, false };
            var rows = SearchPreset.Combine(new[] { first, second }, p => p, or => or);

            Assert.Same(second, rows.ElementAt(3).Preset);
            Assert.Equal(new[] { false, false, true, true, false }, rows.Select(r => r.StartGroup));
        }

        [Fact]
        public void EmptyPresetCannotBecomeAnUnfilteredSearch()
        {
            Assert.Throws<InvalidDataException>(() =>
                SearchPreset.Combine(new[] { new List<bool>() }, p => p, or => or).ToList());
        }
    }
}
