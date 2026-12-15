using TUnit.AspNetCore;
using TUnit.Core.Interfaces;

namespace TUnit.AspNetCore.Tests;

/// <summary>
/// Shared web application factory for integration tests.
/// </summary>
public class TestWebAppFactory : TestWebApplicationFactory<Program>, IAsyncInitializer
{
    public ValueTask InitializeAsync(CancellationToken cancellationToken)
    {
        // Eagerly start the server to catch configuration errors early
        _ = Server;
        return ValueTask.CompletedTask;
    }
}
