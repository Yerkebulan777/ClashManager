using Autodesk.Navisworks.Api.Plugins;
using ClashManager.Logging;
using ClashManager.View;
using System.Windows.Forms;
using System.Windows.Forms.Integration;


namespace ClashManager.Core
{
    [Plugin("ClashManager.MainPanePlugin", "IBIM", DisplayName = "ClashManager", ToolTip = "ClashManager")]
    // assign name, devId // set preferred size 
    [DockPanePlugin(500, 500, FixedSize = false)]


    public sealed class MainPanePlugin : DockPanePlugin
    {
        // Called to tell the plugin to create it's pane.
        // Should be overriden in conjunction with DestroyControlPane.
        public override Control CreateControlPane()
        {
            AssemblyResolver.Initialize();

            // WindowForm contl to host WPF elem
            ElementHost elemHost = new ElementHost
            {
                Child = new MainUserControl(),
                Dock = DockStyle.Fill,
                AutoSize = false,
            };

            // create control
            elemHost.CreateControl();

            return elemHost;
        }


        // Called to tell the plugin to destroy it's pane.
        // Should be overriden in conjunction with CreateControlPane.
        public override void DestroyControlPane(Control pane)
        {
            // releases all resources /dispose
            LogManager.Shutdown();
            pane?.Dispose();
        }


    }
}


