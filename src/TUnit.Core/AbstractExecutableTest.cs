using System.Diagnostics;
using TUnit.Core.Helpers;
using TUnit.Core.Models;

namespace TUnit.Core;

[DebuggerDisplay("{Metadata.TestClassType.Name}.{Metadata.TestName}")]
public abstract class AbstractExecutableTest
{
    public required string TestId { get; init; }

    public TestMetadata Metadata { get; init; } = null!;

    public required object?[] Arguments { get; init; }

    public object?[] ClassArguments { get; init; } = [];

    public abstract Task<object> CreateInstanceAsync();

    public abstract Task InvokeTestAsync(object instance, CancellationToken cancellationToken);

    // Cache fields for filtering performance
    internal string? CachedFilterPath { get; set; }
    // Using object to avoid type dependency on Microsoft.Testing.Platform.Extensions.Messages.PropertyBag
    internal object? CachedPropertyBag { get; set; }

    // Set by the scheduler for global [NotInParallel] tests (no keys, no ParallelGroup), which
    // run alone. Read by DispatchedFixtureCleanup to find constraint conflicts cheaply.
    internal bool RequiresGlobalNotInParallelLock { get; set; }

    // The test that added this one while it ran, or null. It can be waiting for this test, so
    // the scheduler lets this test join that test's parallel constraints (#8223).
    internal AbstractExecutableTest? AddedBy { get; init; }

    // Stopwatch ticks spent inside [Before(Test)] hooks for this execution, read by
    // TestRunner when adaptive telemetry is active.
    internal long BeforeHookTicks { get; set; }

    // The coordinator handoff and cleanup of an unstarted test compete for the same ownership.
    // HasStartedExecution also distinguishes failures published by the coordinator from failures
    // that the scheduler must report when a run is cancelled (#7119).
    private const int ExecutionStarted = 1;
    private const int UnstartedCleanupClaimed = 2;
    private int _executionOwner;

    internal bool HasStartedExecution => Volatile.Read(ref _executionOwner) == ExecutionStarted;
    internal bool TryStartExecution() => Interlocked.CompareExchange(ref _executionOwner, ExecutionStarted, 0) == 0;
    internal bool TryClaimUnstartedCleanup() => Interlocked.CompareExchange(ref _executionOwner, UnstartedCleanupClaimed, 0) == 0;

    // 0 until the test's OnDispose callbacks have been raised. They are raised once per test, by
    // TestCoordinator for a test that reached it and by the scheduler paths that skip or cancel a test
    // before it does (#7205).
    private int _onDisposeRaised;

    /// <summary>
    /// Returns true for the first caller only, which then raises the test's OnDispose callbacks.
    /// </summary>
    internal bool TryClaimOnDispose() => Interlocked.Exchange(ref _onDisposeRaised, 1) == 0;

    public required TestContext Context
    {
        get;
        init
        {
            field = value;
            value.InternalExecutableTest = this;
        }
    }

    public ResolvedDependency[] Dependencies { get; set; } = [];

    /// <summary>
    /// Execution context information for this test, used to coordinate class hooks properly
    /// </summary>
    public TestExecutionContext? ExecutionContext { get; set; }

    public TestState State { get; set; } = TestState.NotStarted;

    public TestResult? Result
    {
        get => Context.Execution.Result;
        set => Context.Execution.Result = value;
    }

    public DateTimeOffset? StartTime
    {
        get => Context.TestStart;
        set => Context.TestStart = value ?? DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Gets the task representing this test's execution, set directly by the scheduler.
    /// </summary>
    public Task? ExecutionTask { get; internal set; }

    public Task CompletionTask => ExecutionTask ?? Task.CompletedTask;

    public DateTimeOffset? EndTime { get => Context.Execution.TestEnd; set => Context.Execution.TestEnd = value; }

    public TimeSpan? Duration => StartTime.HasValue && EndTime.HasValue
        ? EndTime.Value - StartTime.Value
        : null;

    public void SetResult(TestState state, Exception? exception = null)
    {
        State = state;

        // Skip the reader/writer lock + StringBuilder dance entirely when nothing
        // was ever written — the common passing-test case.
        var combinedOutput = string.Empty;
        if (Context.HasCapturedOutput)
        {
            var output = Context.GetOutput();
            var errorOutput = Context.GetErrorOutput();

            if (output.Length > 0 || errorOutput.Length > 0)
            {
                combinedOutput = string.Concat(output, Environment.NewLine, Environment.NewLine, errorOutput);
            }
        }

        Context.Execution.Result ??= new TestResult
        {
            State = state,
            Exception = exception,
            ComputerName = EnvironmentHelper.MachineName,
            Duration = Duration,
            End = EndTime ??= DateTimeOffset.UtcNow,
            Start = StartTime ??= DateTimeOffset.UtcNow,
            Output = combinedOutput
        };
    }
}
