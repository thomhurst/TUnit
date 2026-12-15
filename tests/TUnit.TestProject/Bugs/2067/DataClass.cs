using TUnit.Core.Interfaces;

namespace TUnit.TestProject.Bugs._2067;

public class DataClass :
    IAsyncInitializer,
    ITestRegisteredEventReceiver,
    ITestStartEventReceiver,
    ITestEndEventReceiver,
    IAsyncDisposable
{
    public bool IsRegistered { get; set; }
    public bool IsInitialized { get; set; }
    public bool IsStarted { get; set; }
    public bool IsEnded { get; set; }
    public bool IsDisposed { get; private set; }

    public ValueTask InitializeAsync(CancellationToken cancellationToken)
    {
        IsInitialized = true;
        return ValueTask.CompletedTask;
    }

    public ValueTask OnTestRegistered(TestRegisteredContext context)
    {
        IsRegistered = true;
        return default(ValueTask);
    }


    public ValueTask OnTestStart(TestContext beforeTestContext, CancellationToken cancellationToken)
    {
        IsStarted = true;
        return default(ValueTask);
    }


    public ValueTask OnTestEnd(TestContext testContext, CancellationToken cancellationToken)
    {
        IsEnded = true;
        return default(ValueTask);
    }

    public ValueTask DisposeAsync()
    {
        IsDisposed = true;
        return default(ValueTask);
    }

    public int Order => 0;
}
