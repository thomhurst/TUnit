namespace TUnit.Core;

/// <summary>
/// Describes one completed initialization of a shared fixture.
/// See <see cref="TestSessionContext.FixtureInitializations"/>.
/// </summary>
public sealed class FixtureInitialization
{
    internal FixtureInitialization(Type fixtureType, SharedType shared, bool isEager, DateTimeOffset startTime, TimeSpan duration, Exception? exception)
    {
        FixtureType = fixtureType;
        Shared = shared;
        IsEager = isEager;
        StartTime = startTime;
        Duration = duration;
        Exception = exception;
    }

    /// <summary>The type of the fixture.</summary>
    public Type FixtureType { get; }

    /// <summary>How the fixture is shared across tests.</summary>
    public SharedType Shared { get; }

    /// <summary>
    /// Whether the initialization was started ahead of the tests, because a data source set <c>Eager</c>,
    /// rather than by the first test that needed the fixture.
    /// </summary>
    public bool IsEager { get; }

    /// <summary>When the initialization started.</summary>
    public DateTimeOffset StartTime { get; }

    /// <summary>
    /// How long the fixture's own initializer ran. Fixtures it depends on are initialized before it and
    /// are not included.
    /// </summary>
    public TimeSpan Duration { get; }

    /// <summary>The exception the initializer threw, or <c>null</c> if it succeeded.</summary>
    public Exception? Exception { get; }
}
