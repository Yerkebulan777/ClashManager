using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace ClashManager.Logging
{
    public sealed class AppLogger : IDisposable
    {
        private const string DateFormat = "yyyy-MM-dd HH:mm:ss";
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly Dictionary<LogLevel, string> LevelCodes = new Dictionary<LogLevel, string>
        {
            [LogLevel.Trace] = "TRC",
            [LogLevel.Debug] = "DBG",
            [LogLevel.Information] = "INF",
            [LogLevel.Warning] = "WRN",
            [LogLevel.Error] = "ERR",
            [LogLevel.Critical] = "FTL"
        };

        private readonly object _lock = new object();
        private StreamWriter _writer;
        private bool _disposed;

        public string FilePath { get; }

        internal AppLogger(string filePath)
        {
            FilePath = filePath ?? throw new ArgumentNullException(nameof(filePath));
        }

        public void Write(DateTime timestamp, LogLevel level, string category, string message, Exception exception = null)
        {
            if (!LogManager.IsEnabled(level))
            {
                return;
            }

            string code = LevelCodes.TryGetValue(level, out string value) ? value : "DBG";
            string shortCategory = string.IsNullOrEmpty(category) ? "?" : category.Substring(category.LastIndexOf('.') + 1);
            string line = exception == null
                ? $"{timestamp.ToString(DateFormat, CultureInfo.InvariantCulture)} {code} {shortCategory}: {message}"
                : $"{timestamp.ToString(DateFormat, CultureInfo.InvariantCulture)} {code} {shortCategory}: {message}\r\n{exception}";

            Debug.WriteLine(line);
            WriteLine(line);
        }

        private void WriteLine(string line)
        {
            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }

                try
                {
                    if (_writer == null)
                    {
                        _writer = new StreamWriter(FilePath, true, Utf8NoBom) { AutoFlush = true };
                    }

                    _writer.WriteLine(line);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    Debug.WriteLine(ex);
                }
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _writer?.Dispose();
                _writer = null;
            }
        }
    }
}
