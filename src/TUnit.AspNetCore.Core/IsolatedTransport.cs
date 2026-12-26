#if NET10_0_OR_GREATER
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;

namespace TUnit.AspNetCore;

// MVC Testing 10 and 11 don't copy the transport in WithWebHostBuilder
// (dotnet/aspnetcore#69655). Keep the framework-specific access here.
internal static class IsolatedTransport<TEntryPoint> where TEntryPoint : class
{
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_useKestrel")]
    internal static extern ref bool UsesKestrel(WebApplicationFactory<TEntryPoint> factory);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_configureKestrelOptions")]
    private static extern ref Action<KestrelServerOptions>? ConfigureOptions(WebApplicationFactory<TEntryPoint> factory);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_configuration")]
    private static extern ref Action<IWebHostBuilder> Configuration(WebApplicationFactory<TEntryPoint> factory);

    internal static void Apply(WebApplicationFactory<TEntryPoint> parent, WebApplicationFactory<TEntryPoint> child)
    {
        if (UsesKestrel(parent))
        {
            // MVC Testing delegates CreateHost (and therefore port selection) to the parent.
            var configureFactory = Configuration(child);
            Configuration(child) = builder =>
            {
                builder.UseUrls("http://127.0.0.1:0");
                configureFactory(builder);
            };
            child.UseKestrel();
            if (ConfigureOptions(parent) is { } configure)
            {
                child.UseKestrel(configure);
            }
            return;
        }

        // Applications already register Kestrel by default. Only an explicit registration
        // inside the factory callbacks should opt the test into a real listener.
        var configureHost = Configuration(child);
        Configuration(child) = builder =>
        {
            ServiceDescriptor? original = null;
            builder.ConfigureServices(services => original = LastServer(services));
            configureHost(builder);
            builder.ConfigureServices(services =>
            {
                var server = LastServer(services);
                if (server != original && server?.ImplementationType?.Assembly == typeof(KestrelServerOptions).Assembly)
                {
                    child.UseKestrel();
                    services.AddSingleton(new BuilderKestrel(server));
                }
            });
        };
    }

    internal static void ConfigureServer(IServiceCollection services)
    {
        if (services.LastOrDefault(s => s.ServiceType == typeof(BuilderKestrel))?.ImplementationInstance is not BuilderKestrel kestrel)
        {
            return;
        }

        // With deferred service registration MVC Testing may have appended TestServer
        // before the builder callbacks ran. Restore the explicit server in that case.
        if (LastServer(services)?.ImplementationFactory is not null)
        {
            services.Add(kestrel.Server);
        }

        services.Configure<KestrelServerOptions>(options => options.Listen(System.Net.IPAddress.Loopback, 0));
    }

    private static ServiceDescriptor? LastServer(IServiceCollection services) =>
        services.LastOrDefault(s => s.ServiceType == typeof(IServer) && !s.IsKeyedService);

    private sealed record BuilderKestrel(ServiceDescriptor Server);
}
#endif
