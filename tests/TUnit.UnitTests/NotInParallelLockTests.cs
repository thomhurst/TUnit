using TUnit.Engine.Scheduling;

namespace TUnit.UnitTests;

/// <summary>
/// #8096: a dynamic batch can enable the lock while tests that entered it disabled are still
/// running. A global [NotInParallel] writer must wait for them as it waits for counted readers.
/// </summary>
public class NotInParallelLockTests
{
    private static readonly TimeSpan HangTimeout = TimeSpan.FromMinutes(2);

    [Test]
    public async Task Writer_AfterEnable_WaitsForReaderThatEnteredWhileDisabled()
    {
        using var notInParallel = new NotInParallelLock();
        var reader = await notInParallel.EnterAsync(exclusive: false, CancellationToken.None);

        notInParallel.Enable();
        var writer = notInParallel.EnterAsync(exclusive: true, CancellationToken.None).AsTask();

        await Assert.That(writer.IsCompleted).IsFalse();

        reader.Dispose();
        using var writerScope = await writer.WaitAsync(HangTimeout);
    }

    [Test]
    public async Task Writer_AfterEnable_WaitsForEveryReaderThatEnteredWhileDisabled()
    {
        using var notInParallel = new NotInParallelLock();
        var first = await notInParallel.EnterAsync(exclusive: false, CancellationToken.None);
        var second = await notInParallel.EnterAsync(exclusive: false, CancellationToken.None);

        notInParallel.Enable();
        var writer = notInParallel.EnterAsync(exclusive: true, CancellationToken.None).AsTask();

        first.Dispose();
        await Assert.That(writer.IsCompleted).IsFalse();

        second.Dispose();
        using var writerScope = await writer.WaitAsync(HangTimeout);
    }

    [Test]
    public async Task Writer_WithNoReaders_EntersAtOnce()
    {
        using var notInParallel = new NotInParallelLock();
        var reader = await notInParallel.EnterAsync(exclusive: false, CancellationToken.None);
        reader.Dispose();

        notInParallel.Enable();
        var writer = notInParallel.EnterAsync(exclusive: true, CancellationToken.None);

        await Assert.That(writer.IsCompleted).IsTrue();
        (await writer).Dispose();
    }

    [Test]
    public async Task Reader_AfterEnable_QueuesBehindWriterDrainingUnlockedReaders()
    {
        using var notInParallel = new NotInParallelLock();
        var early = await notInParallel.EnterAsync(exclusive: false, CancellationToken.None);

        notInParallel.Enable();
        var writer = notInParallel.EnterAsync(exclusive: true, CancellationToken.None).AsTask();
        var late = notInParallel.EnterAsync(exclusive: false, CancellationToken.None).AsTask();

        await Assert.That(late.IsCompleted).IsFalse();

        early.Dispose();
        var writerScope = await writer.WaitAsync(HangTimeout);
        await Assert.That(late.IsCompleted).IsFalse();

        writerScope.Dispose();
        (await late.WaitAsync(HangTimeout)).Dispose();
    }

    [Test]
    public async Task CancelledWriter_LeavesTheLockUsable()
    {
        using var notInParallel = new NotInParallelLock();
        var reader = await notInParallel.EnterAsync(exclusive: false, CancellationToken.None);
        notInParallel.Enable();

        using var cts = new CancellationTokenSource();
        var cancelled = notInParallel.EnterAsync(exclusive: true, cts.Token).AsTask();
        cts.Cancel();
        await Assert.That(async () => await cancelled.WaitAsync(HangTimeout)).Throws<OperationCanceledException>();

        var writer = notInParallel.EnterAsync(exclusive: true, CancellationToken.None).AsTask();
        await Assert.That(writer.IsCompleted).IsFalse();

        reader.Dispose();
        (await writer.WaitAsync(HangTimeout)).Dispose();
    }

    // #8223: a running test can wait for a dynamic test it added, so a queued writer must not
    // keep that test out. The writer still waits for both.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ReaderAddedByRunningTest_JoinsAheadOfQueuedWriter(bool enabledBeforeAdder)
    {
        using var notInParallel = new NotInParallelLock();
        if (enabledBeforeAdder)
        {
            notInParallel.Enable();
        }

        var adder = TestRunnerTests.CreateTest("adder");
        var adderScope = await notInParallel.EnterAsync(exclusive: false, CancellationToken.None);
        adder.IsInsideSharedLock = true;
        notInParallel.Enable();
        var writer = notInParallel.EnterAsync(exclusive: true, CancellationToken.None).AsTask();

        var added = notInParallel.EnterAsync(exclusive: false, CancellationToken.None, adder);
        await Assert.That(added.IsCompleted).IsTrue();

        adder.IsInsideSharedLock = false;
        adderScope.Dispose();
        await Assert.That(writer.IsCompleted).IsFalse();

        (await added).Dispose();
        (await writer.WaitAsync(HangTimeout)).Dispose();
    }

    [Test]
    public async Task ReaderAddedByRunningTest_DoesNotEnterACancelledRun()
    {
        using var notInParallel = new NotInParallelLock();
        notInParallel.Enable();
        var adder = TestRunnerTests.CreateTest("adder-of-cancelled");
        using var adderScope = await notInParallel.EnterAsync(exclusive: false, CancellationToken.None);
        adder.IsInsideSharedLock = true;

        var added = notInParallel.EnterAsync(exclusive: false, new CancellationToken(canceled: true), adder).AsTask();

        await Assert.That(async () => await added.WaitAsync(HangTimeout)).Throws<OperationCanceledException>();
    }

    [Test]
    public async Task ReaderAddedByFinishedTest_QueuesBehindWriter()
    {
        using var notInParallel = new NotInParallelLock();
        notInParallel.Enable();
        var writerScope = await notInParallel.EnterAsync(exclusive: true, CancellationToken.None);

        var added = notInParallel.EnterAsync(exclusive: false, CancellationToken.None, TestRunnerTests.CreateTest("finished")).AsTask();
        await Assert.That(added.IsCompleted).IsFalse();

        writerScope.Dispose();
        (await added.WaitAsync(HangTimeout)).Dispose();
    }

    [Test]
    public async Task ExclusiveWhileDisabled_DoesNotWait()
    {
        using var notInParallel = new NotInParallelLock();
        var reader = await notInParallel.EnterAsync(exclusive: false, CancellationToken.None);

        var writer = notInParallel.EnterAsync(exclusive: true, CancellationToken.None);

        await Assert.That(writer.IsCompleted).IsTrue();
        (await writer).Dispose();
        reader.Dispose();
    }
}
