using TUnit.Core;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// What a scope's first test starts for the other tests of that scope: a shared fixture's
/// initialization, or the Before(Class)/Before(Assembly) hooks of a test class or assembly.
/// </summary>
internal interface IScopeOpenings
{
    /// <summary>The opening of the scope once a test has started it, otherwise null.</summary>
    Task? Opening(object scope);

    /// <summary>Completes when the scope's opening ends, also if it starts only later.</summary>
    Task WhenOpeningEnds(object scope);
}

/// <summary>
/// Shared fixtures only: the openings <see cref="ObjectInitializer"/> runs. Classes and
/// assemblies count as open, so nothing waits for their hooks.
/// </summary>
internal sealed class FixtureOpenings : IScopeOpenings
{
    public static FixtureOpenings Instance { get; } = new();

    public Task? Opening(object scope)
        => scope is Type or System.Reflection.Assembly ? Task.CompletedTask : ObjectInitializer.GetInitialization(scope);

    public Task WhenOpeningEnds(object scope)
        => scope is Type or System.Reflection.Assembly ? Task.CompletedTask : ObjectInitializer.WhenInitializationEnds(scope);
}
