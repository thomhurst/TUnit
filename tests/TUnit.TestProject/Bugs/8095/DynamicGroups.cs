using TUnit.Core.Extensions;
using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._8095.DynamicGroups;

/// <summary>
/// Companion to the https://github.com/thomhurst/TUnit/issues/8095 regression tests.
///
/// Dynamic batches run side by side, but tests in different <c>[ParallelGroup]</c>s must still
/// never overlap: a later batch's group waits for the groups of the batches before it.
/// </summary>
/// <remarks>
/// The first group's test stays until the second group's test starts, which only a broken
/// engine allows, or until the hold ends. The hold only bounds how long an unfixed engine has
/// to show the overlap, so a slow machine cannot make the fixed engine fail.
/// </remarks>
[EngineTest(ExpectedResult.Pass)]
public class Repro8095DynamicGroups
{
    internal static readonly TimeSpan Hold = TimeSpan.FromSeconds(5);

    // Static fields are safe here: the engine test runs this class in its own process.
    internal static volatile bool FirstGroupRunning;
    internal static readonly TaskCompletionSource FirstGroupStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal static readonly TaskCompletionSource SecondGroupStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Test]
    public async Task AddsGroupsInSeparateBatches()
    {
        var context = TestContext.Current!;

        await context.AddDynamicTest(new DynamicTest<Repro8095GroupTarget>
        {
            TestMethod = target => target.FirstGroup(),
            Attributes = [new ParallelGroupAttribute("8095-group-a")]
        });

        // The first group is running, so its batch has been read: the next test is in a later batch.
        await FirstGroupStarted.Task.WaitAsync(TimeSpan.FromMinutes(2));

        await context.AddDynamicTest(new DynamicTest<Repro8095GroupTarget>
        {
            TestMethod = target => target.SecondGroup(),
            Attributes = [new ParallelGroupAttribute("8095-group-b")]
        });
    }
}

public class Repro8095GroupTarget
{
    public async Task FirstGroup()
    {
        Repro8095DynamicGroups.FirstGroupRunning = true;
        try
        {
            Repro8095DynamicGroups.FirstGroupStarted.TrySetResult();
            await Task.WhenAny(Repro8095DynamicGroups.SecondGroupStarted.Task, Task.Delay(Repro8095DynamicGroups.Hold));
        }
        finally
        {
            Repro8095DynamicGroups.FirstGroupRunning = false;
        }
    }

    public async Task SecondGroup()
    {
        var overlapped = Repro8095DynamicGroups.FirstGroupRunning;
        Repro8095DynamicGroups.SecondGroupStarted.TrySetResult();

        await Assert.That(overlapped)
            .IsFalse()
            .Because("tests in different [ParallelGroup]s must not overlap, even when added in separate dynamic batches");
    }
}
