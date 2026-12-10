#pragma warning disable TUNITEXP001 // Exercises the experimental adaptive parallelism setting
using TUnit.Core.Settings;
using TUnit.Engine.Helpers;

namespace TUnit.UnitTests;

// [NotInParallel] because tests mutate static TUnitSettings state;
// Before/After hooks snapshot and restore values so test order doesn't matter.
[NotInParallel]
public class TUnitSettingsTests
{
    // Nullable: the public getter coalesces to 30-minute fallback, which would silently
    // turn the "user never set this" state into a concrete assignment when restored.
    // Reading the internal property and restoring via the setter method preserves null.
    private TimeSpan? _savedTestTimeout;
    private TimeSpan _savedHookTimeout;
    private TimeSpan _savedForcefulExitTimeout;
    private TimeSpan _savedProcessExitHookDelay;
    private int? _savedMaximumParallelTests;
    private bool _savedAdaptiveParallelism;
    private int? _savedAdaptiveMinimumParallelTests;
    private int? _savedAdaptiveMaximumParallelTests;
    private bool _savedDetailedStackTrace;
    private bool _savedFailFast;
    private bool _savedFailOnUnobservedTaskExceptions;
    private bool _savedThreadPoolTuningEnabled;
    private bool _savedHtmlReportEnabled;
    private bool _savedJsonReportEnabled;
    private bool _savedArtifactUploadEnabled;

    [Before(HookType.Test)]
    public void SnapshotSettings()
    {
        _savedTestTimeout = TUnitSettings.Default.Timeouts.ExplicitDefaultTestTimeout;
        _savedHookTimeout = TUnitSettings.Default.Timeouts.DefaultHookTimeout;
        _savedForcefulExitTimeout = TUnitSettings.Default.Timeouts.ForcefulExitTimeout;
        _savedProcessExitHookDelay = TUnitSettings.Default.Timeouts.ProcessExitHookDelay;
        _savedMaximumParallelTests = TUnitSettings.Default.Parallelism.MaximumParallelTests;
        _savedAdaptiveParallelism = TUnitSettings.Default.Parallelism.Adaptive;
        _savedAdaptiveMinimumParallelTests = TUnitSettings.Default.Parallelism.AdaptiveMinimumParallelTests;
        _savedAdaptiveMaximumParallelTests = TUnitSettings.Default.Parallelism.AdaptiveMaximumParallelTests;
        _savedDetailedStackTrace = TUnitSettings.Default.Display.DetailedStackTrace;
        _savedFailFast = TUnitSettings.Default.Execution.FailFast;
        _savedFailOnUnobservedTaskExceptions = TUnitSettings.Default.Execution.FailOnUnobservedTaskExceptions;
        _savedThreadPoolTuningEnabled = TUnitSettings.Default.Execution.ThreadPoolTuningEnabled;
        _savedHtmlReportEnabled = TUnitSettings.Default.Reporting.HtmlReportEnabled;
        _savedJsonReportEnabled = TUnitSettings.Default.Reporting.JsonReportEnabled;
        _savedArtifactUploadEnabled = TUnitSettings.Default.Reporting.ArtifactUploadEnabled;
    }

    [After(HookType.Test)]
    public void RestoreSettings()
    {
        TUnitSettings.Default.Timeouts.SetExplicitDefaultTestTimeout(_savedTestTimeout);
        TUnitSettings.Default.Timeouts.DefaultHookTimeout = _savedHookTimeout;
        TUnitSettings.Default.Timeouts.ForcefulExitTimeout = _savedForcefulExitTimeout;
        TUnitSettings.Default.Timeouts.ProcessExitHookDelay = _savedProcessExitHookDelay;
        TUnitSettings.Default.Parallelism.MaximumParallelTests = _savedMaximumParallelTests;
        TUnitSettings.Default.Parallelism.Adaptive = _savedAdaptiveParallelism;
        TUnitSettings.Default.Parallelism.AdaptiveMinimumParallelTests = _savedAdaptiveMinimumParallelTests;
        TUnitSettings.Default.Parallelism.AdaptiveMaximumParallelTests = _savedAdaptiveMaximumParallelTests;
        TUnitSettings.Default.Display.DetailedStackTrace = _savedDetailedStackTrace;
        TUnitSettings.Default.Execution.FailFast = _savedFailFast;
        TUnitSettings.Default.Execution.FailOnUnobservedTaskExceptions = _savedFailOnUnobservedTaskExceptions;
        TUnitSettings.Default.Execution.ThreadPoolTuningEnabled = _savedThreadPoolTuningEnabled;
        TUnitSettings.Default.Reporting.HtmlReportEnabled = _savedHtmlReportEnabled;
        TUnitSettings.Default.Reporting.JsonReportEnabled = _savedJsonReportEnabled;
        TUnitSettings.Default.Reporting.ArtifactUploadEnabled = _savedArtifactUploadEnabled;
    }

    [Test]
    [Arguments(0)]
    [Arguments(-1)]
    public async Task Adaptive_Bounds_Reject_Values_That_Are_Not_Positive(int value)
    {
        await Assert.That(() => TUnitSettings.Default.Parallelism.AdaptiveMinimumParallelTests = value)
            .Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => TUnitSettings.Default.Parallelism.AdaptiveMaximumParallelTests = value)
            .Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    public async Task Defaults_Are_Correct()
    {
        await Assert.That(TUnitSettings.Default.Timeouts.DefaultTestTimeout).IsEqualTo(TimeSpan.FromMinutes(30));
        await Assert.That(TUnitSettings.Default.Timeouts.DefaultHookTimeout).IsEqualTo(TimeSpan.FromMinutes(5));
        await Assert.That(TUnitSettings.Default.Timeouts.ForcefulExitTimeout).IsEqualTo(TimeSpan.FromSeconds(30));
        await Assert.That(TUnitSettings.Default.Timeouts.ProcessExitHookDelay).IsEqualTo(TimeSpan.FromMilliseconds(500));
        await Assert.That(TUnitSettings.Default.Parallelism.MaximumParallelTests).IsNull();
        await Assert.That(TUnitSettings.Default.Parallelism.Adaptive).IsFalse();
        await Assert.That(TUnitSettings.Default.Parallelism.AdaptiveMinimumParallelTests).IsNull();
        await Assert.That(TUnitSettings.Default.Parallelism.AdaptiveMaximumParallelTests).IsNull();
        await Assert.That(TUnitSettings.Default.Display.DetailedStackTrace).IsFalse();
        await Assert.That(TUnitSettings.Default.Execution.FailFast).IsFalse();
        await Assert.That(TUnitSettings.Default.Execution.FailOnUnobservedTaskExceptions).IsFalse();
        await Assert.That(TUnitSettings.Default.Execution.ThreadPoolTuningEnabled).IsTrue();
        await Assert.That(TUnitSettings.Default.Reporting.HtmlReportEnabled).IsTrue();
        await Assert.That(TUnitSettings.Default.Reporting.JsonReportEnabled).IsTrue();
        await Assert.That(TUnitSettings.Default.Reporting.ArtifactUploadEnabled).IsTrue();
    }

    [Test]
    public async Task Settings_Can_Be_Modified()
    {
        TUnitSettings.Default.Timeouts.DefaultTestTimeout = TimeSpan.FromMinutes(10);
        await Assert.That(TUnitSettings.Default.Timeouts.DefaultTestTimeout).IsEqualTo(TimeSpan.FromMinutes(10));
    }

#if NET
    [Test]
    public async Task ThreadPoolTuning_Disabled_In_Settings_Does_Not_Start_Monitor()
    {
        TUnitSettings.Default.Execution.ThreadPoolTuningEnabled = false;

        using var monitor = TUnit.Engine.Scheduling.ThreadPoolStarvationMonitor.Start(maxParallelism: 1000, new TUnit.Core.Logging.NullLogger());

        await Assert.That(monitor).IsNull();
    }
#endif

    [Test]
    public async Task Reporting_Settings_Can_Be_Modified()
    {
        TUnitSettings.Default.Reporting.HtmlReportEnabled = false;
        TUnitSettings.Default.Reporting.JsonReportEnabled = false;
        TUnitSettings.Default.Reporting.ArtifactUploadEnabled = false;

        await Assert.That(TUnitSettings.Default.Reporting.HtmlReportEnabled).IsFalse();
        await Assert.That(TUnitSettings.Default.Reporting.JsonReportEnabled).IsFalse();
        await Assert.That(TUnitSettings.Default.Reporting.ArtifactUploadEnabled).IsFalse();
    }

    // Covers TestCoordinator's `test.Timeout ?? TUnitSettings...ExplicitDefaultTestTimeout` fallback:
    // when the user never assigns DefaultTestTimeout, tests without [Timeout] skip the
    // TimeoutHelper wrapper entirely (the right-hand side of the coalesce is null).
    [Test]
    public async Task ExplicitDefaultTestTimeout_Is_Null_When_Unset()
    {
        // Fresh instance models the pristine "user never assigned DefaultTestTimeout" state.
        // A parallel round-trip assertion on TUnitSettings.Default lives below — this one
        // stays isolated so it still passes if the shared-state harness ever regresses.
        var freshSettings = new TimeoutSettings();

        await Assert.That(freshSettings.ExplicitDefaultTestTimeout).IsNull();
        await Assert.That(freshSettings.DefaultTestTimeout).IsEqualTo(TimeSpan.FromMinutes(30));
    }

    // Round-trip on the shared Default: before the fix, snapshotting via the public getter
    // collapsed the null "unset" state to 30 minutes, so RestoreSettings permanently pinned
    // the backing field and every later test ran with an implicit timeout.
    [Test]
    public async Task SnapshotRestore_Preserves_Unset_DefaultTestTimeout()
    {
        var snapshot = TUnitSettings.Default.Timeouts.ExplicitDefaultTestTimeout;

        TUnitSettings.Default.Timeouts.DefaultTestTimeout = TimeSpan.FromMilliseconds(500);
        TUnitSettings.Default.Timeouts.SetExplicitDefaultTestTimeout(snapshot);

        await Assert.That(TUnitSettings.Default.Timeouts.ExplicitDefaultTestTimeout).IsEqualTo(snapshot);
    }

    [Test]
    public async Task ExplicitDefaultTestTimeout_Returns_Assigned_Value()
    {
        TUnitSettings.Default.Timeouts.DefaultTestTimeout = TimeSpan.FromMilliseconds(200);

        await Assert.That(TUnitSettings.Default.Timeouts.ExplicitDefaultTestTimeout)
            .IsEqualTo(TimeSpan.FromMilliseconds(200));
    }

    // End-to-end proof of the fallback: feeding ExplicitDefaultTestTimeout into the same
    // TimeoutHelper that TestCoordinator uses must cause a hanging test body to fail with
    // TimeoutException. Mirrors TestCoordinator's call site verbatim for this branch.
    [Test]
    public async Task Configured_Default_Timeout_Fires_On_Hanging_Test()
    {
        TUnitSettings.Default.Timeouts.DefaultTestTimeout = TimeSpan.FromMilliseconds(200);

        var testTimeout = TUnitSettings.Default.Timeouts.ExplicitDefaultTestTimeout;
        await Assert.That(testTimeout).IsNotNull();

        // Ignore the passed token so TimeoutHelper's timeout branch wins the race
        // (a cooperative Task.Delay(ct) would throw TaskCanceledException first).
        // A private CTS scoped to this test lets us cancel the delay on exit instead
        // of leaking a 30s Task to process end.
        using var hangCts = new CancellationTokenSource();
        try
        {
            await Assert.That(async () =>
                await TimeoutHelper.ExecuteWithTimeoutAsync(
                    _ => Task.Delay(TimeSpan.FromSeconds(30), hangCts.Token),
                    testTimeout!.Value,
                    CancellationToken.None))
                .Throws<TimeoutException>();
        }
        finally
        {
            hangCts.Cancel();
        }
    }
}
