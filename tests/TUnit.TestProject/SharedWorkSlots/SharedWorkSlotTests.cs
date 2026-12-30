using TUnit.Core.Interfaces;

namespace TUnit.TestProject.SharedWorkSlots;

/// <summary>
/// Tests that wait for a shared fixture, or for a <c>[Before(Class)]</c> hook, that another test
/// is running must not keep unrelated tests from starting.
/// </summary>
/// <remarks>
/// The fixture and the hook finish only once an unrelated test has run. There are more tests
/// waiting for each than there are parallel slots, which the engine test limits.
/// <para>
/// Only the engine test for this namespace runs these, so they have no [EngineTest] attribute. The test that
/// starts the fixture and the one that starts the hook each keep a slot, so with two slots or fewer the
/// unrelated test could never run. The run of all passing tests can have as few as that.
/// </para>
/// </remarks>
internal static class UnrelatedTestSignal
{
    // Only bounds a hang: a healthy run finishes in milliseconds.
    private static readonly TimeSpan HangTimeout = TimeSpan.FromMinutes(2);

    private static readonly TaskCompletionSource<bool> Ran = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static void Set() => Ran.TrySetResult(true);

    public static Task WaitAsync() => Ran.Task.WaitAsync(HangTimeout);
}

public class SlowSharedFixture : IAsyncInitializer
{
    public bool IsInitialized { get; private set; }

    public async Task InitializeAsync()
    {
        await UnrelatedTestSignal.WaitAsync();
        IsInitialized = true;
    }
}

[ClassDataSource<SlowSharedFixture>(Shared = SharedType.PerTestSession)]
public class SharedWorkSlotFixtureTests(SlowSharedFixture fixture)
{
    [Test, Repeat(39)]
    public async Task UsesTheFixture()
    {
        await Assert.That(fixture.IsInitialized).IsTrue();
    }
}

public class SharedWorkSlotHookTests
{
    private static bool _hookRan;

    [Before(Class)]
    public static async Task SlowHook()
    {
        await UnrelatedTestSignal.WaitAsync();
        _hookRan = true;
    }

    [Test, Repeat(39)]
    public async Task NeedsTheHook()
    {
        await Assert.That(_hookRan).IsTrue();
    }
}

public class SharedWorkSlotUnrelatedTests
{
    [Test]
    public void Runs() => UnrelatedTestSignal.Set();
}
