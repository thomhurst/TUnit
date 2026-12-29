using System.Collections.Concurrent;
using TUnit.Core.Interfaces;
using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.SlowSharedFixtures;

/// <summary>
/// Fixtures with <c>Eager = true</c> start before the tests that use them.
/// </summary>
/// <remarks>
/// Every test that uses a fixture depends on <see cref="EagerFixtureStartTests"/>, which finishes only once
/// all eager fixtures have started. If the first test that uses a fixture started it, that would never
/// happen and <see cref="EagerFixtureStartTests"/> would time out.
/// </remarks>
internal static class EagerFixtureLog
{
    // Only bounds a hang: a healthy run finishes in milliseconds.
    public static readonly TimeSpan HangTimeout = TimeSpan.FromMinutes(2);

    public static readonly TaskCompletionSource<bool> Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static readonly ConcurrentDictionary<Type, TaskCompletionSource<bool>> Starts = new();

    public static TaskCompletionSource<bool> Started(Type fixture)
        => Starts.GetOrAdd(fixture, static _ => new(TaskCreationOptions.RunContinuationsAsynchronously));
}

public abstract class RecordedFixture : IAsyncInitializer
{
    public int InitializeCount { get; private set; }

    public async Task InitializeAsync()
    {
        InitializeCount++;
        EagerFixtureLog.Started(GetType()).TrySetResult(true);
        await EagerFixtureLog.Release.Task.WaitAsync(EagerFixtureLog.HangTimeout);
    }
}

public class EagerSessionFixture : RecordedFixture;
public class EagerAssemblyFixture : RecordedFixture;
public class EagerClassFixture : RecordedFixture;
public class EagerKeyedFixture : RecordedFixture;
public class EagerPropertyFixture : RecordedFixture;
public class LazyFixture : RecordedFixture;
public class ExplicitOnlyFixture : RecordedFixture;
public class SkippedOnlyFixture : RecordedFixture;

[EngineTest(ExpectedResult.Pass)]
public class EagerFixtureStartTests
{
    [Test]
    public async Task EagerFixturesStartBeforeTheirTests()
    {
        await Task.WhenAll(
            EagerFixtureLog.Started(typeof(EagerSessionFixture)).Task,
            EagerFixtureLog.Started(typeof(EagerAssemblyFixture)).Task,
            EagerFixtureLog.Started(typeof(EagerClassFixture)).Task,
            EagerFixtureLog.Started(typeof(EagerKeyedFixture)).Task,
            EagerFixtureLog.Started(typeof(EagerPropertyFixture)).Task).WaitAsync(EagerFixtureLog.HangTimeout);

        await Assert.That(EagerFixtureLog.Started(typeof(LazyFixture)).Task.IsCompleted).IsFalse();

        EagerFixtureLog.Release.SetResult(true);
    }
}

[EngineTest(ExpectedResult.Pass)]
[ClassDataSource<EagerSessionFixture>(Shared = SharedType.PerTestSession, Eager = true)]
[DependsOn(typeof(EagerFixtureStartTests))]
public class EagerFixtureTests(EagerSessionFixture session)
{
    [ClassDataSource<EagerPropertyFixture>(Shared = SharedType.PerTestSession, Eager = true)]
    public required EagerPropertyFixture Property { get; init; }

    [Test, Repeat(2)]
    [ClassDataSource<EagerAssemblyFixture, EagerClassFixture, EagerKeyedFixture>(
        Shared = [SharedType.PerAssembly, SharedType.PerClass, SharedType.Keyed],
        Keys = ["", "", "eager"],
        Eager = true)]
    public async Task TestsWaitForTheFixturesThatAlreadyStarted(EagerAssemblyFixture assembly, EagerClassFixture @class, EagerKeyedFixture keyed)
    {
        await Assert.That(session.InitializeCount).IsEqualTo(1);
        await Assert.That(Property.InitializeCount).IsEqualTo(1);
        await Assert.That(assembly.InitializeCount).IsEqualTo(1);
        await Assert.That(@class.InitializeCount).IsEqualTo(1);
        await Assert.That(keyed.InitializeCount).IsEqualTo(1);

        var initializations = TestSessionContext.Current!.FixtureInitializations;
        foreach (var fixture in new object[] { session, Property, assembly, @class, keyed })
        {
            var initialization = initializations.Single(x => x.FixtureType == fixture.GetType());
            await Assert.That(initialization.IsEager).IsTrue();
            await Assert.That(initialization.Exception).IsNull();
        }
    }

    [Test]
    [ClassDataSource<LazyFixture>(Shared = SharedType.PerTestSession)]
    public async Task OtherFixturesStartWithTheirFirstTest(LazyFixture fixture)
    {
        await Assert.That(fixture.InitializeCount).IsEqualTo(1);
        await Assert.That(TestSessionContext.Current!.FixtureInitializations.Single(x => x.FixtureType == typeof(LazyFixture)).IsEager).IsFalse();
    }

    [Test]
    public async Task FixturesOfTestsThatDoNotRunDoNotStart()
    {
        await Assert.That(EagerFixtureLog.Started(typeof(ExplicitOnlyFixture)).Task.IsCompleted).IsFalse();
        await Assert.That(EagerFixtureLog.Started(typeof(SkippedOnlyFixture)).Task.IsCompleted).IsFalse();
    }
}

public class EagerFixtureExcludedTests
{
    [Test, Explicit]
    [ClassDataSource<ExplicitOnlyFixture>(Shared = SharedType.PerTestSession, Eager = true)]
    public void Explicit(ExplicitOnlyFixture fixture)
    {
    }

    [Test, Skip("Its fixture must not start.")]
    [ClassDataSource<SkippedOnlyFixture>(Shared = SharedType.PerTestSession, Eager = true)]
    public void Skipped(SkippedOnlyFixture fixture)
    {
    }
}
