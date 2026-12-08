using System.Text;
using Microsoft.Extensions.Logging;

namespace VpnClient.Infrastructure.Logging;

/// <summary>
/// Файловый провайдер журнала с ротацией по размеру и вырезанием секретов
/// (ТЗ §13.3). Без сторонних пакетов.
/// </summary>
public sealed partial class RollingFileLoggerProvider : ILoggerProvider
{
    private readonly object _gate = new();
    private readonly string _activePath;
    private readonly string _rolledPathPrefix;
    private readonly long _maxBytes;
    private readonly int _maxRolledFiles;
    private bool _disposed;

    public RollingFileLoggerProvider(string activeLogPath, long maxBytes = 5_000_000, int maxRolledFiles = 5)
    {
        _activePath = activeLogPath;
        _rolledPathPrefix = activeLogPath + ".";
        _maxBytes = maxBytes;
        _maxRolledFiles = maxRolledFiles;
        Directory.CreateDirectory(Path.GetDirectoryName(activeLogPath)!);
    }

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose() => _disposed = true;

    private void Write(string categoryName, LogLevel level, string message)
    {
        var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} [{level.ToString().ToUpperInvariant(),7}] {categoryName}: {message}{Environment.NewLine}";
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                RollIfNeeded();
                File.AppendAllText(_activePath, line, Encoding.UTF8);
            }
            catch (IOException)
            {
                // Журнал не должен ронять приложение.
            }
        }
    }

    private void RollIfNeeded()
    {
        if (!File.Exists(_activePath) || new FileInfo(_activePath).Length < _maxBytes)
        {
            return;
        }

        for (var i = _maxRolledFiles - 1; i >= 1; i--)
        {
            var from = $"{_rolledPathPrefix}{i}";
            var to = $"{_rolledPathPrefix}{i + 1}";
            if (File.Exists(from))
            {
                File.Move(from, to, overwrite: true);
            }
        }

        File.Move(_activePath, $"{_rolledPathPrefix}1", overwrite: true);
        var oldest = $"{_rolledPathPrefix}{_maxRolledFiles}";
        if (File.Exists(oldest))
        {
            File.Delete(oldest);
        }
    }

    private sealed class FileLogger(RollingFileLoggerProvider owner, string categoryName) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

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

            var message = SecretScrubber.Scrub(formatter(state, exception));
            if (exception is not null)
            {
                message += $" | {SecretScrubber.Scrub(exception.Message)}";
            }

            owner.Write(categoryName, logLevel, message);
        }
    }
}
