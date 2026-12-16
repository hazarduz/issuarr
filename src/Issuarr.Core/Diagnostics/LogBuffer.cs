using Microsoft.Extensions.Logging;

namespace Issuarr.Core.Diagnostics;

public record LogEntry(long Id, DateTime Timestamp, string Level, string Category, string Message, string? Exception);

/// <summary>
/// Thread-safe in-memory ring buffer capturing application logs so admins can
/// inspect recent diagnostics right from the System page without SSHing into the host.
/// </summary>
public sealed class LogBuffer(int capacity = 500) : ILoggerProvider
{
    private readonly int _capacity = Math.Max(50, capacity);
    private readonly LinkedList<LogEntry> _entries = new();
    private readonly object _lock = new();
    private long _nextId;

    public ILogger CreateLogger(string categoryName) => new BufferLogger(this, categoryName, ShortCategory(categoryName));

    public void Add(LogLevel level, string category, string message, Exception? exception)
    {
        if (level == LogLevel.None)
        {
            return;
        }

        var entry = new LogEntry(
            Interlocked.Increment(ref _nextId),
            DateTime.UtcNow,
            FormatLevel(level),
            category,
            message,
            exception?.ToString());

        lock (_lock)
        {
            _entries.AddFirst(entry);
            while (_entries.Count > _capacity)
            {
                _entries.RemoveLast();
            }
        }
    }

    public List<LogEntry> Recent(string? level = null, string? search = null, int limit = 200)
    {
        var max = Math.Clamp(limit, 1, _capacity);
        var minRank = LevelRank(level);
        var q = string.IsNullOrWhiteSpace(search) ? null : search.Trim();

        lock (_lock)
        {
            var result = new List<LogEntry>(Math.Min(max, _entries.Count));
            foreach (var entry in _entries)
            {
                if (minRank > 0 && LevelRank(entry.Level) < minRank)
                {
                    continue;
                }

                if (q != null
                    && !entry.Message.Contains(q, StringComparison.OrdinalIgnoreCase)
                    && !entry.Category.Contains(q, StringComparison.OrdinalIgnoreCase)
                    && (entry.Exception == null || !entry.Exception.Contains(q, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                result.Add(entry);
                if (result.Count >= max)
                {
                    break;
                }
            }

            return result;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
        }
    }

    public void Dispose()
    {
    }

    private static string ShortCategory(string category)
    {
        var idx = category.LastIndexOf('.');
        return idx >= 0 && idx < category.Length - 1 ? category[(idx + 1)..] : category;
    }

    private static string FormatLevel(LogLevel level) => level switch
    {
        LogLevel.Trace => "trace",
        LogLevel.Debug => "debug",
        LogLevel.Information => "info",
        LogLevel.Warning => "warning",
        LogLevel.Error => "error",
        LogLevel.Critical => "critical",
        _ => "info",
    };

    private static int LevelRank(string? level) => (level ?? "").ToLowerInvariant() switch
    {
        "trace" => 1,
        "debug" => 2,
        "info" or "information" => 3,
        "warn" or "warning" => 4,
        "error" => 5,
        "critical" or "fatal" => 6,
        _ => 0,
    };

    private sealed class BufferLogger(LogBuffer buffer, string fullCategory, string shortCategory) : ILogger
    {
        private readonly bool _isFramework =
            fullCategory.StartsWith("Microsoft.", StringComparison.Ordinal)
            || fullCategory.StartsWith("System.", StringComparison.Ordinal)
            || fullCategory.StartsWith("FluentMigrator.", StringComparison.Ordinal);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= (_isFramework ? LogLevel.Warning : LogLevel.Information);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            buffer.Add(logLevel, shortCategory, formatter(state, exception), exception);
        }
    }
}
