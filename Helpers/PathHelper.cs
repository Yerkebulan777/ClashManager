using Microsoft.Win32;
using System;
using System.IO;

namespace ClashManager.Helpers
{
    public static class PathHelper
    {
        public static string GetUNCPath(string inputPath)
        {
            return GetUNCPath(inputPath, GetMappedDriveRemotePath);
        }


        // Resolves drive letters through the supplied map so the mapping can be faked in tests.
        internal static string GetUNCPath(string inputPath, Func<char, string> resolveRemotePath)
        {
            if (string.IsNullOrEmpty(inputPath))
            {
                return inputPath;
            }

            inputPath = Path.GetFullPath(inputPath);
            if (inputPath.Length >= 2 && inputPath[1] == ':')
            {
                string rootPath = resolveRemotePath(inputPath[0]);

                if (!string.IsNullOrEmpty(rootPath))
                {
                    string result = rootPath + inputPath.Remove(0, 2);

                    if (Path.IsPathRooted(result))
                    {
                        inputPath = result;
                    }
                }
            }

            return inputPath;
        }


        private static string GetMappedDriveRemotePath(char driveLetter)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey("Network\\" + driveLetter))
            {
                return key?.GetValue("RemotePath") as string;
            }
        }
    }
}
