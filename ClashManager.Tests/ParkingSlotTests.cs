using ClashManager.Helpers;
using System;
using Xunit;

namespace ClashManager.Tests
{
    public class ParkingSlotTests
    {
        private sealed class Scan : IDisposable
        {
            public bool Disposed;

            public void Dispose() => Disposed = true;
        }

        [Fact]
        public void GivesAParkedItemBackOnceAndDisposesOnlyWhatItDrops()
        {
            var slot = new ParkingSlot<Scan>();
            var first = new Scan();
            var second = new Scan();

            slot.Park("arrow", first);
            Assert.Null(slot.Take("typed"));
            Assert.Same(first, slot.Take("arrow"));
            Assert.Null(slot.Take("arrow"));
            Assert.False(first.Disposed);

            slot.Park("arrow", first);
            slot.Park("typed", second);
            Assert.True(first.Disposed);
            Assert.False(second.Disposed);

            slot.Dispose();
            Assert.True(second.Disposed);
            Assert.Null(slot.Take("typed"));
        }
    }
}
