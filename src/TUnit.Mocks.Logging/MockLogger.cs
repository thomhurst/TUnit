using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using Microsoft.Extensions.Logging;

namespace TUnit.Mocks.Logging;

/// <summary>
/// A mock logger that captures all log entries for verification.
/// Implements <see cref="ILogger"/> directly — no source generation needed.
/// </summary>
public class MockLogger : ILogger
{
    private readonly ConcurrentQueue<LogEntry> _entries = new();
    private readonly ConcurrentQueue<object> _scopes = new();
    private readonly LoggerExternalScopeProvider _scopeProvider = new();
    private volatile LogEntry? _latestEntry;
    private readonly string? _categoryName;

    /// <summary>Creates a new mock logger.</summary>
    public MockLogger(string? categoryName = null)
    {
        _categoryName = categoryName;
    }

    /// <summary>All captured log entries in order.</summary>
    public IReadOnlyList<LogEntry> Entries
    {
        get
        {
            var list = new List<LogEntry>();
            foreach (var entry in _entries)
            {
                list.Add(entry);
            }
            return list;
        }
    }

    /// <summary>The most recently captured log entry, or null if none.</summary>
    public LogEntry? LatestEntry => _latestEntry;

    /// <summary>Raw states passed to BeginScope in the order the scopes were opened.</summary>
    public IReadOnlyList<object> Scopes => _scopes.ToArray();

    /// <inheritdoc />
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        var message = formatter(state, exception);
        Dictionary<string, object?>? properties = null;
        CopyProperties(state, ref properties);
        Dictionary<string, object?>? scope = null;
        _scopeProvider.ForEachScope((scopeState, _) => CopyProperties(scopeState, ref scope), 0);
        var entry = new LogEntry(logLevel, eventId, message, exception, _categoryName,
            AsReadOnly(properties), AsReadOnly(scope));
        _entries.Enqueue(entry);
        _latestEntry = entry;
    }

    /// <inheritdoc />
    public bool IsEnabled(LogLevel logLevel) => true;

    /// <inheritdoc />
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull
    {
        _scopes.Enqueue(state);
        return _scopeProvider.Push(state);
    }

    /// <summary>Clears captured entries and scope history. Active scopes continue to apply to new entries.</summary>
    public void Clear()
    {
        while (_entries.TryDequeue(out _)) { }
        _scopes.Clear();
        _latestEntry = null;
    }

    private static void CopyProperties(object? state, ref Dictionary<string, object?>? destination)
    {
        if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
        {
            foreach (var pair in pairs)
            {
                destination ??= new(StringComparer.Ordinal);
                destination[pair.Key] = pair.Value;
            }
        }
    }

    private static ReadOnlyDictionary<string, object?> AsReadOnly(Dictionary<string, object?>? properties)
        => properties?.AsReadOnly() ?? ReadOnlyDictionary<string, object?>.Empty;
}

/// <summary>
/// A mock logger that captures log entries and provides the typed <see cref="ILogger{T}"/> interface.
/// </summary>
public sealed class MockLogger<TCategoryName> : MockLogger, ILogger<TCategoryName>
{
    /// <summary>Creates a new mock logger for the specified category.</summary>
    public MockLogger() : base(typeof(TCategoryName).FullName ?? typeof(TCategoryName).Name)
    {
    }
}
