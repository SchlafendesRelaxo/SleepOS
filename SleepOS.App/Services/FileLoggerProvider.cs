using System.Collections.Concurrent;
using System.IO;
using System.Text;
using Microsoft.Extensions.Logging;

namespace SleepOS.App.Services;

public sealed class FileLoggerProvider : ILoggerProvider
{
    private const long MaxFileSizeBytes = 2 * 1024 * 1024;
    private readonly string _logDirectory;
    private readonly object _writeLock = new();
    private readonly ConcurrentDictionary<string, FileLogger> _loggers = new(StringComparer.Ordinal);
    private bool _disposed;

    public FileLoggerProvider(string? logDirectory = null)
    {
        _logDirectory = logDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SleepOS",
            "logs");
        try
        {
            Directory.CreateDirectory(_logDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Logging gracefully degrades if directory is unwritable.
        }
    }

    public string LogDirectory => _logDirectory;

    public ILogger CreateLogger(string categoryName) =>
        _loggers.GetOrAdd(categoryName, name => new FileLogger(name, WriteLine));

    public void Dispose()
    {
        _disposed = true;
        _loggers.Clear();
    }

    private void WriteLine(string line)
    {
        if (_disposed)
        {
            return;
        }

        lock (_writeLock)
        {
            try
            {
                var path = Path.Combine(_logDirectory, $"sleepos-{DateTime.UtcNow:yyyyMMdd}.log");
                if (File.Exists(path) && new FileInfo(path).Length > MaxFileSizeBytes)
                {
                    var rotated = Path.Combine(_logDirectory, $"sleepos-{DateTime.UtcNow:yyyyMMdd-HHmmss}.log");
                    File.Move(path, rotated, overwrite: true);
                }

                File.AppendAllText(path, line + Environment.NewLine, Encoding.UTF8);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Avoid crashing application flow due to log write failures.
            }
        }
    }

    private sealed class FileLogger(string category, Action<string> write) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var message = formatter(state, exception);
            var shortCategory = category.Contains('.') ? category[(category.LastIndexOf('.') + 1)..] : category;
            var entry = exception is null
                ? $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff}] [{logLevel}] [{shortCategory}] {message}"
                : $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff}] [{logLevel}] [{shortCategory}] {message} | {exception.GetType().Name}: {exception.Message}";
            write(entry);
        }
    }
}
