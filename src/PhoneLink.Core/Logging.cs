using System.Collections.Concurrent;
using System.Text;

namespace PhoneLink.Core;

public enum LogLevel { Trace, Debug, Info, Warn, Error }

public sealed record LogEntry(DateTimeOffset Timestamp, LogLevel Level, string Category, string Message)
{
    public override string ToString() =>
        $"[{Timestamp:HH:mm:ss.fff}] [{Level.ToString().ToUpperInvariant()}] [{Category}] {Message}";
}

public interface IPhoneLinkLogger
{
    void Log(LogLevel level, string category, string message);
    IReadOnlyList<LogEntry> Recent { get; }
    event Action<LogEntry>? EntryWritten;
}

public static class LoggerExtensions
{
    public static void Info(this IPhoneLinkLogger log, string category, string message) => log.Log(LogLevel.Info, category, message);
    public static void Warn(this IPhoneLinkLogger log, string category, string message) => log.Log(LogLevel.Warn, category, message);
    public static void Error(this IPhoneLinkLogger log, string category, string message) => log.Log(LogLevel.Error, category, message);
    public static void Debug(this IPhoneLinkLogger log, string category, string message) => log.Log(LogLevel.Debug, category, message);
}

/// <summary>Thread-safe in-memory log with an optional rolling file sink.</summary>
public sealed class PhoneLinkLogger : IPhoneLinkLogger, IDisposable
{
    private const int MaxEntries = 5000;
    private readonly ConcurrentQueue<LogEntry> _entries = new();
    private readonly StreamWriter? _file;
    private readonly object _fileLock = new();

    public PhoneLinkLogger(string? logFilePath = null)
    {
        if (logFilePath is not null)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(logFilePath))!);
                _file = new StreamWriter(new FileStream(logFilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                {
                    AutoFlush = true,
                };
            }
            catch (Exception ex)
            {
                Log(LogLevel.Warn, "Log", $"Cannot open log file '{logFilePath}': {ex.Message}");
            }
        }
    }

    public IReadOnlyList<LogEntry> Recent => _entries.ToArray();

    public event Action<LogEntry>? EntryWritten;

    public void Log(LogLevel level, string category, string message)
    {
        var entry = new LogEntry(DateTimeOffset.Now, level, category, message);
        _entries.Enqueue(entry);
        while (_entries.Count > MaxEntries && _entries.TryDequeue(out _)) { }

        if (_file is not null)
        {
            lock (_fileLock)
            {
                try { _file.WriteLine(entry.ToString()); }
                catch (IOException) { /* disk full or closed; never break the pipeline for logging */ }
            }
        }

        EntryWritten?.Invoke(entry);
    }

    public void Dispose()
    {
        lock (_fileLock)
        {
            _file?.Dispose();
        }
    }
}

/// <summary>Forwards to another logger while prefixing the category (used per-component).</summary>
public sealed class ScopedLogger(IPhoneLinkLogger inner, string category) : IPhoneLinkLogger
{
    public IReadOnlyList<LogEntry> Recent => inner.Recent;
    public event Action<LogEntry>? EntryWritten
    {
        add => inner.EntryWritten += value;
        remove => inner.EntryWritten -= value;
    }

    public void Log(LogLevel level, string categoryName, string message) => inner.Log(level, category, message);
}
