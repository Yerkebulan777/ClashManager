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
        private static readonly Regex ProjectCodePattern = new Regex(@"^[0-9]+");
        private static readonly Regex ArSectionPattern = new Regex(@"(?:^|_)(?:AR|АР)(?:_|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex UnderscoreRunPattern = new Regex(@"_+");


        public static string GetAssemblyFileName(List<string> modelPaths)
        {
            string projectCode = modelPaths?
                .Select(path => (Path: path, Stem: Path.GetFileNameWithoutExtension(path) ?? string.Empty))
                .Select(model => (model.Path, model.Stem, Code: ProjectCodePattern.Match(model.Stem).Value))
                .Where(model => model.Code.Length > 0)
                .OrderBy(model => GetDisciplinePriority(model.Path, model.Stem))
                .Select(model => model.Code)
                .FirstOrDefault();

            return $"{projectCode ?? GetCommonName(modelPaths)}_00_M3.nwf";
        }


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

            List<string> names = fileNames
                .Select(name => Path.GetFileNameWithoutExtension(name) ?? string.Empty)
                .ToList();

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
                common = UnderscoreRunPattern.Replace(common, "_").Trim();
                common = common.Replace("_0_", "_00_").Trim('_');
            }

            return common;
        }


        private static int CommonStartLength(string first, string second)
        {
            int limit = Math.Min(first.Length, second.Length);
            int index = 0;
            while (index < limit && first[index] == second[index])
            {
                index++;
            }

            return index;
        }
    }
}
