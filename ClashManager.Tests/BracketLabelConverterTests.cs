using System.Globalization;
using ClashManager.View;
using Xunit;

namespace ClashManager.Tests
{
    public class BracketLabelConverterTests
    {
        [Theory]
        [InlineData(0, "(", "(")]
        [InlineData(3, "(", "(((")]
        [InlineData(4, "(", "(×4")]
        [InlineData(12, ")", ")×12")]
        public void LongRunIsCounted(int count, string bracket, string expected)
        {
            // The bracket columns size to their content and never shrink back.
            Assert.Equal(expected, new BracketLabelConverter().Convert(count, typeof(string), bracket, CultureInfo.InvariantCulture));
        }
    }
}
