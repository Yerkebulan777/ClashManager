using ClashManager.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace ClashManager.Helpers
{
    internal static class FileWriteHelper
    {
        private const int LongPathThreshold = 240;
        private const string ExtendedPathPrefix = @"\\?\";
        private const string ExtendedUncPrefix = @"\\?\UNC\";
        private const string DevicePathPrefix = @"\\.\";

        internal static string StripExtendedPrefix(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return path;
            }

            if (path.StartsWith(ExtendedUncPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return @"\\" + path.Substring(ExtendedUncPrefix.Length);
            }

            if (path.StartsWith(ExtendedPathPrefix, StringComparison.Ordinal))
            {
                return path.Substring(ExtendedPathPrefix.Length);
            }

            return path;
        }

        internal static string NormalizePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return path;
            }

            string stripped = StripExtendedPrefix(path.Trim());
            try
            {
                return Path.GetFullPath(stripped);
            }
            catch (PathTooLongException)
            {
                return NormalizeLongRootedPath(stripped) ?? throw new PathTooLongException();
            }
        }

        internal static string ToIoPath(string path, bool forceExtended = false)
        {
            if (string.IsNullOrWhiteSpace(path)
                || path.StartsWith(ExtendedPathPrefix, StringComparison.Ordinal)
                || path.StartsWith(DevicePathPrefix, StringComparison.Ordinal))
            {
                return path;
            }

            string normalized = NormalizePath(path);
            if (!forceExtended && normalized.Length < LongPathThreshold)
            {
                return normalized;
            }

            if (normalized.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return ExtendedUncPrefix + normalized.Substring(2);
            }

            if (IsDriveRooted(normalized))
            {
                return ExtendedPathPrefix + normalized;
            }

            return normalized;
        }

        private static bool IsDriveRooted(string path)
        {
            return path.Length >= 3
                && char.IsLetter(path[0])
                && path[1] == ':'
                && path[2] == '\\';
        }

        private static string NormalizeLongRootedPath(string path)
        {
            string canonical = path.Replace('/', '\\');
            string root;
            string remainder;

            if (canonical.Length >= 3 && char.IsLetter(canonical[0]) && canonical[1] == ':' && canonical[2] == '\\')
            {
                root = char.ToUpperInvariant(canonical[0]) + @":\";
                remainder = canonical.Substring(3);
            }
            else if (canonical.StartsWith(@"\\", StringComparison.Ordinal))
            {
                string withoutPrefix = canonical.Substring(2);
                string[] parts = withoutPrefix.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                {
                    return null;
                }

                root = @"\\" + parts[0] + @"\" + parts[1];
                remainder = string.Join(@"\", parts, 2, parts.Length - 2);
            }
            else
            {
                return null;
            }

            List<string> segments = new List<string>();
            foreach (string segment in remainder.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (segment == ".")
                {
                    continue;
                }

                if (segment == "..")
                {
                    if (segments.Count > 0)
                    {
                        segments.RemoveAt(segments.Count - 1);
                    }

                    continue;
                }

                segments.Add(segment);
            }

            if (segments.Count == 0)
            {
                return root;
            }

            return root.EndsWith(@"\", StringComparison.Ordinal)
                ? root + string.Join(@"\", segments)
                : root + @"\" + string.Join(@"\", segments);
        }

        /// <summary>True when the file exists and another process holds it open (sharing violation only). Throws <see cref="UnauthorizedAccessException"/> when the file is read-only or not writable by the user; other I/O errors propagate too.</summary>
        public static bool IsLocked(string path)
        {
            string ioPath = ToIoPath(path);
            if (!File.Exists(ioPath))
            {
                return false;
            }

            try
            {
                using (File.Open(ioPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    return false;
                }
            }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) == 32 || (ex.HResult & 0xFFFF) == 33)
            {
                return true;
            }
        }

        /// <summary>Checks up to 3 times with a pause, so a brief lock (antivirus, sync client) is not reported. Blocks the caller for about 1 s when the file stays locked.</summary>
        public static bool StaysLocked(string path)
        {
            const int attempts = 3;
            for (int attempt = 1; IsLocked(path); attempt++)
            {
                if (attempt == attempts)
                {
                    return true;
                }

                Thread.Sleep(500);
            }

            return false;
        }

        public static void CopyAtomically(string sourcePath, string targetPath)
        {
            string ioSourcePath = ToIoPath(sourcePath);
            WriteAtomically(targetPath, output =>
            {
                using (FileStream source = File.OpenRead(ioSourcePath))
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

            string targetPath = NormalizePath(filePath);
            string directory = StripExtendedPrefix(Path.GetDirectoryName(ToIoPath(targetPath, targetPath.Length >= LongPathThreshold)));
            if (string.IsNullOrEmpty(directory))
            {
                throw new ArgumentException("Не удалось определить папку для записи файла.", nameof(filePath));
            }

            string temporaryPath = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            bool useExtended = targetPath.Length >= LongPathThreshold || temporaryPath.Length >= LongPathThreshold;
            string ioDirectory = ToIoPath(directory, useExtended);
            string ioTargetPath = ToIoPath(targetPath, useExtended);
            string ioTemporaryPath = ToIoPath(temporaryPath, useExtended);

            Directory.CreateDirectory(ioDirectory);

            try
            {
                using (FileStream output = File.Open(ioTemporaryPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    write(output);
                }

                if (File.Exists(ioTargetPath))
                {
                    File.Replace(ioTemporaryPath, ioTargetPath, null);
                }
                else
                {
                    File.Move(ioTemporaryPath, ioTargetPath);
                }
            }
            finally
            {
                try
                {
                    File.Delete(ioTemporaryPath);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    LogManager.Debug(nameof(FileWriteHelper), $"Failed to delete temporary file '{temporaryPath}': {ex.Message}");
                }
            }
        }
    }
}
