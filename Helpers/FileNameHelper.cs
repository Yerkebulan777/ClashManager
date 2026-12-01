using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;


namespace ClashManager.Helpers
{
    public static class FileNameHelper
    {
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
                        if (fileNames[j][i] != currentChar)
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
