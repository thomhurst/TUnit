using TUnit.Core.Interfaces;
using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs.SchedulerRedesign.SharedFixtures;

/// <summary>
/// A shared fixture whose initialization outlasts its users' own [Timeout]. [Timeout] covers the
/// test body only (#4772), so the users wait for initialization, parked or not, and pass.
/// </summary>
public class SlowFixture : IAsyncInitializer
{
    public Task InitializeAsync() => Task.Delay(TimeSpan.FromSeconds(5));
}

public class SlowSharedFixture
{
    [ClassDataSource<SlowFixture>(Shared = SharedType.PerTestSession)]
    public required SlowFixture Fixture { get; init; }

    [Test, Repeat(2), Timeout(2_000)]
    public Task UsesIt(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// Two tests share a fixture, and one waits in its body for the other to start. The other
/// must start once the fixture is ready.
/// </summary>
public class QuickFixture : IAsyncInitializer
{
    public Task InitializeAsync() => Task.Delay(100);
}

[EngineTest(ExpectedResult.Pass)]
[ClassDataSource<QuickFixture>(Shared = SharedType.PerClass)]
public class FixtureRendezvous(QuickFixture fixture)
{
    private static readonly TaskCompletionSource SecondStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Test]
    public async Task WaitsForTheOther()
    {
        _ = fixture;
        await SecondStarted.Task.WaitAsync(TimeSpan.FromMinutes(1));
    }

    [Test]
    public void SignalsItStarted()
    {
        _ = fixture;
        SecondStarted.TrySetResult();
    }
}

/// <summary>
/// Counts initializations and disposals of shared fixtures, so a filtered run can check that
/// each is initialized once and disposed once.
/// </summary>
public class CountedFixture : IAsyncInitializer, IAsyncDisposable
{
    private static int _initialized;
    private static int _disposed;

    public static int Initialized => _initialized;

    public static int Disposed => _disposed;

    public bool IsDisposed { get; private set; }

    public Task InitializeAsync()
    {
        Interlocked.Increment(ref _initialized);
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        IsDisposed = true;
        Interlocked.Increment(ref _disposed);
        return default;
    }
}

/// <summary>
/// A dependent selected alone: its dependency, in a ParallelGroup and holding a session fixture,
/// is pulled in. The fixture is initialized once and still open for the dependent.
/// </summary>
[EngineTest(ExpectedResult.Pass)]
[ParallelGroup("SchedulerRedesign-S4")]
[ClassDataSource<CountedFixture>(Shared = SharedType.PerTestSession)]
public class GroupedDependencyWithFixture(CountedFixture fixture)
{
    [Test]
    public async Task Dependency() => await Assert.That(fixture.IsDisposed).IsFalse();
}

[EngineTest(ExpectedResult.Pass)]
public class FilteredDependent
{
    [ClassDataSource<CountedFixture>(Shared = SharedType.PerTestSession)]
    public required CountedFixture Fixture { get; init; }

    [Test, DependsOn(typeof(GroupedDependencyWithFixture), nameof(GroupedDependencyWithFixture.Dependency))]
    public async Task Dependent()
    {
        await Assert.That(Fixture.IsDisposed).IsFalse();
        await Assert.That(CountedFixture.Initialized).IsEqualTo(1);
    }
}

/// <summary>
/// A dependency on an [Explicit] test that the run did not select: it is pulled in and runs
/// with its class hooks and fixture, once.
/// </summary>
[Explicit]
public class ExplicitDependency
{
    private static int _beforeClass;

    public static int BeforeClassRuns => _beforeClass;

    public static bool Ran { get; private set; }

    [ClassDataSource<ExplicitFixture>(Shared = SharedType.PerClass)]
    public required ExplicitFixture Fixture { get; init; }

    [Before(Class)]
    public static void BeforeClass() => Interlocked.Increment(ref _beforeClass);

    [Test]
    public void Runs() => Ran = true;
}

public class ExplicitFixture : IAsyncInitializer
{
    private static int _initialized;

    public static int Initialized => _initialized;

    public Task InitializeAsync()
    {
        Interlocked.Increment(ref _initialized);
        return Task.CompletedTask;
    }
}

public class DependsOnExplicit
{
    [Test, DependsOn(typeof(ExplicitDependency), nameof(ExplicitDependency.Runs))]
    public async Task Dependent()
    {
        await Assert.That(ExplicitDependency.Ran).IsTrue();
        await Assert.That(ExplicitDependency.BeforeClassRuns).IsEqualTo(1);
        await Assert.That(ExplicitFixture.Initialized).IsEqualTo(1);
    }
}
