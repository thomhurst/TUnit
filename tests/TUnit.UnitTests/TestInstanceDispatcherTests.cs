using TUnit.Core;
using TUnit.Core.Interfaces;

namespace TUnit.UnitTests;

public class TestInstanceDispatcherTests
{
    [Test]
    public async Task ForwardsEachStageOnceIncludingDisposalAfterCancellation()
    {
        var context = TestContext.Current!;
        using var session = new CancellationTokenSource();
        var dispatcher = new RecordingDispatcher(context, session.Token);
        ITestInstanceExecutor executor = dispatcher;
        var fixture = new object();
        var stages = new List<string>();

        async ValueTask Record(string stage)
        {
            await Task.Yield();
            await Assert.That(dispatcher.IsDispatching).IsTrue();
            stages.Add(stage);
        }

        var instance = await executor.CreateTestInstance(context, async () =>
        {
            await Record("create");
            return fixture;
        }, session.Token);
        await executor.SetTestInstanceProperties(context, () => Record("assign"), session.Token);
        await executor.InitializeTestInstance(context, () => Record("initialize"), session.Token);
        session.Cancel();
        await executor.DisposeTestInstance(context, () => Record("dispose"), session.Token);

        await Assert.That(instance).IsSameReferenceAs(fixture);
        await Assert.That(stages).IsEquivalentTo(["create", "assign", "initialize", "dispose"]);
        await Assert.That(dispatcher.Calls).IsEqualTo(4);
    }

    [Test]
    public async Task WaitsForTheActionAndPropagatesItsFailure()
    {
        var context = TestContext.Current!;
        var dispatcher = new RecordingDispatcher(context, CancellationToken.None);
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var failure = new InvalidOperationException("initialization failed");

        var pending = dispatcher.InitializeTestInstance(context, () => new ValueTask(completion.Task), CancellationToken.None);
        var completedEarly = pending.IsCompleted;
        completion.SetException(failure);

        var observed = await Assert.That(async () => await pending).Throws<InvalidOperationException>();
        await Assert.That(observed).IsSameReferenceAs(failure);
        await Assert.That(completedEarly).IsFalse();
    }

    private sealed class RecordingDispatcher(TestContext expectedContext, CancellationToken expectedToken) : TestInstanceDispatcher
    {
        public int Calls { get; private set; }
        public bool IsDispatching { get; private set; }

        public override async ValueTask<T> DispatchAsync<T>(TestContext context, Func<ValueTask<T>> action, CancellationToken cancellationToken)
        {
            await Assert.That(context).IsSameReferenceAs(expectedContext);
            await Assert.That(cancellationToken).IsEqualTo(expectedToken);
            await Assert.That(IsDispatching).IsFalse();
            Calls++;
            IsDispatching = true;
            try
            {
                return await action();
            }
            finally
            {
                IsDispatching = false;
            }
        }
    }
}
