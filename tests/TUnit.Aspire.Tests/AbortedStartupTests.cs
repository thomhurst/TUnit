using Aspire.Hosting;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace TUnit.Aspire.Tests;

/// <summary>
/// Regression tests for https://github.com/thomhurst/TUnit/issues/8022. Teardown can run
/// on either side of the point where startup hands it ownership of the application.
/// </summary>
[Category("Integration")]
public class AbortedStartupTests
{
    [Test]
    public async Task AbortTeardownDuringStartup_SurfacesAsCancellation()
    {
        using var abort = new CancellationTokenSource();
        await using var fixture = new AbortDuringStartupFixture(abort);

        await Assert.That(async () => await fixture.InitializeAsync(abort.Token)).Throws<OperationCanceledException>();
        await Assert.That(fixture.TeardownFinished.Task.IsCompletedSuccessfully).IsTrue();
    }

    [Test]
    public async Task TeardownBeforePublication_StartupDisposesLateApplication()
    {
        await using var fixture = new LatePublicationFixture();

        await Assert.That(async () => await fixture.InitializeAsync(CancellationToken.None)).Throws<ObjectDisposedException>();
        await Assert.That(() => fixture.Services.GetService(typeof(IServiceProvider)))
            .Throws<ObjectDisposedException>();
        await Assert.That(() => fixture.App).Throws<InvalidOperationException>();
    }

    private abstract class StartupFixture : AspireFixture<Projects.TUnit_Aspire_Tests_AppHost>
    {
        protected override bool EnableTelemetryCollection => false;

        // Startup never reaches DCP, so no resource needs Docker, a project build, or a parameter value.
        protected override IEnumerable<string> ResourcesToRemove() => ["nginx-no-healthcheck", "api-service", "my-secret"];
    }

    private sealed class AbortDuringStartupFixture(CancellationTokenSource abort) : StartupFixture
    {
        public TaskCompletionSource TeardownFinished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override CancellationToken RunCancellationToken => abort.Token;

        internal override async Task PublishAppAsync(DistributedApplication app)
        {
            await base.PublishAppAsync(app);
            abort.Cancel();
            // Resume startup only after the abort callback has cleared the shared application field.
            await TeardownFinished.Task.WaitAsync(TimeSpan.FromMinutes(5));
        }

        protected override void LogProgress(string message)
        {
            base.LogProgress(message);
            if (message == "Application disposed.")
            {
                TeardownFinished.TrySetResult();
            }
        }
    }

    private sealed class LatePublicationFixture : StartupFixture
    {
        public IServiceProvider Services { get; private set; } = null!;

        internal override async Task PublishAppAsync(DistributedApplication app)
        {
            Services = app.Services;
            // Teardown sees no published application, so startup still owns disposal.
            await DisposeAsync();
            await base.PublishAppAsync(app);
        }
    }
}
