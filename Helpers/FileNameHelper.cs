using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;


namespace ClashManager.Helpers
{
    public static class FileNameHelper
    {
        private const char SegmentSeparator = '_';
        private const string AssemblySuffix = "_00_M3";
        private static readonly Regex ArSectionPattern = new Regex(@"(?:^|_)(?:AR|АР)(?:_|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);


        // Reuse the name chosen at save time, even if the loaded models have changed.
        internal static string GetAssemblyPrefix(string stem)
        {
            return stem.Length > AssemblySuffix.Length && stem.EndsWith(AssemblySuffix, StringComparison.OrdinalIgnoreCase)
                ? stem.Substring(0, stem.Length - AssemblySuffix.Length)
                : stem;
        }


        // A manually named NWF and its generated counterpart can share the same report prefix.
        internal static string GetReportFolderName(string stem, string severity, Func<string, bool> siblingExists)
        {
            string prefix = GetAssemblyPrefix(stem);
            string folder = $"{prefix} {severity}";
            bool isAssembly = prefix != stem;
            string sibling = isAssembly ? prefix : prefix + AssemblySuffix;
            if (GetAssemblyPrefix(sibling) != prefix || !siblingExists(sibling + ".nwf"))
            {
                return folder;
            }

            // Leave any previous shared folder untouched because its owner is unknown.
            return folder + (isAssembly ? " (сборка)" : " (NWF)");
        }


        // Extend the winning project code only with complete segments shared by all models.
        public static string GetAssemblyFileName(List<string> modelPaths)
        {
            var models = (modelPaths ?? new List<string>())
                .Select(path => (Path: path, Stem: Path.GetFileNameWithoutExtension(path) ?? string.Empty))
                .Select(model => (model.Path, model.Stem, Normalized: NormalizeStem(model.Stem)))
                .Where(model => model.Normalized.Length > 0)
                .ToList();
            var winner = models
                .GroupBy(model => model.Normalized.Split(SegmentSeparator)[0], StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(group => group.Count())
                .ThenBy(group => group.Min(model => GetDisciplinePriority(model.Path, model.Normalized)))
                .FirstOrDefault();

            string prefix = winner?.Key ?? string.Empty;
            if (models.Count > 1 && winner.Count() == models.Count)
            {
                string common = GetCommonStem(models.Select(model => model.Normalized).ToList());
                if (common.StartsWith(prefix + SegmentSeparator, StringComparison.OrdinalIgnoreCase))
                {
                    var segments = common.Split(SegmentSeparator).Skip(1)
                        .TakeWhile(segment => !ProjectStructureHelper.IsDisciplineSection(segment));
                    prefix = string.Join("_", new[] { prefix }.Concat(segments));
                    prefix = RestoreSeparators(prefix, models.Select(model => model.Stem));
                }
            }

            return $"{prefix}{AssemblySuffix}.nwf";
        }


        // Compare equivalent project segments independently of punctuation.
        private static string NormalizeStem(string stem) =>
            string.Join("_", ProjectStructureHelper.SplitFileTokens(stem));


        // Keep consistent punctuation such as the hyphen in ЖК-А. Use underscores for mixed styles.
        private static string RestoreSeparators(string prefix, IEnumerable<string> stems)
        {
            string[] parts = prefix.Split(SegmentSeparator);
            var separators = new string[parts.Length];
            foreach (string stem in stems)
            {
                string[] tokens = ProjectStructureHelper.SplitFileTokens(stem);
                int end = 0;
                for (int i = 0; i < parts.Length; i++)
                {
                    int start = stem.IndexOf(tokens[i], end, StringComparison.Ordinal);
                    string gap = stem.Substring(end, start - end);
                    if (gap.Length != 1 || "()[]".Contains(gap) || (separators[i] != null && separators[i] != gap))
                    {
                        gap = "_";
                    }
                    separators[i] = gap;
                    end = start + tokens[i].Length;
                }
            }

            return string.Concat(parts.Select((part, i) => i == 0 ? part : separators[i] + part));
        }


        // Discipline priority breaks ties between equally frequent project codes.
        private static int GetDisciplinePriority(string modelPath, string stem)
        {
            if (ArSectionPattern.IsMatch(stem))
            {
                return 0;
            }

            Discipline discipline = ProjectStructureHelper.GetModelDiscipline(modelPath);
            return discipline == Discipline.Undefined ? int.MaxValue : (int)discipline;
        }


        // The longest start that every file name shares (extensions ignored), cut back to a separator
        // when the names diverge inside a segment.
        public static string GetCommonName(List<string> fileNames)
        {
            if (fileNames == null || fileNames.Count == 0)
            {
                return string.Empty;
            }

            return GetCommonStem(fileNames.Select(name => NormalizeStem(Path.GetFileNameWithoutExtension(name) ?? string.Empty)).ToList());
        }


        // Work on normalized stems so dots inside a project code are never treated as extensions.
        private static string GetCommonStem(List<string> names)
        {
            string common = names[0];
            for (int i = 1; i < names.Count && common.Length > 0; i++)
            {
                int shared = CommonStartLength(common, names[i]);
                common = common.Substring(0, shared);
            }

            if (names.Any(name => name.Length > common.Length && name[common.Length] != SegmentSeparator))
            {
                int lastSeparator = common.LastIndexOf(SegmentSeparator);
                if (lastSeparator >= 0)
                {
                    common = common.Substring(0, lastSeparator);
                }
            }

            if (!string.IsNullOrWhiteSpace(common))
            {
                common = common.Replace("_0_", "_00_").Trim('_');
            }

            return common;
        }


        private static int CommonStartLength(string first, string second)
        {
            int limit = Math.Min(first.Length, second.Length);
            int index = 0;
            while (index < limit && char.ToUpperInvariant(first[index]) == char.ToUpperInvariant(second[index]))
            {
                index++;
            }

            return index;
        }
    }
}
