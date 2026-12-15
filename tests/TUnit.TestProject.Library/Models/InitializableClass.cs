using TUnit.Core.Interfaces;

namespace TUnit.TestProject.Library.Models;

public class InitializableClass : IAsyncInitializer
{
    public ValueTask InitializeAsync(CancellationToken cancellationToken)
    {
        IsInitialized = true;
        return ValueTask.CompletedTask;
    }

    public bool IsInitialized { get; private set; }
}
