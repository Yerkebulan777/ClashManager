using Autodesk.Navisworks.Api.Plugins;
using ClashManager.Logging;
using System;
using System.Windows.Forms;
using NavisApplication = Autodesk.Navisworks.Api.Application;


namespace ClashManager.Core
{
    [Plugin("ClashManager.MainPaneAddin", "IBIM", DisplayName = "ClashManager", ToolTip = "ClashManager")]
    [AddInPlugin(AddInLocation.AddIn)]
    public sealed class MainPaneAddin : AddInPlugin
    {
        public override int Execute(params string[] parameters)
        {
            try
            {
                if (NavisApplication.IsAutomated)
                {
                    LogManager.Warn(nameof(MainPaneAddin), "Skipped opening dock pane while running in Automation mode.");
                    return 0;
                }

                AssemblyResolver.Initialize();

                //Find the plugin
                PluginRecord plugin = NavisApplication.Plugins.FindPlugin("ClashManager.MainPanePlugin.IBIM");

                if (plugin is DockPanePluginRecord && plugin.IsEnabled)
                {
                    //check if it needs loading
                    if (plugin.LoadedPlugin == null)
                    {
                        _ = plugin.LoadPlugin();
                    }

                    if (plugin.LoadedPlugin is DockPanePlugin dpp)
                    {
                        //switch the Visible flag
                        dpp.Visible = !dpp.Visible;
                    }
                }

                return 0;
            }
            catch (Exception ex)
            {
                LogManager.Error(nameof(MainPaneAddin), "Failed to toggle ClashManager dock pane.", ex);
                if (!NavisApplication.IsAutomated && NavisApplication.Gui != null)
                {
                    MessageBox.Show(NavisApplication.Gui.MainWindow, ex.Message, "ClashManager", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }

                return 1;
            }
        }
    }
}
