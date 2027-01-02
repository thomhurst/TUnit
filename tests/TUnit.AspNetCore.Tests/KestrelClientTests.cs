using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace TUnit.AspNetCore.Tests;

#if NET10_0_OR_GREATER
public class FactoryKestrelTests : WebApplicationTest<FactoryKestrelTests.KestrelFactory, Program>
{
    public class KestrelFactory : TestWebApplicationFactory<Program>
    {
        public KestrelFactory() => UseKestrel(0);
    }

    [Test]
    public async Task ClientsTargetTheirOwnHost()
    {
        var other = await CreateFactoryAsync();
        await KestrelClientChecks.CheckPairAsync(Factory, other);
    }
}

public class DynamicKestrelTests : WebApplicationTest<DynamicKestrelTests.KestrelFactory, Program>
{
    public class KestrelFactory : TestWebApplicationFactory<Program>
    {
        public KestrelFactory() => UseKestrel();
    }

    [Test]
    public async Task ClientWithSeparateOptionsTargetsTheListener()
    {
        using var client = Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await KestrelClientChecks.CheckAsync(Factory, client);
    }

    [Test]
    public async Task ParameterlessKestrelUsesIndependentListeners()
    {
        var other = await CreateFactoryAsync();
        await KestrelClientChecks.CheckPairAsync(Factory, other);
    }
}

public class ConfiguredKestrelTests : WebApplicationTest<ConfiguredKestrelTests.KestrelFactory, Program>
{
    public class KestrelFactory : TestWebApplicationFactory<Program>
    {
        public KestrelFactory() => UseKestrel(options => options.Listen(System.Net.IPAddress.Loopback, 0));

        protected override void ConfigureClient(HttpClient client)
        {
            base.ConfigureClient(client);
            client.DefaultRequestHeaders.Add("X-Configured", "yes");
        }
    }

    [Test]
    public async Task DefaultClientUsesIsolatedAddressAndParentCustomization()
    {
        using var client = Factory.CreateDefaultClient();
        await KestrelClientChecks.CheckAsync(Factory, client);
        await Assert.That(await client.GetStringAsync("/echo-headers")).Contains("X-Configured: yes");
    }
}
#endif

public class BuilderKestrelTests : WebApplicationTest<BuilderKestrelTests.KestrelFactory, Program>
{
    public class KestrelFactory : TestWebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseKestrel();
        }
    }

    [Test]
    public async Task ClientFollowsRedirectToAnotherListener()
    {
        using var client = Factory.CreateClient();
        await KestrelClientChecks.CheckAsync(Factory, client);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var destination = builder.Build();
        destination.MapGet("/", () => "external");
        await destination.StartAsync();

        await Assert.That(await client.GetStringAsync("/external-redirect?port=" + new Uri(destination.Urls.Single()).Port))
            .IsEqualTo("external");
    }

    [Test]
    public async Task ClientWithSeparateOptionsTargetsTheListener()
    {
        // The first client starts the host, so nothing has set the listener's address before it.
        using var client = Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        await KestrelClientChecks.CheckAsync(Factory, client);
        await ClientOptionsTests.AssertCookieRoundTrip(client, expected: "<none>");
        using var response = await client.GetAsync("/redirect");
        await Assert.That(response.StatusCode).IsEqualTo(System.Net.HttpStatusCode.Redirect);
    }

    [Test]
    public async Task ClientWithSeparateOptionsKeepsAnExplicitAddress()
    {
        var address = new Uri("http://tunit.test/");
        using var client = Factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = address });
        await Assert.That(client.BaseAddress).IsEqualTo(address);
    }
}

public class DefaultTransportTests : WebApplicationTest<TestWebAppFactory, Program>
{
    [Test]
    public async Task DefaultFactoryStillUsesTestServer()
    {
        await Assert.That(Services.GetRequiredService<IServer>()).IsTypeOf<TestServer>();
        using var client = Factory.CreateClient();
        await Assert.That(await client.GetStringAsync("/ping")).IsEqualTo("pong");
    }
}

internal static class KestrelClientChecks
{
#if NET10_0_OR_GREATER
    internal static async Task CheckPairAsync(TracedWebApplicationFactory<Program> factory,
        TracedWebApplicationFactory<Program> other)
    {
        using var first = factory.CreateClient();
        using var second = other.CreateClient();
        await Assert.That(first.BaseAddress).IsNotEqualTo(second.BaseAddress);
        await CheckAsync(factory, first);
        await CheckAsync(other, second);
    }
#endif

    internal static async Task CheckAsync(TracedWebApplicationFactory<Program> factory, HttpClient client)
    {
        var server = factory.Services.GetRequiredService<IServer>();
        var addresses = server.Features.Get<IServerAddressesFeature>()!.Addresses;
        await Assert.That(addresses).Count().IsEqualTo(1);
        var address = addresses.Single();
        await Assert.That(client.BaseAddress).IsEqualTo(new Uri(address));
        using var external = new HttpClient { BaseAddress = client.BaseAddress };
        await Assert.That(await external.GetStringAsync("/ping")).IsEqualTo("pong");
        await Assert.That(await client.GetStringAsync("/ping")).IsEqualTo("pong");
    }
}
