using ClashManager.Helpers;
using System;
using System.Collections.Generic;
using Xunit;

namespace ClashManager.Tests
{
    public class ClashVisibilityTests
    {
        [Theory]
        [InlineData(0, 0, "run")]
        [InlineData(3, 0, "reset,run,restore")]
        [InlineData(0, 2, "hide,run,restore")]
        [InlineData(3, 2, "reset,hide,run,restore")]
        public void RunWithTemporaryVisibility_CountsFollowExpectedOrder(int hiddenBefore, int exclusions, string expectedOrder)
        {
            var steps = new List<string>();

            int result = ClashDetectHelpers.RunWithTemporaryVisibility(
                hiddenBefore,
                exclusions,
                () => steps.Add("reset"),
                () => steps.Add("hide"),
                () => steps.Add("restore"),
                () =>
                {
                    steps.Add("run");
                    return 42;
                });

            Assert.Equal(42, result);
            Assert.Equal(expectedOrder, string.Join(",", steps));
        }


        [Fact]
        public void RunWithTemporaryVisibility_RunThrows_RestoresVisibility()
        {
            var steps = new List<string>();

            Assert.Throws<InvalidOperationException>(() =>
                ClashDetectHelpers.RunWithTemporaryVisibility<int>(
                    hiddenBeforeCount: 4,
                    exclusionCount: 2,
                    resetAllHidden: () => steps.Add("reset"),
                    hideExclusions: () => steps.Add("hide"),
                    restoreVisibility: () => steps.Add("restore"),
                    run: () =>
                    {
                        steps.Add("run");
                        throw new InvalidOperationException("boom");
                    }));

            Assert.Equal(new[] { "reset", "hide", "run", "restore" }, steps);
        }


        [Fact]
        public void RunWithTemporaryVisibility_HideExclusionsThrows_RestoresVisibility()
        {
            var steps = new List<string>();

            Assert.Throws<InvalidOperationException>(() =>
                ClashDetectHelpers.RunWithTemporaryVisibility(
                    hiddenBeforeCount: 4,
                    exclusionCount: 2,
                    resetAllHidden: () => steps.Add("reset"),
                    hideExclusions: () =>
                    {
                        steps.Add("hide");
                        throw new InvalidOperationException("boom");
                    },
                    restoreVisibility: () => steps.Add("restore"),
                    run: () =>
                    {
                        steps.Add("run");
                        return 0;
                    }));

            Assert.Equal(new[] { "reset", "hide", "restore" }, steps);
        }
    }
}
