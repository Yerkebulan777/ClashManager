using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace ClashManager.View
{
    public partial class MainUserControl
    {
        // Disabling the pane takes the keyboard focus away from it.
        private IInputElement focusBeforeLock;


        // The whole pane is disabled while an operation works on the document.
        private void UpdatePaneLock()
        {
            if (operations.IsBusy)
            {
                if (IsKeyboardFocusWithin) focusBeforeLock = Keyboard.FocusedElement;
                IsEnabled = false;
                // Repaint before the operation takes the UI thread.
                Repaint();
            }
            else
            {
                // Clicks queued during the operation must reach the disabled pane first; Background runs after input.
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(UnlockPane));
            }
        }


        // Render priority runs layout and drawing only, not the clicks queued meanwhile.
        private void Repaint() => Dispatcher.Invoke(() => { }, DispatcherPriority.Render);


        private void UnlockPane()
        {
            // Another operation started meanwhile: its own end unlocks.
            if (operations.IsBusy)
            {
                return;
            }

            IsEnabled = true;
            if (focusBeforeLock != null)
            {
                Keyboard.Focus(focusBeforeLock);
                focusBeforeLock = null;
            }

            // The property load stops for any operation; it decides itself whether there is anything to resume.
            StartSearchPropertiesLoad();
        }
    }
}
