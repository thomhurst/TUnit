using TUnit.Core.Interfaces;

namespace TUnit.TestProject.Bugs._1924;

public class DataClass : IAsyncInitializer, IAsyncDisposable
{
    public bool Disposed { get; private set; }

    public ValueTask InitializeAsync(CancellationToken cancellationToken)
    {
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return default(ValueTask);
    }

    public ValueTask DoSomething()
    {
        if (Disposed)
        {
            throw new ObjectDisposedException(nameof(DataClass));
        }

        return default(ValueTask);
    }
}
