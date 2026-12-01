using Microsoft.Win32;
using System.IO;

namespace ClashManager.Helpers
{
    public static class PathHelper
    {
        public static bool IsPath(string inputPath)
        {
            if (string.IsNullOrEmpty(inputPath))
            {
                return false;
            }

            return inputPath.IndexOfAny(Path.GetInvalidPathChars()) < 0;
        }

        public static string GetUNCPath(string inputPath)
        {
            if (string.IsNullOrEmpty(inputPath))
            {
                return inputPath;
            }

            inputPath = Path.GetFullPath(inputPath);
            if (inputPath.Length >= 2 && inputPath[1] == ':')
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey("Network\\" + inputPath[0]))
                {
                    object value = key?.GetValue("RemotePath");

                    if (value is string rootPath)
                    {
                        string result = rootPath + inputPath.Remove(0, 2);

                        if (Path.IsPathRooted(result))
                        {
                            inputPath = result;
                        }
                    }
                }
            }

            return inputPath;
        }

        public static void CreateDirectoryIfNotExists(string filePath)
        {
            string directoryPath = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directoryPath))
            {
                Directory.CreateDirectory(directoryPath);
            }
        }
    }
}
