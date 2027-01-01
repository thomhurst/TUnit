using TUnit.Core.Interfaces;

namespace TUnit.Core;

/// <summary>
/// Test context events container. Registration, start and skipped handler failures propagate
/// and stop the remaining handlers. End handler failures are collected with teardown failures.
/// </summary>
public class TestContextEvents : ITestEvents
{
    internal TestContextEvents Clone() => new()
    {
        DataRowScopes = DataRowScopes?.Clone(),
        _injectedDataSources = CloneInjectedDataSources(),
        OnDispose = OnDispose?.Clone(),
        OnTestRegistered = OnTestRegistered?.Clone(),
        OnInitialize = OnInitialize?.Clone(),
        OnTestStart = OnTestStart?.Clone(),
        OnTestEnd = OnTestEnd?.Clone(),
        OnTestSkipped = OnTestSkipped?.Clone(),
        OnTestRetry = OnTestRetry?.Clone()
    };

    private object? _scopeLock;

    // Used only during a static fixture's injection. Do not copy to other contexts.
    internal Action<object, object, bool>? StaticPropertyResolved { get; set; }
    internal Action<object, object?, string, Type, Func<object, object?>?>? StaticPropertyAssigning { get; set; }
    internal Action<object, object?>? StaticPropertyAssigned { get; set; }
    internal Func<IDisposable?>? HoldStaticRead { get; set; }
    internal Action<object, string>? StaticPropertyReading { get; set; }
    internal Action<object, object?>? StaticPropertyRead { get; set; }
    internal Action<object>? StaticInjectionFailed { get; set; }
    internal Func<object, CancellationToken, Task>? StaticDiscovery { get; set; }

    internal void AddDataRowScopes(DataRowScopeCollection scopes)
    {
        lock (LazyInitializer.EnsureInitialized(ref _scopeLock)!)
        {
            GetOrCreateDataRowScopes().AddRange(scopes);
        }
    }

    internal DataRowScopeCollection? DetachDataRowScopes()
    {
        lock (LazyInitializer.EnsureInitialized(ref _scopeLock)!)
        {
            var scopes = DataRowScopes;
            DataRowScopes = null;
            return scopes;
        }
    }

    // Source row/enumeration contexts have finished registering cleanup before transfer.
    // Only the destination may be receiving concurrent factory registrations here.
    internal void AddCleanupFrom(TestContextEvents source)
    {
        if (source.DataRowScopes is { } scopes)
            AddDataRowScopes(scopes);
        if (source.InjectedDataSources is { Count: > 0 } injectedDataSources)
        {
            for (var i = 0; i < injectedDataSources.Count; i++)
            {
                AddInjectedDataSource(injectedDataSources[i]);
            }
        }
        if (source.OnDispose is { } onDispose)
        {
            lock (LazyInitializer.EnsureInitialized(ref _scopeLock)!)
            {
                (OnDispose ??= new()).AddMissingFrom(onDispose);
            }
        }
    }

    private List<object>? _injectedDataSources;

    internal IReadOnlyList<object>? InjectedDataSources => Volatile.Read(ref _injectedDataSources);

    internal void AddInjectedDataSource(object dataSource)
    {
        lock (LazyInitializer.EnsureInitialized(ref _scopeLock)!)
        {
            var list = _injectedDataSources;
            if (list is null)
            {
                _injectedDataSources = [dataSource];
                return;
            }

            for (var i = 0; i < list.Count; i++)
            {
                if (ReferenceEquals(list[i], dataSource))
                {
                    return;
                }
            }

            list.Add(dataSource);
        }
    }

    // Only for a finished test: its objects were tracked from this list and are already untracked.
    internal void ReleaseInjectedDataSources()
    {
        if (Volatile.Read(ref _injectedDataSources) is null)
        {
            return;
        }

        lock (LazyInitializer.EnsureInitialized(ref _scopeLock)!)
        {
            _injectedDataSources = null;
        }
    }

    private List<object>? CloneInjectedDataSources()
    {
        if (Volatile.Read(ref _injectedDataSources) is null)
        {
            return null;
        }

        lock (LazyInitializer.EnsureInitialized(ref _scopeLock)!)
        {
            return _injectedDataSources is { Count: > 0 } list ? [.. list] : null;
        }
    }

    private DataRowScopeCollection? _dataRowScopes;

    internal DataRowScopeCollection GetOrCreateDataRowScopes()
    {
        lock (LazyInitializer.EnsureInitialized(ref _scopeLock)!)
        {
            return _dataRowScopes ??= new();
        }
    }

    // Clones share once-only scope owners while keeping row ownership collections isolated.
    internal DataRowScopeCollection? DataRowScopes
    {
        get => Volatile.Read(ref _dataRowScopes);
        set
        {
            lock (LazyInitializer.EnsureInitialized(ref _scopeLock)!)
            {
                Volatile.Write(ref _dataRowScopes, value);
            }
        }
    }

    public AsyncEvent<TestContext>? OnDispose { get; set; }
    public AsyncEvent<TestContext>? OnTestRegistered { get; set; }
    public AsyncEvent<TestContext>? OnInitialize { get; set; }
    // Delegate subscribers run once in the late stage, after early-stage receivers.
    public AsyncEvent<TestContext>? OnTestStart { get; set; }
    public AsyncEvent<TestContext>? OnTestEnd { get; set; }
    public AsyncEvent<TestContext>? OnTestSkipped { get; set; }
    /// <summary>
    /// Gets or sets handlers invoked before a retry, after backoff and cancellation checks.
    /// The retry attempt is one-based. A handler failure aborts retry processing;
    /// an accepted cancellation is preserved as a cancelled result.
    /// </summary>
    public AsyncEvent<(TestContext TestContext, int RetryAttempt)>? OnTestRetry { get; set; }
}
