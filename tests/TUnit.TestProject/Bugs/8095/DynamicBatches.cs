using TUnit.Core.Extensions;
using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._8095.DynamicBatches;

/// <summary>
/// Companion to the https://github.com/thomhurst/TUnit/issues/8095 regression tests.
///
/// <c>[NotInParallel("key")]</c> keys are held for the whole session, so a dynamic test that
/// shares a key with a running test waits for it. Its batch must not stop later dynamic
/// batches: here the key holder waits for a dynamic test added after the one that waits for
/// its key.
/// </summary>
[EngineTest(ExpectedResult.Pass)]
[NotInParallel(Key)]
public class Repro8095DynamicBatches
{
    internal const string Key = "8095-dynamic-key";

    // Static fields are safe here: the engine test runs this class in its own process.
    internal static volatile bool KeyHolderRunning;
    internal static readonly TaskCompletionSource FirstBatchRunning = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal static readonly TaskCompletionSource LaterBatchRan = new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Test]
    public async Task HoldsKeyWhileWaitingForALaterBatch()
    {
        KeyHolderRunning = true;
        try
        {
            var context = TestContext.Current!;

            // Added first, so it is in the batch that the next test proves has been read.
            await context.AddDynamicTest(new DynamicTest<Repro8095DynamicTarget>
            {
                TestMethod = target => target.SharesTheKey(),
                Attributes = [new NotInParallelAttribute(Key)]
            });
            await context.AddDynamicTest(new DynamicTest<Repro8095DynamicTarget>
            {
                TestMethod = target => target.SignalsFirstBatch()
            });
            await FirstBatchRunning.Task.WaitAsync(TimeSpan.FromMinutes(2));

            await context.AddDynamicTest(new DynamicTest<Repro8095DynamicTarget>
            {
                TestMethod = target => target.SignalsLaterBatch()
            });

            // Only bounds a hang: the later batch must run while this test holds the key.
            await LaterBatchRan.Task.WaitAsync(TimeSpan.FromMinutes(2));
        }
        finally
        {
            KeyHolderRunning = false;
        }
    }
}

public class Repro8095DynamicTarget
{
    public async Task SharesTheKey()
    {
        await Assert.That(Repro8095DynamicBatches.KeyHolderRunning)
            .IsFalse()
            .Because("a dynamic test must wait for a running test that holds the same [NotInParallel] key");
    }

    public void SignalsFirstBatch() => Repro8095DynamicBatches.FirstBatchRunning.TrySetResult();

    public void SignalsLaterBatch() => Repro8095DynamicBatches.LaterBatchRan.TrySetResult();
}

/// <summary>
/// As <see cref="Repro8095DynamicBatches"/>, but the test from the later batch is in a
/// <c>[ParallelGroup]</c>: the groups of later batches must not wait for an earlier batch
/// without groups, whose test waits for the key holder.
/// </summary>
[EngineTest(ExpectedResult.Pass)]
[NotInParallel(Key)]
public class Repro8095GroupAfterKeyWait
{
    internal const string Key = "8095-dynamic-group-key";

    // Static fields are safe here: the engine test runs this class in its own process.
    internal static volatile bool KeyHolderRunning;
    internal static readonly TaskCompletionSource FirstBatchRunning = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal static readonly TaskCompletionSource GroupRan = new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Test]
    public async Task HoldsKeyWhileWaitingForAGroupInALaterBatch()
    {
        KeyHolderRunning = true;
        try
        {
            var context = TestContext.Current!;

            await context.AddDynamicTest(new DynamicTest<Repro8095GroupAfterKeyWaitTarget>
            {
                TestMethod = target => target.SharesTheKey(),
                Attributes = [new NotInParallelAttribute(Key)]
            });
            await context.AddDynamicTest(new DynamicTest<Repro8095GroupAfterKeyWaitTarget>
            {
                TestMethod = target => target.SignalsFirstBatch()
            });
            await FirstBatchRunning.Task.WaitAsync(TimeSpan.FromMinutes(2));

            await context.AddDynamicTest(new DynamicTest<Repro8095GroupAfterKeyWaitTarget>
            {
                TestMethod = target => target.SignalsFromGroup(),
                Attributes = [new ParallelGroupAttribute("8095-later-group")]
            });

            // Only bounds a hang: the grouped test must run while this test holds the key.
            await GroupRan.Task.WaitAsync(TimeSpan.FromMinutes(2));
        }
        finally
        {
            KeyHolderRunning = false;
        }
    }
}

public class Repro8095GroupAfterKeyWaitTarget
{
    public async Task SharesTheKey()
    {
        await Assert.That(Repro8095GroupAfterKeyWait.KeyHolderRunning)
            .IsFalse()
            .Because("a dynamic test must wait for a running test that holds the same [NotInParallel] key");
    }

    public void SignalsFirstBatch() => Repro8095GroupAfterKeyWait.FirstBatchRunning.TrySetResult();

    public void SignalsFromGroup() => Repro8095GroupAfterKeyWait.GroupRan.TrySetResult();
}
