using System.Threading;

namespace ClashManager.ViewModels
{
    internal enum PaneOperation
    {
        None,
        LoadingModels,
        UpdatingClashes,
        Searching,
        Exporting,
        DeletingClashTests,
        DeletingModels
    }


    // The pane runs one long operation at a time; every guard asks this gate instead of keeping its own flag.
    // Reads are volatile because model-collection events arrive on worker threads.
    internal sealed class OperationGate
    {
        private int active;


        public bool IsBusy => Active != PaneOperation.None;

        public PaneOperation Active => (PaneOperation)Volatile.Read(ref active);

        public bool IsActive(PaneOperation operation)
        {
            return Active == operation;
        }


        // Returns false when another operation is already running.
        public bool TryEnter(PaneOperation operation)
        {
            return Interlocked.CompareExchange(ref active, (int)operation, (int)PaneOperation.None) == (int)PaneOperation.None;
        }


        public void Exit()
        {
            Volatile.Write(ref active, (int)PaneOperation.None);
        }
    }
}
