using System;
using System.Threading;

namespace ClashManager.ViewModels
{
    internal enum PaneOperation
    {
        None,
        LoadingModels,
        Searching,
        Exporting,
        DeletingModels,
        ListingTests
    }


    // The pane runs one long operation at a time; every guard asks this gate instead of keeping its own flag.
    // Reads are volatile because model-collection events arrive on worker threads.
    internal sealed class OperationGate
    {
        private int active;

        // Raised on the caller's thread after an operation starts or ends.
        public event Action Changed;


        public bool IsBusy => Active != PaneOperation.None;

        public PaneOperation Active => (PaneOperation)Volatile.Read(ref active);

        public bool IsActive(PaneOperation operation)
        {
            return Active == operation;
        }


        // Returns false when another operation is already running.
        public bool TryEnter(PaneOperation operation)
        {
            if (Interlocked.CompareExchange(ref active, (int)operation, (int)PaneOperation.None) != (int)PaneOperation.None)
            {
                return false;
            }

            try
            {
                Changed?.Invoke();
            }
            catch
            {
                Exit();
                throw;
            }

            return true;
        }


        public void Exit()
        {
            if (Interlocked.Exchange(ref active, (int)PaneOperation.None) != (int)PaneOperation.None)
            {
                Changed?.Invoke();
            }
        }
    }
}
