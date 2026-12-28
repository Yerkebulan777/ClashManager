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
                    preset.Name = NameFor(field, preset.Rows, TakenNames(presets, reservedNames));
                    continue;
                }
                string marker = " · ";
                int separator = preset.Name.IndexOf(marker, StringComparison.Ordinal);
                if (separator < 0 && IsLongLegacyName(preset.Name, first.ConditionValue))
                {
                    string oldLabel = label == "±1 д." ? "в пределах дня от" :
                        label == "±1 нед." ? "в пределах недели от" : label;
                    marker = $" {oldLabel} ";
                    separator = preset.Name.IndexOf(marker, StringComparison.Ordinal);
                }
                if (separator <= 0) continue;
                string property = preset.Name.Substring(0, separator);
                string stem = property + marker + Clip(first.ConditionValue, LegacyValueLength);
                if (preset.Rows.Count > 1) stem += $" +{preset.Rows.Count - 1}";
                if (preset.Name != stem && !preset.Name.StartsWith(stem + " (", StringComparison.Ordinal)) continue;
                preset.Name = NameFor(property, preset.Rows, TakenNames(presets, reservedNames));
            }
            return presets;
        }

        // Old names over LegacyNameLength clipped the value at LegacyValueLength. A new "property = value" name keeps it
        // whole, so up to the new limit only a longer value tells them apart; with a shorter one both formats read the same.
        private const int LegacyNameLength = 30, LegacyValueLength = 16;

        internal static bool IsLongLegacyName(string name, string value)
        {
            return name.Length > LegacyNameLength
                && (name.Length > MaxNameLength || value?.Trim().Length > LegacyValueLength);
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
            if (length < 1 || length > LegacyValueLength || tail != Clip(value, length) + suffix) return false;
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

            string name = NameFor(property, rows, TakenNames(presets, reservedNames));
            var saved = new SearchPreset { Name = name, Rows = rows, CultureName = CultureInfo.CurrentCulture.Name };
            presets.Add(saved);
            XmlHelper.SaveToFile(presets, FilePath);
            LogManager.Info(nameof(SearchPreset), $"Saved preset: rows={rows.Count}, total={presets.Count}.");
            return saved;
        }

        // Whether the editor rows are this saved preset: «Изолировать» is offered only then.
        // Editor rows have no SavedValueType until they are saved, so it must not take part.
        internal bool HasSameRows(IList<ConditionModel> rows) => HasSameConditions(rows, compareType: false);

        // Values are compared exactly, as Save does: another letter case is another preset.
        private bool HasSameConditions(IList<ConditionModel> rows, bool compareType = true)
        {
            if (Rows.Count != rows.Count) return false;
            for (int i = 0; i < rows.Count; i++)
            {
                var a = Rows[i];
                var b = rows[i];
                if (a.SelectedDataPropertyName != b.SelectedDataPropertyName ||
                    a.SearchConditionComparison != b.SearchConditionComparison ||
                    a.ConditionValue != b.ConditionValue || (compareType && a.SavedValueType != b.SavedValueType) ||
                    a.OpenBrackets != b.OpenBrackets || a.CloseBrackets != b.CloseBrackets ||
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

        private const int MaxNameLength = 100;

        private static string Clip(string text, int limit)
        {
            text = text.Trim().Replace('\r', ' ').Replace('\n', ' ');
            if (text.Length <= limit) return text;
            if (limit <= 1) return "…";
            int length = limit - 1;
            if (char.IsHighSurrogate(text[length - 1])) length--;
            return text.Substring(0, length) + "…";
        }

        private static string NameFor(string property, List<ConditionModel> rows, IEnumerable<string> taken)
        {
            return ShortName(property, ComparisonLabel(rows[0].SearchConditionComparison.ToString()), rows[0].ConditionValue, taken,
                rows.Skip(1).Select(r => (r.OrWithPrevious, ConditionMark(r.SearchConditionComparison.ToString(), r.ConditionValue))),
                rows.Select(r => (r.OpenBrackets, r.CloseBrackets)).ToList());
        }

        // Pure string logic so unit tests never load the Navisworks API.
        // A one-sign comparison is glued on briefly ("~Задание" for a contains filter), "=" and multi-word labels stay unmarked.
        internal static string ConditionMark(string comparison, string value)
        {
            value = value?.Trim();
            if (string.IsNullOrEmpty(value)) return null;
            string label = ComparisonLabel(comparison);
            return label.Length == 1 && label != "=" ? label + value : value;
        }

        // All row values joined by "и"/"или" (the last ones counted as "+N" when too long): "Оборудование или Обобщенные модели и ~Задание".
        // `brackets`, one pair per row, are shown only when every row fits: a cut name would leave them unpaired.
        internal static string ShortName(string property, string comparison, string value, IEnumerable<string> names,
            IEnumerable<(bool Or, string Mark)> rest = null, IList<(int Open, int Close)> brackets = null)
        {
            var taken = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
            // A category value ("Оборудование") names the preset by itself, so the property word is dropped;
            // any comparison other than "=" keeps its sign ("≠ Оборудование").
            string trimmedProperty = property?.Trim();
            bool category = trimmedProperty == "Категория" || trimmedProperty == "Category";
            string head = category
                ? (comparison == "=" ? "" : comparison + " ") + value.Trim()
                : $"{trimmedProperty} {comparison} {value.Trim()}";
            var rows = new List<(string Joiner, string Mark)> { ("", head) };
            if (rest != null) rows.AddRange(rest.Select(r => (r.Or ? " или " : " и ", r.Mark)));
            var parts = rows.Where(r => r.Mark != null).Select(r => r.Joiner + r.Mark).ToList();
            string bracketed = brackets == null || parts.Count != rows.Count ? null : string.Concat(rows.Select((r, i) =>
                r.Joiner + new string('(', brackets[i].Open) + r.Mark + new string(')', brackets[i].Close)));
            for (int n = 1; ; n++)
            {
                string suffix = n == 1 ? "" : $" ({n})";
                int limit = MaxNameLength - suffix.Length;
                string name = (bracketed?.Length <= limit ? Clip(bracketed, limit) : FitName(parts, limit)) + suffix;
                if (!taken.Contains(name)) return name;
            }
        }

        // `parts` is the first condition followed by each next one with its "и"/"или"; the result is at most `limit` long.
        // When they do not fit, whole conditions are kept and "+N" counts the rest.
        private static string FitName(IReadOnlyList<string> parts, int limit)
        {
            string all = string.Concat(parts);
            if (all.Length <= limit || parts.Count == 1) return Clip(all, limit);

            int kept = parts.Count - 1;
            while (kept > 1 && string.Concat(parts.Take(kept)).Length + $" +{parts.Count - kept}".Length > limit) kept--;
            string tail = $" +{parts.Count - kept}";
            return Clip(string.Concat(parts.Take(kept)), limit - tail.Length) + tail;
        }

        // An empty preset must not turn the exclusions into an unfiltered search.
        internal static IEnumerable<(TPreset Preset, List<T> Rows)> RowsPerPreset<TPreset, T>(
            IEnumerable<TPreset> presets, Func<TPreset, List<T>> getRows)
        {
            foreach (var preset in presets)
            {
                var rows = getRows(preset);
                if (rows == null || rows.Count == 0) throw new InvalidDataException("Пустая заготовка исключений.");
                yield return (preset, rows);
            }
        }
    }
}
