using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TUnit.AspNetCore;
using MinimalProgram = TUnit.AspNetCore.Tests.MinimalApi.Program;

namespace TUnit.AspNetCore.Tests;

public class MinimalApiShutdownTests
{
    [Test]
    public async Task Factory_Disposal_Joins_The_Running_Application_Stop()
    {
        using var releaseCallback = new ManualResetEventSlim();
        var callbackEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var factory = new ShutdownFactory();
        var services = factory.Services;
        var singleton = services.GetRequiredService<DisposableSingleton>();
        var host = services.GetRequiredService<IHost>();
        var lifetime = services.GetRequiredService<IHostApplicationLifetime>();
        using var registration = lifetime.ApplicationStopped.Register(() =>
        {
            callbackEntered.SetResult();
            if (!releaseCallback.Wait(TimeSpan.FromSeconds(30)))
            {
                throw new TimeoutException("The test did not release ApplicationStopped.");
            }
        });

        var applicationStop = Task.Run(() => host.StopAsync());
        Task? factoryDisposal = null;
        try
        {
            await callbackEntered.Task.WaitAsync(TimeSpan.FromSeconds(30));
            factoryDisposal = factory.DisposeAsync().AsTask();
            await Assert.That(singleton.Disposed).IsFalse();
            await Assert.That(factoryDisposal.IsCompleted).IsFalse();
        }
        finally
        {
            releaseCallback.Set();
            await Task.WhenAll(applicationStop, factoryDisposal ?? Task.CompletedTask);
        }

        await Assert.That(singleton.Disposed).IsTrue();
    }

    private sealed class ShutdownFactory : TestWebApplicationFactory<MinimalProgram>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services => services.AddSingleton<DisposableSingleton>());
        }
    }

    private sealed class DisposableSingleton : IDisposable
    {
        private volatile bool _disposed;

        public bool Disposed => _disposed;

        public void Dispose() => _disposed = true;
    }
}
