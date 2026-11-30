using Autodesk.Navisworks.Api.Plugins;
using System;


namespace ClashManager.Core
{
    [Plugin("ClashManager.MainPaneAddin", "IBIM", DisplayName = "IBIMTool", ToolTip = "ClashManager")]
    public class MainPaneAddin : AddInPlugin
    {
        public override int Execute(params string[] parameters)
        {
            if (Autodesk.Navisworks.Api.Application.IsAutomated)
            {
                throw new InvalidOperationException("Invalid when running using Automation");
            }
            else
            {
                //Find the plugin
                PluginRecord plugin = Autodesk.Navisworks.Api.Application.Plugins.FindPlugin("ClashManager.MainPanePlugin.IBIM");

                if (plugin is DockPanePluginRecord && plugin.IsEnabled)
                {
                    try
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
                    catch (Exception ex)
                    {
                        throw new Exception(ex.Message);
                    }
                }

                return 0;
            }
        }
    }
}
