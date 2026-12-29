using System;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace WebRadio.Infrastructure.Logging
{
    public sealed class FileLoggerProvider : ILoggerProvider
    {
        private readonly object _sync = new object();
        private readonly string _path;
        private const long MaxLogBytes = 5 * 1024 * 1024;

        public FileLoggerProvider(string path)
        {
            _path = path ?? throw new ArgumentNullException(nameof(path));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
        }

        public ILogger CreateLogger(string categoryName)
        {
            return new FileLogger(categoryName, _path, _sync);
        }

        public void Dispose()
        {
        }

        private sealed class FileLogger : ILogger
        {
            private readonly string _category;
            private readonly string _path;
            private readonly object _sync;

            public FileLogger(string category, string path, object sync)
            {
                _category = category;
                _path = path;
                _sync = sync;
            }

            public IDisposable BeginScope<TState>(TState state)
            {
                return NullScope.Instance;
            }

            public bool IsEnabled(LogLevel logLevel)
            {
                return logLevel >= LogLevel.Information;
            }

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
            {
                if (!IsEnabled(logLevel) || formatter == null)
                {
                    return;
                }

                var line = $"{DateTimeOffset.Now:O} [{logLevel}] {_category}: {formatter(state, exception)}";
                if (exception != null)
                {
                    line += Environment.NewLine + exception;
                }
                line = Regex.Replace(line, @"https?://\S+", "[URL скрыт]", RegexOptions.IgnoreCase);

                lock (_sync)
                {
                    try
                    {
                        if (File.Exists(_path) && new FileInfo(_path).Length >= MaxLogBytes)
                        {
                            File.Copy(_path, _path + ".1", true);
                            File.WriteAllText(_path, "");
                        }
                        File.AppendAllText(_path, line + Environment.NewLine);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new NullScope();
            public void Dispose() { }
        }
    }
}
