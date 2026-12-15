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
[EngineTest(ExpectedResult.Pass)]
public class Repro8096
{
    // Static fields are safe here: the engine test runs this class in its own process.
    internal static int Running;

    private static async Task RunUntilAloneTestIsQueuedAsync()
    {
        Interlocked.Increment(ref Running);
        try
        {
            // Long enough for the dynamic test to be queued while this test runs. Only a broken
            // lock lets the dynamic test start before this ends, so no timing is asserted.
            await Task.Delay(500);
        }
        finally
        {
            Interlocked.Decrement(ref Running);
        }
    }

    [Test] public Task Sibling1() => RunUntilAloneTestIsQueuedAsync();
    [Test] public Task Sibling2() => RunUntilAloneTestIsQueuedAsync();
    [Test] public Task Sibling3() => RunUntilAloneTestIsQueuedAsync();

    [Test]
    public async Task AddsAloneTest()
    {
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
        await Assert.That(Volatile.Read(ref Repro8096.Running))
            .IsEqualTo(0)
            .Because("a global [NotInParallel] test added at run time must not start while other tests run");
    }
}
