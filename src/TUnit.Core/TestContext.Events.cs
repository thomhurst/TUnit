using TUnit.Core.Interfaces;

namespace TUnit.Core;

public partial class TestContext
{
    private AsyncEvent<TestContext>? _registrationCleanup;
    private bool _registrationCleanupCompleted;
    private object? _eventsLock;

    internal void RegisterCleanup(Func<ValueTask> cleanup)
    {
        lock (Lock)
        {
            if (_registrationCleanupCompleted)
            {
                throw new InvalidOperationException("Registration cleanup has already started for this test.");
            }
            (_registrationCleanup ??= new()).Add((_, _) => cleanup());
        }
    }

    internal AsyncEvent<TestContext>? TakeRegistrationCleanup()
    {
        lock (Lock)
        {
            _registrationCleanupCompleted = true;
            var cleanup = _registrationCleanup;
            _registrationCleanup = null;
            return cleanup;
        }
    }

    /// <summary>
    /// For internal framework use only. External code should use the Events property which returns ITestEvents.
    /// </summary>
    internal TestContextEvents InternalEvents => _testBuilderContext.Events;

    /// <summary>
    /// The events container if it has been created, otherwise <c>null</c> (no subscribers).
    /// </summary>
    internal TestContextEvents? InternalEventsIfCreated => _testBuilderContext.EventsIfCreated;

    // Code inside a test subscribes through these getters (Events.OnTestEnd?.Add(...)), so each creates its event on
    // first read. Only reading allocates: a test whose code never reads them still allocates nothing.

    /// <inheritdoc/>
    AsyncEvent<TestContext>? ITestEvents.OnDispose => GetOrCreateEvent(static e => e.OnDispose, static (e, created) => e.OnDispose = created);

    /// <inheritdoc/>
    AsyncEvent<TestContext>? ITestEvents.OnTestRegistered => GetOrCreateEvent(static e => e.OnTestRegistered, static (e, created) => e.OnTestRegistered = created);

    /// <inheritdoc/>
    AsyncEvent<TestContext>? ITestEvents.OnInitialize => GetOrCreateEvent(static e => e.OnInitialize, static (e, created) => e.OnInitialize = created);

    /// <inheritdoc/>
    AsyncEvent<TestContext>? ITestEvents.OnTestStart => GetOrCreateEvent(static e => e.OnTestStart, static (e, created) => e.OnTestStart = created);

    /// <inheritdoc/>
    AsyncEvent<TestContext>? ITestEvents.OnTestEnd => GetOrCreateEvent(static e => e.OnTestEnd, static (e, created) => e.OnTestEnd = created);

    /// <inheritdoc/>
    AsyncEvent<TestContext>? ITestEvents.OnTestSkipped => GetOrCreateEvent(static e => e.OnTestSkipped, static (e, created) => e.OnTestSkipped = created);

    /// <inheritdoc/>
    AsyncEvent<(TestContext TestContext, int RetryAttempt)>? ITestEvents.OnTestRetry => GetOrCreateEvent(static e => e.OnTestRetry, static (e, created) => e.OnTestRetry = created);

    // The lock makes concurrent first reads return the same event, so no handler is added to one that is then replaced.
    private AsyncEvent<T> GetOrCreateEvent<T>(Func<TestContextEvents, AsyncEvent<T>?> read, Action<TestContextEvents, AsyncEvent<T>> write)
    {
        var events = InternalEvents;
        if (read(events) is { } existing)
        {
            return existing;
        }

        lock (LazyInitializer.EnsureInitialized(ref _eventsLock)!)
        {
            if (read(events) is { } raced)
            {
                return raced;
            }

            var created = new AsyncEvent<T>();
            write(events, created);
            return created;
        }
    }
}
