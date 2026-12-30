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

    // Set once at grouping time for tests landing in GroupedTests.NotInParallel
    // (global [NotInParallel], no keys, no ParallelGroup). TestRunner reads this
    // per-execution to decide whether to acquire the global exclusion lock —
    // avoiding a per-test scan over ParallelConstraints in the hot path.
    internal bool RequiresGlobalNotInParallelLock { get; set; }

    // Set once at grouping time for keyed [NotInParallel] tests. TestRunner takes these keys
    // when it runs the test inline as another test's dependency, which bypasses the keyed
    // scheduler.
    internal IReadOnlyList<string> ConstraintKeys { get; set; } = [];

    // ConstraintKeys of this test and of everything it depends on. Cached by ConstraintKeyGate.
    internal IReadOnlyList<string>? SubtreeConstraintKeys { get; set; }

    // Set by the scheduler for tests that either have dependencies or are the target of
    // another test's dependency. These tests can be reached from both the scheduler and
    // dependency recursion, so TestRunner must keep using its execution dedup ledger.
    internal bool RequiresExecutionDedup { get; set; }

    // Whether the scheduler worker that started this test holds a slot of the parallel test
    // budget for it right now. TestRunner gives the slot back while the test, or a dependency
    // it runs inline, waits for a [ParallelLimiter] or for a test that is already running,
    // and takes one again afterwards. Only the flow that runs the test reads or writes this.
    internal bool HoldsParallelSlot { get; set; }

    // The turn of the lane whose worker took that slot, or null when the test came from no lane.
    // The test waits for it again when it takes a slot again, so that tests which return
    // together do not fill the queue for slots ahead of other lanes and keyed tests.
    internal SemaphoreSlim? SlotTurn { get; set; }

    // Counts the tests of that lane that wait for another test or for constraint keys before they
    // enter their [ParallelLimiter]. Null when the test came from no lane.
    internal System.Runtime.CompilerServices.StrongBox<int>? LaneWaitsBeforeLimiter { get; set; }

    // How much keyed [NotInParallel] work is queued behind this test. It ranks the test's waits
    // for a slot, the first one and each one after it gave the slot back. 0 without keys.
    internal int SlotBacklog { get; set; }

    // The test whose worker took the slot this test runs in: the test itself, or the test that
    // runs it inline as a dependency. Set by TestRunner while the test executes, and null when
    // the slot must be kept throughout or none was taken.
    internal AbstractExecutableTest? SlotOwner { get; set; }

    // Stops the wait for that slot when the test takes one again. Set with SlotOwner.
    internal CancellationToken SlotCancellationToken { get; set; }

    // Whether this test ran the initializer of a fixture, rather than waiting for one that another
    // test ran. Such a test can own what it started (a container, say), so it keeps its slot from
    // then on: the parallel test budget is what bounds how many of those exist at once.
    internal bool HasRunInitializers { get; set; }

    // Records a queued wait for a slot while constraint keys are held, for the constraint report.
    internal Func<IDisposable>? ObserveSlotWait { get; set; }

    // Stopwatch ticks spent without a slot while another test ran a shared fixture or hook, and
    // while queued for a slot afterwards. Read by TestRunner when telemetry is active.
    internal long SharedWorkWaitTicks { get; set; }

    // The test that added this one while it ran, or null. It can be waiting for this test, so
    // NotInParallelLock lets this test join it ahead of a queued global [NotInParallel] test.
    internal AbstractExecutableTest? AddedBy { get; init; }

    // Whether this test runs inside the shared side of NotInParallelLock. TestRunner clears it
    // before the test leaves the lock; other tests' flows read it, under the lock's state lock.
    internal volatile bool IsInsideSharedLock;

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
