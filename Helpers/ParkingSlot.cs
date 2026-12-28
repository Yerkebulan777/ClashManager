using System;

namespace ClashManager.Helpers
{
    // One unfinished item set aside under its key, so coming back to it resumes the work instead of starting over.
    internal sealed class ParkingSlot<T> : IDisposable where T : class, IDisposable
    {
        private string key;
        private T parked;

        // Takes ownership: the item parked before is dropped.
        public void Park(string itemKey, T item)
        {
            Dispose();
            key = itemKey;
            parked = item;
        }

        // Hands the item over, or null when nothing is parked under `wanted`.
        public T Take(string wanted)
        {
            if (parked == null || key != wanted) return null;
            T item = parked;
            parked = null;
            return item;
        }

        public void Dispose()
        {
            parked?.Dispose();
            parked = null;
        }
    }
}
