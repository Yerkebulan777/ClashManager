using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Interop;
using Autodesk.Navisworks.Roamer;
using ClashManager.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace ClashManager.Helpers
{
    internal static class SourceRvtQuickProperty
    {
        // Navisworks Manage 2026 exposes localized labels but no internal IDs for report fields.
        private const int QuickPropertiesField = 16;
        private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;

        internal static Action Enable(Document document)
        {
            var properties = new HashSet<string>(StringComparer.Ordinal);
            string categoryLabel = null;
            foreach (Model model in document.Models)
            {
                var category = model.RootItem?.PropertyCategories.FindCategoryByName("LcRevitPropertyProject");
                var source = category?.Properties.FindPropertyByDisplayName("SourceRvtPath");
                if (source != null)
                {
                    properties.Add(source.Name);
                    if (categoryLabel == null) categoryLabel = category.DisplayName;
                }
            }
            if (properties.Count == 0)
            {
                return null;
            }

            // LcOpSmartTags only exposes add/clear. Reapply the active set after export
            // so that no on-disk property set or user selection is changed.
            var store = PropertyNameSetStore.Instance;
            var handlers = typeof(PropertyNameSetStore).GetField("NamedSetsChanged", PrivateInstance)?.GetValue(store) as Delegate;
            var commands = handlers?.GetInvocationList().Select(h => h.Target)
                .FirstOrDefault(t => t?.GetType().FullName == "Autodesk.Navisworks.Roamer.UI.QuickPropertiesCommands");
            var apply = commands?.GetType().GetMethod("ApplySettings", PrivateInstance);
            var current = commands?.GetType().GetField("m_current", PrivateInstance)?.GetValue(commands) as PropertyNameSet;
            if (apply == null || current == null || LcClClashReport.NumReportFields() <= QuickPropertiesField)
            {
                LogManager.Warn(nameof(SourceRvtQuickProperty),
                    "Cannot access Navisworks Quick Properties. Exporting with the existing settings; SourceRvtPath may be missing.");
                return null;
            }

            bool changedField = false;
            bool changedTags = false;
            Action restore = () =>
            {
                try
                {
                    if (changedTags) apply.Invoke(commands, null);
                }
                finally
                {
                    if (changedField)
                    {
                        using (var field = LcClClashReport.GetReportField(QuickPropertiesField))
                            field.SetEnabled(false);
                    }
                }
            };
            try
            {
                using (var field = LcClClashReport.GetReportField(QuickPropertiesField))
                {
                    changedField = !field.GetEnabled();
                    if (changedField) field.SetEnabled(true);
                }
                using (var category = new NamedConstant("LcRevitPropertyProject", categoryLabel))
                {
                    if (current.FilterContainsCategory(category)) return restore;
                    foreach (string name in properties)
                    {
                        using (var property = new NamedConstant(name, "SourceRvtPath"))
                        {
                            if (current.FilterContainsProperty(category, property)) continue;
                            changedTags = true;
                            LcOpSmartTags.AddSmartTag(category, property);
                        }
                    }
                }
                return restore;
            }
            catch
            {
                restore();
                throw;
            }
        }
    }
}
