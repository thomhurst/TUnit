using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Networks;
using TUnit.Core.Interfaces;

namespace TUnit.Example.Asp.Net.TestProject;

public class DockerNetwork : IAsyncInitializer, IAsyncDisposable
{
    public INetwork Instance { get; } = new NetworkBuilder()
        .WithName($"tunit-{Guid.NewGuid():N}")
        .Build();

    public async ValueTask InitializeAsync(CancellationToken cancellationToken) => await Instance.CreateAsync(cancellationToken);

    public async ValueTask DisposeAsync() => await Instance.DisposeAsync();
}
