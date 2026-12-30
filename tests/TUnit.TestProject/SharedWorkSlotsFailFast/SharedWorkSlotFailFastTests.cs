using TUnit.Core.Interfaces;

namespace TUnit.TestProject.SharedWorkSlotsFailFast;

/// <summary>
/// Run with --fail-fast and four slots. Every waiting test is constructed, and all but the ones that
/// still hold a slot have given theirs back, when the failing test cancels the run.
/// </summary>
/// <remarks>
/// Only the engine test for this namespace runs these, so they have no [EngineTest] attribute: with one
/// slot the failing test would wait for tests that cannot start.
/// </remarks>
internal static class WaitingTests
{
    public const int Count = 40;

    // Only bounds a hang: a healthy run finishes in milliseconds.
    private static readonly TimeSpan HangTimeout = TimeSpan.FromMinutes(2);

    private static readonly TaskCompletionSource<bool> AllConstructed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static int _constructed;
    private static int _afterHooks;

    public static int AfterHooks => Volatile.Read(ref _afterHooks);

    public static void Constructed()
    {
        if (Interlocked.Increment(ref _constructed) == Count)
        {
            AllConstructed.TrySetResult(true);
        }
    }

    public static void AfterHookRan() => Interlocked.Increment(ref _afterHooks);

    public static Task WaitUntilConstructedAsync() => AllConstructed.Task.WaitAsync(HangTimeout);
}

public class NeverReadyFixture : IAsyncInitializer
{
    public Task InitializeAsync() => new TaskCompletionSource<bool>().Task;
}

public class SharedWorkSlotFailFastWaitingTests
{
    public SharedWorkSlotFailFastWaitingTests() => WaitingTests.Constructed();

    [ClassDataSource<NeverReadyFixture>(Shared = SharedType.PerTestSession)]
    public required NeverReadyFixture Fixture { get; init; }

    [After(Test)]
    public void AfterTest() => WaitingTests.AfterHookRan();

    [Test, Repeat(WaitingTests.Count - 1)]
    public void Waits()
    {
    }
}

public class SharedWorkSlotFailFastFailingTests
{
    [Test]
    public async Task Fails()
    {
        await WaitingTests.WaitUntilConstructedAsync();
        throw new InvalidOperationException("Intentional failure to trigger fail-fast");
    }

    [After(TestSession)]
    public static async Task WriteAfterHookCount()
    {
        if (Environment.GetEnvironmentVariable("TUNIT_SHARED_WORK_AFTER_HOOKS_PATH") is { Length: > 0 } path)
        {
            await File.WriteAllTextAsync(path, WaitingTests.AfterHooks.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }
}
