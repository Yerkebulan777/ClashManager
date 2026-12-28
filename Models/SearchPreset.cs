using Autodesk.Navisworks.Api;
using ClashManager.Helpers;
using ClashManager.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;

namespace ClashManager.Models
{
    public sealed class SearchPreset
    {
        internal static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ClashManager.SearchPresets.xml");

        public string Name { get; set; }
        public List<ConditionModel> Rows { get; set; } = new List<ConditionModel>();

        // `reservedNames` (existing document sets) keep upgraded legacy names away from foreign folders.
        internal static List<SearchPreset> Load(IEnumerable<string> reservedNames = null)
        {
            List<SearchPreset> presets;
            try
            {
                presets = XmlHelper.DeserializeFromFile<SearchPreset>(FilePath);
            }
            catch (Exception ex)
            {
                LogManager.Warn(nameof(SearchPreset), $"Cannot read '{FilePath}': {ex.GetType().Name}.");
                throw;
            }
            // Upgrade legacy automatic names only. Keep custom names and avoid collisions.
            foreach (var preset in presets)
            {
                if (string.IsNullOrEmpty(preset.Name) || preset.Rows.Count == 0) continue;
                var first = preset.Rows[0];
                string label = ComparisonLabel(first.SearchConditionComparison.ToString());
                if (label == "~" && TryUpgradeContainsName(preset.Name, first.ConditionValue, preset.Rows.Count, out var field))
                {
                    preset.Name = ShortName(field, label, first.ConditionValue, preset.Rows.Count, TakenNames(presets, reservedNames),
                        ExtraHint(preset.Rows));
                    continue;
                }
                string marker = " · ";
                int separator = preset.Name.IndexOf(marker, StringComparison.Ordinal);
                if (separator < 0 && preset.Name.Length > MaxNameLength)
                {
                    string oldLabel = label == "±1 д." ? "в пределах дня от" :
                        label == "±1 нед." ? "в пределах недели от" : label;
                    marker = $" {oldLabel} ";
                    separator = preset.Name.IndexOf(marker, StringComparison.Ordinal);
                }
                if (separator <= 0) continue;
                string property = preset.Name.Substring(0, separator);
                string stem = property + marker + Clip(first.ConditionValue, 16);
                if (preset.Rows.Count > 1) stem += $" +{preset.Rows.Count - 1}";
                if (preset.Name != stem && !preset.Name.StartsWith(stem + " (", StringComparison.Ordinal)) continue;
                preset.Name = ShortName(property, label, first.ConditionValue, preset.Rows.Count, TakenNames(presets, reservedNames),
                    ExtraHint(preset.Rows));
            }
            return presets;
        }

        // Preset names plus document set names: an upgraded legacy name must not collide with either.
        private static IEnumerable<string> TakenNames(List<SearchPreset> presets, IEnumerable<string> reservedNames)
        {
            IEnumerable<string> names = presets.Select(p => p.Name);
            return reservedNames == null ? names : names.Concat(reservedNames);
        }

        internal static bool TryUpgradeContainsName(string name, string value, int count, out string field)
        {
            const string marker = " содержит ";
            field = null;
            int index = name.IndexOf(marker, StringComparison.Ordinal);
            if (index <= 0 || index > 12 || string.IsNullOrEmpty(value)) return false;

            string tail = name.Substring(index + marker.Length);
            int duplicate = tail.LastIndexOf(" (", StringComparison.Ordinal);
            if (duplicate > 0 && tail.EndsWith(")", StringComparison.Ordinal)
                && int.TryParse(tail.Substring(duplicate + 2, tail.Length - duplicate - 3), out int number) && number >= 2)
                tail = tail.Substring(0, duplicate);

            string suffix = count > 1 ? $" +{count - 1}" : "";
            if (!tail.EndsWith(suffix, StringComparison.Ordinal)) return false;
            int length = tail.Length - suffix.Length;
            if (length < 1 || length > 16 || tail != Clip(value, length) + suffix) return false;
            field = name.Substring(0, index);
            return true;
        }

        public string CultureName { get; set; }

        internal bool MatchesName(string name) => string.Equals(Name, name, StringComparison.OrdinalIgnoreCase);

        // `reservedNames` must match the ones the displayed list was built with: legacy upgrades are document-dependent,
        // and deleting under a differently-upgraded name would never find the preset again.
        internal static List<SearchPreset> Delete(string name, IEnumerable<string> reservedNames = null)
        {
            var presets = Load(reservedNames);
            int removed = presets.RemoveAll(p => p.MatchesName(name));
            if (removed > 0)
            {
                XmlHelper.SaveToFile(presets, FilePath);
                LogManager.Info(nameof(SearchPreset), $"Deleted={removed}, remaining={presets.Count}.");
            }
            else LogManager.Warn(nameof(SearchPreset), "Delete skipped: preset no longer exists.");
            return presets;
        }

        // `reservedNames` (existing document sets) only constrain new names: a reused preset keeps its name,
        // so its folder is found and refreshed by SaveSearchFolder.
        internal static SearchPreset Save(List<SearchPreset> presets, string property, List<ConditionModel> rows,
            IEnumerable<string> reservedNames = null)
        {
            var existing = presets.Find(p => p.HasSameConditions(rows));
            if (existing != null)
            {
                LogManager.Info(nameof(SearchPreset), $"Reused preset: rows={rows.Count}, total={presets.Count}.");
                return existing;
            }

            IEnumerable<string> names = presets.Select(p => p.Name);
            if (reservedNames != null) names = names.Concat(reservedNames);
            string name = ShortName(property, ComparisonLabel(rows[0].SearchConditionComparison.ToString()),
                rows[0].ConditionValue, rows.Count, names, ExtraHint(rows));
            var saved = new SearchPreset { Name = name, Rows = rows, CultureName = CultureInfo.CurrentCulture.Name };
            presets.Add(saved);
            XmlHelper.SaveToFile(presets, FilePath);
            LogManager.Info(nameof(SearchPreset), $"Saved preset: rows={rows.Count}, total={presets.Count}.");
            return saved;
        }

        private bool HasSameConditions(List<ConditionModel> rows)
        {
            if (Rows.Count != rows.Count) return false;
            for (int i = 0; i < rows.Count; i++)
            {
                var a = Rows[i];
                var b = rows[i];
                if (a.SelectedDataPropertyName != b.SelectedDataPropertyName ||
                    a.SearchConditionComparison != b.SearchConditionComparison ||
                    a.ConditionValue != b.ConditionValue || a.SavedValueType != b.SavedValueType ||
                    (i > 0 && a.OrWithPrevious != b.OrWithPrevious)) return false;
            }
            return true;
        }

        internal static string ComparisonLabel(string comparison)
        {
            switch (comparison)
            {
                case nameof(SearchConditionComparison.Equal): return "=";
                case nameof(SearchConditionComparison.NotEqual): return "≠";
                case nameof(SearchConditionComparison.DisplayStringContains): return "~";
                case nameof(SearchConditionComparison.DisplayStringWildcard): return "по маске";
                case nameof(SearchConditionComparison.NumericLessThan): return "<";
                case nameof(SearchConditionComparison.NumericLessThanOrEqual): return "≤";
                case nameof(SearchConditionComparison.NumericGreaterThan): return ">";
                case nameof(SearchConditionComparison.NumericGreaterThanOrEqual): return "≥";
                case nameof(SearchConditionComparison.DateTimeWithinDay): return "±1 д.";
                case nameof(SearchConditionComparison.DateTimeWithinWeek): return "±1 нед.";
                default: return comparison;
            }
        }

        private const int MaxNameLength = 30;

        private static string Clip(string text, int limit)
        {
            text = text.Trim().Replace('\r', ' ').Replace('\n', ' ');
            if (text.Length <= limit) return text;
            if (limit <= 1) return "…";
            int length = limit - 1;
            if (char.IsHighSurrogate(text[length - 1])) length--;
            return text.Substring(0, length) + "…";
        }

        // Second row feeds the "+hint" name mark, so presets sharing the first row stay distinguishable.
        internal static string ExtraHint(List<ConditionModel> rows)
        {
            return rows == null || rows.Count < 2
                ? null : HintMark(rows[1].SearchConditionComparison.ToString(), rows[1].ConditionValue);
        }

        // Pure string logic so unit tests never load the Navisworks API.
        // A one-sign comparison is glued on briefly ("~Задание" for a contains filter), "=" and multi-word labels stay unmarked.
        internal static string HintMark(string comparison, string value)
        {
            value = value?.Trim();
            if (string.IsNullOrEmpty(value)) return null;
            string label = ComparisonLabel(comparison);
            return label.Length == 1 && label != "=" ? label + value : value;
        }

        // `extraCondition` replaces the bare "+N" row count with the second condition's value (clipped);
        // the count mark remains the fallback when the hint is missing or empty.
        internal static string ShortName(string property, string comparison, string value, int count, IEnumerable<string> names,
            string extraCondition = null)
        {
            var taken = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
            string extra = count > 1 ? (string.IsNullOrWhiteSpace(extraCondition)
                ? $" +{count - 1}" : " +" + Clip(extraCondition, 8)) : "";
            // A category value ("Оборудование") names the preset by itself, so the property word is dropped;
            // any comparison other than "=" keeps its sign ("≠ Оборудование").
            string trimmedProperty = property?.Trim();
            bool category = trimmedProperty == "Категория" || trimmedProperty == "Category";
            for (int n = 1; ; n++)
            {
                string suffix = n == 1 ? extra : $"{extra} ({n})";
                string name;
                if (category)
                {
                    string head = comparison == "=" ? "" : comparison + " ";
                    int available = MaxNameLength - suffix.Length - head.Length;
                    name = $"{head}{Clip(value, available)}{suffix}";
                }
                else
                {
                    int available = MaxNameLength - comparison.Length - suffix.Length - 2;
                    int propertyLimit = Math.Min(12, Math.Max(available / 2, available - value.Trim().Length));
                    string left = Clip(property, propertyLimit);
                    string right = Clip(value, Math.Min(16, available - left.Length));
                    name = $"{left} {comparison} {right}{suffix}";
                }
                if (!taken.Contains(name)) return name;
            }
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
