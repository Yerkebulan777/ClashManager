using Autodesk.Navisworks.Api.Plugins;
using System;
using System.IO;
using System.Windows.Forms;
using System.Windows.Forms.Integration;


namespace ClashManager.Core
{
    [Plugin("ClashManager.MainPanePlugin", "IBIM", DisplayName = "IBIMTool", ToolTip = "ClashManager")]
    // assign name, devId // set preferred size 
    [DockPanePlugin(500, 500, FixedSize = false)]


    public class MainPanePlugin : DockPanePlugin
    {
        // Called to tell the plugin to create it's pane.
        // Should be overriden in conjunction with DestroyControlPane.

        private static readonly string myDocumentsPath = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        private static readonly string logerPath = Path.Combine(myDocumentsPath, "NavisworkLog.txt");

        [STAThread]
        public override Control CreateControlPane()
        {
            // WindowForm contl to host WPF elem
            ElementHost elemHost = new ElementHost
            {
                Child = new MainUserControl(),
                AutoSize = true,
            };

            // create control
            elemHost.CreateControl();
            //Log.Information("Created control pane...");

            AssemblyResolver.Initialize();

            return elemHost;
        }


        // Called to tell the plugin to destroy it's pane.
        // Should be overriden in conjunction with CreateControlPane.
        public override void DestroyControlPane(Control pane)
        {
            // releases all resources /dispose
            //Log.CloseAndFlush();
            pane?.Dispose();
        }


    }
}


