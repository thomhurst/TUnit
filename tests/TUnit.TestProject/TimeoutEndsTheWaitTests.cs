using TUnit.TestProject.Attributes;

namespace TUnit.TestProject;

/// <summary>
/// Only the timeout ends the wait in these tests, and then the body ends normally. That is still a timeout.
/// </summary>
[Timeout(200)]
[EngineTest(ExpectedResult.Failure)]
public class TimeoutEndsTheWaitTests
{
    [Test]
    public async Task Caught_Cancellation(CancellationToken cancellationToken)
    {
        try
        {
            await new TaskCompletionSource().Task.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
    }

    [Test]
    public async Task Expected_Cancellation(CancellationToken cancellationToken)
    {
        await Assert.That(() => new TaskCompletionSource().Task.WaitAsync(cancellationToken))
            .Throws<OperationCanceledException>();
    }

    [Test]
    public async Task Linked_Source(CancellationToken cancellationToken)
    {
        using var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        await Assert.That(() => new TaskCompletionSource().Task.WaitAsync(source.Token))
            .Throws<OperationCanceledException>();
    }

    [Test]
    public async Task Callback_Completes_The_Wait(CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource();
        using var registration = cancellationToken.Register(() => completion.TrySetResult());

        await completion.Task;
    }
}
