using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace ClashManager.Logging
{
    public static class LogManager
    {
        private const int RetentionDays = 3;
        private const string DateFormat = "yyyy-MM-dd HH:mm:ss";
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        // Per-user ClashManager folder (Logs, Templates).
        public static readonly string AppDataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "ClashManager");
        private static readonly string LogsDirectory = Path.Combine(AppDataDirectory, "Logs");
        private static readonly object Sync = new object();
        private static StreamWriter _writer;

        // Conditional drops the call, and the interpolated message built for it, from Release builds.
        [System.Diagnostics.Conditional("DEBUG")]
        public static void Debug(string category, string message)
        {
            Write("DBG", category, message);
        }

        public static void Info(string category, string message) => Write("INF", category, message);

        public static void Warn(string category, string message, Exception ex = null) => Write("WRN", category, message, ex);

        public static void Error(string category, string message, Exception ex = null) => Write("ERR", category, message, ex);

        private static void Write(string code, string category, string message, Exception ex = null)
        {
            string shortCategory = string.IsNullOrEmpty(category) ? "?" : category.Substring(category.LastIndexOf('.') + 1);
            string timestamp = DateTime.Now.ToString(DateFormat, CultureInfo.InvariantCulture);
            string line = ex == null
                ? $"{timestamp} {code} {shortCategory}: {message}"
                : $"{timestamp} {code} {shortCategory}: {message}\r\n{ex}";

            System.Diagnostics.Debug.WriteLine(line);

            lock (Sync)
            {
                try
                {
                    if (_writer == null)
                    {
                        _writer = OpenWriter();
                    }

                    _writer.WriteLine(line);
                }
                catch (Exception logEx) when (!(logEx is OutOfMemoryException) && !(logEx is StackOverflowException))
                {
                    System.Diagnostics.Debug.WriteLine(logEx);
                }
            }
        }

        private static StreamWriter OpenWriter()
        {
            Directory.CreateDirectory(LogsDirectory);
            CleanupOldLogs();

            string logPath;
            using (Process process = Process.GetCurrentProcess())
            {
                logPath = Path.Combine(LogsDirectory, $"ClashManager pid-{process.Id}.log");
            }

            if (File.Exists(logPath))
            {
                try
                {
                    string stamp = File.GetLastWriteTime(logPath).ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                    File.Move(logPath, Path.Combine(LogsDirectory, $"{Path.GetFileNameWithoutExtension(logPath)} {stamp}.log"));
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                }
            }

            return new StreamWriter(logPath, true, Utf8NoBom) { AutoFlush = true };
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

        public static void Shutdown()
        {
            lock (Sync)
            {
                try
                {
                    _writer?.Dispose();
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException))
                {
                }
                finally
                {
                    _writer = null;
                }
            }
        }
    }
}
