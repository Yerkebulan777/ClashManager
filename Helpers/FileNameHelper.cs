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


        // Name of the Navisworks assembly saved for the given model files: their shared name plus the assembly suffix.
        public static string GetAssemblyFileName(List<string> fileNames)
        {
            return $"{GetCommonName(fileNames)}_00_M3.nwf";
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
            bool divergesInsideSegment = false;
            for (int i = 1; i < names.Count && common.Length > 0; i++)
            {
                int shared = CommonStartLength(common, names[i]);
                divergesInsideSegment |= shared < names[i].Length && names[i][shared] != SegmentSeparator;
                common = common.Substring(0, shared);
            }

            if (divergesInsideSegment)
            {
                int lastSeparator = common.LastIndexOf(SegmentSeparator);
                if (lastSeparator >= 0)
                {
                    common = common.Substring(0, lastSeparator);
                }
            }

            if (!string.IsNullOrWhiteSpace(common))
            {
                common = Regex.Replace(common, @"_+", "_").Trim();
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
