using TUnit.Core.Extensions;
using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._8223;

/// <summary>
/// Regression test for https://github.com/thomhurst/TUnit/issues/8223.
///
/// A running test adds a dynamic test and waits for it while a global <c>[NotInParallel]</c>
/// test is queued. The queued test waits for the running one, and used to keep every new test
/// out, so the dynamic test never started.
/// </summary>
/// <remarks>
/// <see cref="Head"/> starts the exclusive test early, through its dependency. Nothing signals
/// that a test is queued, so <see cref="WaitsForDynamicTest"/> gives it a moment first. That
/// delay only decides whether an unfixed engine shows the bug: the fixed engine passes with any timing.
/// The other tests fill the remaining parallel slots, which the engine test limits.
/// </remarks>
[EngineTest(ExpectedResult.Pass)]
public class Repro8223
{
    private static readonly TimeSpan HangTimeout = TimeSpan.FromMinutes(2);

    // Static fields are safe here: the engine test runs this class in its own process.
    private static int _running;
    private static readonly TaskCompletionSource AdderStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static readonly TaskCompletionSource DynamicTestRan = new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Test]
    public async Task WaitsForDynamicTest()
    {
        Interlocked.Increment(ref _running);
        try
        {
            AdderStarted.TrySetResult();
            await Task.Delay(TimeSpan.FromSeconds(2));

            await TestContext.Current!.AddDynamicTest(new DynamicTest<Repro8223DynamicTarget>
            {
                TestMethod = target => target.Signals()
            });

            await DynamicTestRan.Task.WaitAsync(HangTimeout);
        }
        finally
        {
            Interlocked.Decrement(ref _running);
        }
    }

    [Test]
    public Task Head() => AdderStarted.Task.WaitAsync(HangTimeout);

    [Test, NotInParallel, DependsOn(nameof(Head))]
    public async Task Exclusive()
    {
        await Assert.That(Volatile.Read(ref _running)).IsEqualTo(0);
    }

    [Test, DependsOn(nameof(Exclusive))]
    public void DependsOnExclusive()
    {
    }

    [Test, DependsOn(nameof(Head)), Repeat(9)]
    public void QueuesBehindExclusive()
    {
    }

    internal static async Task SignalAsync()
    {
        Interlocked.Increment(ref _running);
        try
        {
            DynamicTestRan.TrySetResult();
            await Task.Yield();
        }
        finally
        {
            Interlocked.Decrement(ref _running);
        }
    }
}

public class Repro8223DynamicTarget
{
    public Task Signals() => Repro8223.SignalAsync();
}
