using ClashManager.Logging;
using System;
using System.IO;

namespace ClashManager.Helpers
{
    internal static class FileWriteHelper
    {
        /// <summary>True when the file exists and another process holds it open (sharing violation only; other errors are not "locked").</summary>
        public static bool IsLocked(string path)
        {
            if (!File.Exists(path))
            {
                return false;
            }

            try
            {
                using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    return false;
                }
            }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) == 32 || (ex.HResult & 0xFFFF) == 33)
            {
                return true;
            }
        }

        public static void CopyAtomically(string sourcePath, string targetPath)
        {
            WriteAtomically(targetPath, output =>
            {
                using (FileStream source = File.OpenRead(sourcePath))
                {
                    source.CopyTo(output);
                }
            });
        }

        public static void WriteAtomically(string filePath, Action<Stream> write)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                throw new ArgumentException("Путь к файлу не задан.", nameof(filePath));
            }

            string targetPath = Path.GetFullPath(filePath);
            string directory = Path.GetDirectoryName(targetPath);
            Directory.CreateDirectory(directory);
            string temporaryPath = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");

            try
            {
                using (FileStream output = File.Open(temporaryPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    write(output);
                }

                if (File.Exists(targetPath))
                {
                    File.Replace(temporaryPath, targetPath, null);
                }
                else
                {
                    File.Move(temporaryPath, targetPath);
                }
            }
            finally
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    LogManager.Debug(nameof(FileWriteHelper), $"Failed to delete temporary file '{temporaryPath}': {ex.Message}");
                }
            }
        }
    }
}
