using TUnit.Core.Interfaces;

namespace TUnit.TestProject.Bugs._1939;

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

    public ValueTask CalledOnTestClassDisposal()
    {
        if (Disposed)
        {
            throw new ObjectDisposedException(nameof(DataClass));
        }

        Console.WriteLine(@"This method is called when the test class is disposed");

        return default(ValueTask);
    }
}
