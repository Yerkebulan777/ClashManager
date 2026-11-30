using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;


namespace ClashManager.Helpers
{
    public static class FileNameHelper
    {
        public static Dictionary<string, string> GetValidFileData(IList<string> filePaths)
        {
            List<string> fileBaseNames = filePaths.Select(file => Path.GetFileNameWithoutExtension(file)).ToList();

            Dictionary<string, string> validFileData = new Dictionary<string, string>(filePaths.Count);

            for (int idx = 0; idx < fileBaseNames.Count; idx++)
            {
                string path = filePaths[idx];
                string name = fileBaseNames[idx];

                if (IsValidName(name, fileBaseNames))
                {
                    validFileData[name] = path;
                }
            }

            return validFileData;
        }


        private static bool IsValidName(string name, List<string> fileNames, double tolerance = 0.3)
        {
            int threshold = Convert.ToInt16(fileNames.Count * tolerance);

            int similarCount = 0;

            foreach (string fileName in fileNames)
            {
                if (IsSimilar(name, fileName, tolerance))
                {
                    similarCount++;
                }
            }

            return similarCount > threshold;
        }

        private static bool IsSimilar(string name1, string name2, double tolerance = 0.5)
        {
            name1 = name1.Trim();
            name2 = name2.Trim();

            int matchingCount = 0;

            int length = Math.Min(name1.Length, name2.Length);
            length = Convert.ToInt16(Math.Round(length * tolerance));

            for (int idx = 0; idx < length; idx++)
            {
                if (name1[idx] == name2[idx])
                {
                    matchingCount++;
                }
            }

            return Convert.ToDouble(matchingCount / length) >= tolerance;
        }

        public static string GetCommonName(List<string> fileNames)
        {
            StringBuilder strBuilder = new StringBuilder();

            if (fileNames.Count > 0)
            {
                int minimum = fileNames.Min(name => name.Length);

                for (int i = 0; i < minimum; i++)
                {
                    bool isCommon = true;
                    char currentChar = fileNames[0][i];

                    for (int j = 1; j < fileNames.Count; j++)
                    {
                        char currentNameChar = fileNames[j][i];
                        if (currentNameChar != currentChar)
                        {
                            isCommon = false;
                            break;
                        }
                    }

                    if (isCommon)
                    {
                        _ = strBuilder.Append(currentChar);
                    }
                }
            }

            string commonName = strBuilder.ToString();
            if (!string.IsNullOrWhiteSpace(commonName))
            {
                commonName = Regex.Replace(commonName, @"_+", "_").Trim();
                commonName = commonName.Replace("_0_", "_00_").Trim('_');
            }

            return commonName;
        }
    }

}
