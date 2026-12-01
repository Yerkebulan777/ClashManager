using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;

namespace ClashManager.Logging
{
    public enum LogLevel
    {
        Trace,
        Debug,
        Information,
        Warning,
        Error,
        Critical,
        None
    }

    public static class LogManager
    {
        private const int RetentionDays = 3;
        private static readonly string LogsDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "ClashManager",
            "Logs");
        private static readonly object Sync = new object();
        private static AppLogger _logger;

#if DEBUG
        private static readonly LogLevel DefaultMinimumLevel = LogLevel.Debug;
#else
        private static readonly LogLevel DefaultMinimumLevel = LogLevel.Information;
#endif

        public static LogLevel MinimumLevel { get; set; } = DefaultMinimumLevel;

        public static bool IsEnabled(LogLevel level)
        {
            return level != LogLevel.None && level >= MinimumLevel;
        }

        public static AppLogger ResolveLogger()
        {
            AppLogger logger = Volatile.Read(ref _logger);
            if (logger != null)
            {
                return logger;
            }

            lock (Sync)
            {
                if (_logger == null)
                {
                    Directory.CreateDirectory(LogsDirectory);
                    CleanupOldLogs();

                    string logPath;
                    using (Process process = Process.GetCurrentProcess())
                    {
                        logPath = Path.Combine(LogsDirectory, $"ClashManager pid-{process.Id}.log");
                    }

                    Archive(logPath);
                    Interlocked.Exchange(ref _logger, new AppLogger(logPath));
                }

                return _logger;
            }
        }

        public static void Debug(string category, string message) => Write(LogLevel.Debug, category, message);

        public static void Info(string category, string message) => Write(LogLevel.Information, category, message);

        public static void Warn(string category, string message, Exception ex = null) => Write(LogLevel.Warning, category, message, ex);

        public static void Error(string category, string message, Exception ex = null) => Write(LogLevel.Error, category, message, ex);

        private static void Write(LogLevel level, string category, string message, Exception ex = null)
        {
            if (!IsEnabled(level))
            {
                return;
            }

            try
            {
                ResolveLogger().Write(DateTime.Now, level, category, message, ex);
            }
            catch (Exception logEx) when (!(logEx is OutOfMemoryException) && !(logEx is StackOverflowException))
            {
            }
        }

        private static void CleanupOldLogs()
        {
            try
            {
                DateTime cutoff = DateTime.UtcNow.AddDays(-RetentionDays);
                foreach (string file in Directory.GetFiles(LogsDirectory, "*.log"))
                {
                    if (File.GetLastWriteTimeUtc(file) < cutoff)
                    {
                        try
                        {
                            File.Delete(file);
                        }
                        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                        {
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
            }
        }

        private static void Archive(string logPath)
        {
            try
            {
                if (File.Exists(logPath))
                {
                    string stamp = File.GetLastWriteTime(logPath).ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                    File.Move(logPath, Path.Combine(LogsDirectory, $"{Path.GetFileNameWithoutExtension(logPath)} {stamp}.log"));
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
            }
        }

        public static void Shutdown()
        {
            lock (Sync)
            {
                MinimumLevel = DefaultMinimumLevel;
                AppLogger previous = Interlocked.Exchange(ref _logger, null);
                try
                {
                    previous?.Dispose();
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException))
                {
                }
            }
        }
    }
}
