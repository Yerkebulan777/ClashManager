using System;
using System.Windows.Threading;

namespace ClashManager.View
{
    public partial class MainUserControl
    {
        // The whole pane is disabled while an operation works on the document.
        private void UpdatePaneLock()
        {
            if (operations.IsBusy)
            {
                IsEnabled = false;
                // Repaint before the operation takes the UI thread.
                Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
            }
            else
            {
                // Clicks queued during the operation must reach the disabled pane first; Background runs after input.
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => IsEnabled = !operations.IsBusy));
            }
        }
    }
}
