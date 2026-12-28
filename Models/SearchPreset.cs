using ClashManager.Helpers;
using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;

namespace ClashManager.Models
{
    public sealed class SearchPreset
    {
        internal static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ClashManager.SearchPresets.xml");

        public string Name { get; set; }
        public List<ConditionModel> Rows { get; set; } = new List<ConditionModel>();

        internal static List<SearchPreset> Load() => XmlHelper.DeserializeFromFile<SearchPreset>(FilePath);

        public string CultureName { get; set; }

        internal bool MatchesName(string name) => string.Equals(Name, name, StringComparison.OrdinalIgnoreCase);

        internal static List<SearchPreset> Delete(string name)
        {
            var presets = Load();
            if (presets.RemoveAll(p => p.MatchesName(name)) > 0)
                XmlHelper.SaveToFile(presets, FilePath);
            return presets;
        }

        internal static SearchPreset Save(List<SearchPreset> presets, string name, List<ConditionModel> rows)
        {
            var saved = new SearchPreset { Name = name, Rows = rows, CultureName = CultureInfo.CurrentCulture.Name };
            int index = presets.FindIndex(p => p.MatchesName(name));
            if (index < 0) presets.Add(saved);
            else presets[index] = saved;
            XmlHelper.SaveToFile(presets, FilePath);
            return saved;
        }

        internal static IEnumerable<(TPreset Preset, T Row, bool StartGroup)> Combine<TPreset, T>(
            IEnumerable<TPreset> presets, Func<TPreset, List<T>> getRows, Func<T, bool> orWithPrevious)
        {
            bool first = true;
            foreach (var preset in presets)
            {
                var rows = getRows(preset);
                if (rows == null || rows.Count == 0) throw new InvalidDataException("Пустая заготовка исключений.");
                for (int i = 0; i < rows.Count; i++)
                {
                    yield return (preset, rows[i], !first && (i == 0 || orWithPrevious(rows[i])));
                    first = false;
                }
            }
        }
    }
}
