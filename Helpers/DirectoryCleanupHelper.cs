using ClashManager.Logging;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace ClashManager.Helpers
{
    internal static class DirectoryCleanupHelper
    {
        private static bool IsDirectoryNotEmpty(IOException ex) => (ex.HResult & 0xFFFF) == 145;

        private static bool IsRootDirectory(string normalizedPath)
        {
            string trimmed = normalizedPath.TrimEnd('\\', '/');
            if (trimmed.Length == 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':')
            {
                return true;
            }

            if (trimmed.StartsWith(@"\\", StringComparison.Ordinal))
            {
                string[] segments = trimmed.Substring(2).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
                return segments.Length <= 2;
            }

            return false;
        }

        /// <summary>
        /// Deletes all files and subdirectories inside <paramref name="directoryPath"/> while keeping the directory itself.
        /// Busy files and transient directory locks are retried within a shared <paramref name="timeout"/>.
        /// Returns display paths of items that could not be removed.
        /// </summary>
        public static IReadOnlyList<string> ClearDirectory(string directoryPath, TimeSpan timeout)
        {
            if (string.IsNullOrWhiteSpace(directoryPath))
            {
                return Array.Empty<string>();
            }

            string normalized = FileWriteHelper.NormalizePath(directoryPath);
            if (IsRootDirectory(normalized))
            {
                throw new ArgumentException("Нельзя очистить корневую папку.", nameof(directoryPath));
            }

            string ioRoot = FileWriteHelper.ToIoPath(normalized, forceExtended: true);
            if (!Directory.Exists(ioRoot))
            {
                return Array.Empty<string>();
            }

            Stopwatch clearTimer = Stopwatch.StartNew();
            string ioRootTrimmed = ioRoot.TrimEnd('\\');
            List<string> failedPaths = new List<string>();
            HashSet<string> directoriesWithFailedChildren = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<string> files = new List<string>();
            List<(string Path, int Depth, bool IsReparsePoint)> directories = new List<(string Path, int Depth, bool IsReparsePoint)>();
            Stack<(string Path, int Depth)> stack = new Stack<(string Path, int Depth)>();
            stack.Push((ioRoot, 0));

            while (stack.Count > 0)
            {
                (string currentDir, int depth) = stack.Pop();
                try
                {
                    foreach (string file in Directory.EnumerateFiles(currentDir))
                    {
                        files.Add(file);
                    }

                    foreach (string subDir in Directory.EnumerateDirectories(currentDir))
                    {
                        bool isReparsePoint;
                        try
                        {
                            isReparsePoint = (File.GetAttributes(subDir) & FileAttributes.ReparsePoint) != 0;
                        }
                        catch (FileNotFoundException)
                        {
                            continue;
                        }
                        catch (DirectoryNotFoundException)
                        {
                            continue;
                        }
                        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                        {
                            LogManager.Warn(nameof(DirectoryCleanupHelper), $"Failed to inspect directory '{FileWriteHelper.StripExtendedPrefix(subDir)}' during cleanup: {ex.Message}");
                            RecordFailure(subDir, isDirectory: true);
                            continue;
                        }

                        directories.Add((subDir, depth + 1, isReparsePoint));
                        if (!isReparsePoint)
                        {
                            stack.Push((subDir, depth + 1));
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    LogManager.Warn(nameof(DirectoryCleanupHelper), $"Failed to enumerate directory '{FileWriteHelper.StripExtendedPrefix(currentDir)}' during cleanup: {ex.Message}");
                    RecordFailure(currentDir, isDirectory: currentDir != ioRoot);
                }
            }

            if (files.Count == 0 && directories.Count == 0)
            {
                if (failedPaths.Count > 0)
                {
                    LogManager.Warn(nameof(DirectoryCleanupHelper),
                        $"Cleared directory '{normalized}' with {failedPaths.Count} skipped item(s) in {clearTimer.ElapsedMilliseconds} ms.");
                }

                return failedPaths;
            }

            ConcurrentBag<string> busyFiles = new ConcurrentBag<string>();
            ConcurrentBag<string> failedIoFiles = new ConcurrentBag<string>();
            Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 8 }, ioFile =>
            {
                if (!TryDeleteFile(ioFile, failedIoFiles.Add))
                {
                    busyFiles.Add(ioFile);
                }
            });

            foreach (string ioFile in failedIoFiles)
            {
                RecordFailure(ioFile, isDirectory: false);
            }

            Stopwatch retryWatch = Stopwatch.StartNew();
            if (!busyFiles.IsEmpty)
            {
                IReadOnlyCollection<string> stillBusy = FileWriteHelper.ProcessWithRetry(
                    busyFiles,
                    ioFile => TryDeleteFile(ioFile, failed => RecordFailure(failed, isDirectory: false)),
                    _ => true,
                    timeout);
                foreach (string ioFile in stillBusy)
                {
                    LogManager.Warn(nameof(DirectoryCleanupHelper), $"Skipped busy file during cleanup '{FileWriteHelper.StripExtendedPrefix(ioFile)}'.");
                    RecordFailure(ioFile, isDirectory: false);
                }
            }

            foreach (IGrouping<int, (string Path, int Depth, bool IsReparsePoint)> depthGroup in directories.GroupBy(entry => entry.Depth).OrderByDescending(group => group.Key))
            {
                TimeSpan remaining = timeout > retryWatch.Elapsed ? timeout - retryWatch.Elapsed : TimeSpan.Zero;
                IReadOnlyCollection<(string Path, int Depth, bool IsReparsePoint)> pending = FileWriteHelper.ProcessWithRetry(
                    depthGroup,
                    TryDeleteDirectory,
                    _ => true,
                    remaining);
                foreach ((string Path, int Depth, bool IsReparsePoint) entry in pending)
                {
                    LogManager.Warn(nameof(DirectoryCleanupHelper), $"Skipped busy directory during cleanup '{FileWriteHelper.StripExtendedPrefix(entry.Path)}'.");
                    RecordFailure(entry.Path, isDirectory: true);
                }
            }

            if (failedPaths.Count > 0)
            {
                LogManager.Warn(nameof(DirectoryCleanupHelper),
                    $"Cleared directory '{normalized}' with {failedPaths.Count} skipped item(s) in {clearTimer.ElapsedMilliseconds} ms.");
            }
            else
            {
                LogManager.Info(nameof(DirectoryCleanupHelper),
                    $"Cleared directory '{normalized}' ({files.Count} file(s), {directories.Count} folder(s)) in {clearTimer.ElapsedMilliseconds} ms.");
            }

            return failedPaths;

            void MarkFailedAncestors(string ioPath, bool includeSelf)
            {
                string trimmed = ioPath.TrimEnd('\\');
                if (includeSelf && trimmed.Length > ioRootTrimmed.Length)
                {
                    directoriesWithFailedChildren.Add(trimmed);
                }

                int separator = trimmed.LastIndexOf('\\');
                while (separator > ioRootTrimmed.Length)
                {
                    string parent = trimmed.Substring(0, separator);
                    if (!directoriesWithFailedChildren.Add(parent))
                    {
                        break;
                    }

                    separator = parent.LastIndexOf('\\');
                }
            }

            void RecordFailure(string ioPath, bool isDirectory)
            {
                failedPaths.Add(FileWriteHelper.StripExtendedPrefix(ioPath));
                MarkFailedAncestors(ioPath, includeSelf: isDirectory);
            }

            bool TryDeleteFile(string ioFile, Action<string> onFailure)
            {
                try
                {
                    FileAttributes attributes = File.GetAttributes(ioFile);
                    if ((attributes & FileAttributes.ReadOnly) != 0)
                    {
                        File.SetAttributes(ioFile, attributes & ~FileAttributes.ReadOnly);
                    }

                    // Avoid putting handles opened with FileShare.Delete into delete-pending state.
                    if (FileWriteHelper.IsLocked(ioFile))
                    {
                        return false;
                    }

                    File.Delete(ioFile);
                    return true;
                }
                catch (FileNotFoundException)
                {
                    return true;
                }
                catch (DirectoryNotFoundException)
                {
                    return true;
                }
                catch (IOException ex) when (FileWriteHelper.IsSharingViolation(ex))
                {
                    return false;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    LogManager.Warn(nameof(DirectoryCleanupHelper), $"Failed to delete file '{FileWriteHelper.StripExtendedPrefix(ioFile)}': {ex.Message}");
                    onFailure(ioFile);
                    return true;
                }
            }

            bool TryDeleteDirectory((string Path, int Depth, bool IsReparsePoint) entry)
            {
                string ioDir = entry.Path;
                if (directoriesWithFailedChildren.Contains(ioDir.TrimEnd('\\')))
                {
                    return true;
                }

                if (!Directory.Exists(ioDir))
                {
                    return true;
                }

                try
                {
                    Directory.Delete(ioDir, false);
                    return true;
                }
                catch (DirectoryNotFoundException)
                {
                    return true;
                }
                catch (IOException ex) when (FileWriteHelper.IsSharingViolation(ex) || IsDirectoryNotEmpty(ex))
                {
                    return false;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    LogManager.Warn(nameof(DirectoryCleanupHelper), $"Failed to delete directory '{FileWriteHelper.StripExtendedPrefix(ioDir)}': {ex.Message}");
                    RecordFailure(ioDir, isDirectory: true);
                    return true;
                }
            }
        }
    }
}
