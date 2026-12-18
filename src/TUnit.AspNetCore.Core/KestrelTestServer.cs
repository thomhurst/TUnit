#if NET8_0
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace TUnit.AspNetCore;

// MVC Testing 8 casts the host's IServer to TestServer unconditionally. Give it
// that shape while running the actual application on the registered Kestrel server.
internal sealed class KestrelTestServer(IServiceProvider services, IServer kestrel, Action<HttpClient> configureClient)
    : TestServer(services, kestrel.Features), IServer
{
    private readonly System.Collections.Concurrent.ConcurrentBag<HttpClient> _clients = [];

    Task IServer.StartAsync<TContext>(IHttpApplication<TContext> application, CancellationToken cancellationToken) =>
        kestrel.StartAsync(application, cancellationToken);

    Task IServer.StopAsync(CancellationToken cancellationToken) => kestrel.StopAsync(cancellationToken);

    void IDisposable.Dispose()
    {
        foreach (var client in _clients)
        {
            client.Dispose();
        }
        base.Dispose();
    }

    internal HttpClient CreateNetworkClient(DelegatingHandler[] handlers)
    {
        // The MVC Testing handlers in the chain own cookie and redirect policy.
        var transport = new HttpClientHandler { AllowAutoRedirect = false };
        if (!OperatingSystem.IsBrowser())
        {
            transport.UseCookies = false;
        }

        HttpMessageHandler chain = transport;
        for (var i = handlers.Length - 1; i >= 0; i--)
        {
            handlers[i].InnerHandler = chain;
            chain = handlers[i];
        }

        var client = new HttpClient(chain);
        _clients.Add(client);
        configureClient(client);
        client.BaseAddress = new Uri(Features.Get<IServerAddressesFeature>()!.Addresses.Last());
        return client;
    }

    internal static void RecordApplicationServer(IServiceCollection services) =>
        services.AddSingleton(new ApplicationServer(LastServer(services)));

    private static ServiceDescriptor? LastServer(IServiceCollection services) =>
        services.LastOrDefault(s => s.ServiceType == typeof(IServer) && !s.IsKeyedService);

    internal static void RecordFactoryServer(IServiceCollection services)
    {
        // Compare registrations on either side of the factory configuration. Even an
        // explicit UseKestrel in the application must leave ordinary tests in memory.
        var server = LastServer(services);
        if (server?.ImplementationType?.Assembly != typeof(KestrelServerOptions).Assembly)
        {
            return;
        }

        var original = services.LastOrDefault(s => s.ServiceType == typeof(ApplicationServer));
        if (original?.ImplementationInstance is ApplicationServer application && application.Server != server)
        {
            services.AddSingleton(new FactoryServer(server));
        }
    }

    internal static void ConfigureServer(IServiceCollection services, Action<HttpClient> configureClient)
    {
        var registration = services.LastOrDefault(s => s.ServiceType == typeof(FactoryServer));
        if (registration?.ImplementationInstance is not FactoryServer factory)
        {
            return;
        }

        services.Configure<KestrelServerOptions>(options => options.Listen(System.Net.IPAddress.Loopback, 0));
        services.AddKeyedSingleton(typeof(IServer), typeof(KestrelTestServer), factory.Server.ImplementationType!);
        services.AddSingleton<IServer>(provider => new KestrelTestServer(provider,
            provider.GetRequiredKeyedService<IServer>(typeof(KestrelTestServer)), configureClient));
    }

    private sealed record ApplicationServer(ServiceDescriptor? Server);
    private sealed record FactoryServer(ServiceDescriptor Server);
}
#endif
