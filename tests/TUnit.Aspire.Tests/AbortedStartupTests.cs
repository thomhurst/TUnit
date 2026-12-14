using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace TUnit.Aspire.Tests;

/// <summary>
/// Regression test for https://github.com/thomhurst/TUnit/issues/8022: the run-abort teardown
/// disposes the application on another thread, so startup must not re-read the fixture's shared
/// application field after teardown clears it.
/// </summary>
[Category("Integration")]
public class AbortedStartupTests
{
    [Test]
    public async Task AbortTeardownDuringStartup_SurfacesAsCancellation()
    {
        using var abort = new CancellationTokenSource();
        var fixture = new AbortDuringStartupFixture(abort);
        try
        {
            await Assert.That(fixture.InitializeAsync).Throws<OperationCanceledException>();
            await Assert.That(fixture.TeardownFinished.Task.IsCompletedSuccessfully).IsTrue();
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

    /// <summary>
    /// Aborts the run once the application is built and holds startup until the abort teardown
    /// has disposed it, which forces the interleaving that loaded machines hit by chance.
    /// </summary>
    private sealed class AbortDuringStartupFixture(CancellationTokenSource abort)
        : AspireFixture<Projects.TUnit_Aspire_Tests_AppHost>
    {
        public TaskCompletionSource TeardownFinished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override CancellationToken RunCancellationToken => abort.Token;

        protected override bool EnableTelemetryCollection => false;

        // Startup never reaches DCP, so no resource needs Docker, a project build, or a parameter value.
        protected override IEnumerable<string> ResourcesToRemove() => ["nginx-no-healthcheck", "api-service", "my-secret"];

        protected override void LogProgress(string message)
        {
            base.LogProgress(message);
            if (message == "Application disposed.")
            {
                TeardownFinished.TrySetResult();
            }
            else if (message.StartsWith("Starting application with resources", StringComparison.Ordinal))
            {
                abort.Cancel();
                // Startup runs synchronously here; the abort teardown runs on the thread pool. The bound
                // only stops a hang: the test then fails on the teardown assertion instead.
                TeardownFinished.Task.Wait(TimeSpan.FromMinutes(2));
            }
        }
    }
}
