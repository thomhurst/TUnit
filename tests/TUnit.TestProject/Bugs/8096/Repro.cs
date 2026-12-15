using TUnit.Core.Extensions;
using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._8096;

/// <summary>
/// Regression test for https://github.com/thomhurst/TUnit/issues/8096.
///
/// The global <c>[NotInParallel]</c> lock stays disabled when the initial tests contain no
/// global <c>[NotInParallel]</c> test, and while disabled it did not count the tests inside
/// it. A dynamic <c>[NotInParallel]</c> test enabled it later and started at once, alongside
/// the tests already running. The dynamic test asserts that no other test is running.
/// </summary>
/// <remarks>
/// The siblings stay inside the lock until the dynamic test starts. A correct lock never lets
/// it start while they are inside, so they also give up after <see cref="Hold"/>; that hold only
/// bounds how long the unfixed engine has to show the bug, and a slow machine cannot make the
/// fixed engine fail. The lock's ordering itself is covered by <c>NotInParallelLockTests</c>.
/// </remarks>
[EngineTest(ExpectedResult.Pass)]
public class Repro8096
{
    private const int SiblingCount = 3;
    private static readonly TimeSpan Hold = TimeSpan.FromSeconds(5);

    // Static fields are safe here: the engine test runs this class in its own process.
    internal static int Running;
    private static int _started;
    private static readonly TaskCompletionSource AllSiblingsRunning = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal static readonly TaskCompletionSource AloneTestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task StayInsideAsync()
    {
        Interlocked.Increment(ref Running);
        try
        {
            if (Interlocked.Increment(ref _started) == SiblingCount)
            {
                AllSiblingsRunning.TrySetResult();
            }

            await Task.WhenAny(AloneTestStarted.Task, Task.Delay(Hold));
        }
        finally
        {
            Interlocked.Decrement(ref Running);
        }
    }

    [Test] public Task Sibling1() => StayInsideAsync();
    [Test] public Task Sibling2() => StayInsideAsync();
    [Test] public Task Sibling3() => StayInsideAsync();

    [Test]
    public async Task AddsAloneTest()
    {
        // Add the dynamic test only once every sibling is inside the lock.
        await AllSiblingsRunning.Task.WaitAsync(TimeSpan.FromMinutes(2));

        await TestContext.Current!.AddDynamicTest(new DynamicTest<Repro8096DynamicTarget>
        {
            TestMethod = target => target.RunsAlone(),
            Attributes = [new NotInParallelAttribute()]
        });
    }
}

public class Repro8096DynamicTarget
{
    public async Task RunsAlone()
    {
        var running = Volatile.Read(ref Repro8096.Running);
        Repro8096.AloneTestStarted.TrySetResult();

        await Assert.That(running)
            .IsEqualTo(0)
            .Because("a global [NotInParallel] test added at run time must not start while other tests run");
    }
}
