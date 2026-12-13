using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using TUnit.Core.Interfaces;

namespace TUnit.Core;

/// <summary>
/// Context for test registration phase
/// </summary>
public class TestRegisteredContext
{
    private List<ITestRegisteredEventReceiver>? _executorReceivers;
    private int _dispatchedExecutorReceiverCount;
    private IParallelLimit? _explicitParallelLimiter;

    public string TestName { get; }
    public string? CustomDisplayName { get; }
    public TestContext TestContext { get; }
    public DiscoveredTest DiscoveredTest { get; set; } = null!;

    public TestRegisteredContext(TestContext testContext)
    {
        TestContext = testContext;
        TestName = testContext.Metadata.TestDetails.TestName;
        CustomDisplayName = testContext.CustomDisplayName;
    }

    /// <summary>
    /// Gets the object bag from the underlying TestContext
    /// </summary>
    public ConcurrentDictionary<string, object?> StateBag => TestContext.StateBag.Items;

    /// <summary>
    /// Gets the mutable lifecycle event container for this test. Subscribers share the same
    /// container as data sources and class constructors; registration must add handlers rather
    /// than replace existing handlers.
    /// </summary>
    /// <remarks>
    /// During an execution request, <see cref="TestContextEvents.OnDispose"/> runs after the final
    /// attempt, including when a selected test is skipped. Discovery-only requests also invoke
    /// registration receivers, but do not raise this event.
    /// </remarks>
    public TestContextEvents Events => TestContext.InternalEvents;

    /// <summary>
    /// Registers cleanup for this test registration. In an execution request it runs once after
    /// ordinary <see cref="TestContextEvents.OnDispose"/> handlers, tracked per-test objects, and data-row scopes.
    /// For discovery-only requests and deferred-enumeration placeholders it runs when registration finishes.
    /// </summary>
    /// <remarks>Callbacks are awaited in registration order. A failure is logged and later callbacks still run.</remarks>
    /// <exception cref="InvalidOperationException">Registration cleanup has already started.</exception>
    public void RegisterCleanup(Func<ValueTask> cleanup)
    {
        if (cleanup is null) throw new ArgumentNullException(nameof(cleanup));
        TestContext.RegisterCleanup(cleanup);
    }

    /// <inheritdoc cref="StateBag"/>
    [Obsolete("Use StateBag property instead.")]
    public ConcurrentDictionary<string, object?> ObjectBag => StateBag;

    /// <summary>
    /// Gets the test details from the underlying TestContext
    /// </summary>
    public TestDetails TestDetails => TestContext.Metadata.TestDetails;

    public void SetTestExecutor(ITestExecutor executor)
    {
        DiscoveredTest.TestExecutor = executor;
        QueueExecutorEventReceiver(executor);
    }

    /// <summary>
    /// Sets a custom hook executor that will be used for all test-level hooks (Before/After Test).
    /// This allows you to wrap hook execution in custom logic (e.g., running on a specific thread).
    /// </summary>
    public void SetHookExecutor(IHookExecutor executor)
    {
        TestContext.CustomHookExecutor = executor;
        QueueExecutorEventReceiver(executor);
    }

    /// <summary>
    /// Sets the programmatic parallel limiter for the test. An explicit
    /// <see cref="ParallelLimiterAttribute{TParallelLimit}"/> takes precedence regardless of callback order.
    /// </summary>
    public void SetParallelLimiter(IParallelLimit parallelLimit)
    {
        TestContext.ParallelLimiter = _explicitParallelLimiter ?? parallelLimit;
    }

    /// <summary>
    /// Removes the parallel limiter of the test, including a limiter set by a
    /// <see cref="ParallelLimiterAttribute{TParallelLimit}"/> or by <see cref="SetParallelLimiter"/>.
    /// </summary>
    /// <remarks>
    /// Only limiters set before this call are removed. A receiver that runs later can set a limiter again,
    /// so give the calling receiver a higher <see cref="IEventReceiver.Order"/> than the receivers it overrides.
    /// </remarks>
    public void ClearParallelLimiter()
    {
        _explicitParallelLimiter = null;
        TestContext.ParallelLimiter = null;
    }

    /// <summary>
    /// Removes every parallel constraint of the test, for example the constraints added by
    /// <see cref="NotInParallelAttribute"/> and <see cref="ParallelGroupAttribute"/>.
    /// The test can then run in parallel with any other test.
    /// </summary>
    /// <remarks>
    /// Only constraints added before this call are removed. A receiver that runs later can add a constraint again,
    /// so give the calling receiver a higher <see cref="IEventReceiver.Order"/> than the receivers it overrides.
    /// </remarks>
    public void ClearParallelConstraints()
    {
        TestContext.ClearParallelConstraints();
    }

    internal void SetExplicitParallelLimiter(IParallelLimit parallelLimit)
    {
        _explicitParallelLimiter = parallelLimit;
        TestContext.ParallelLimiter = parallelLimit;
    }

    /// <summary>
    /// Marks the test as skipped with the specified reason.
    /// This can only be called during the test registration phase.
    /// </summary>
    /// <param name="reason">The reason why the test is being skipped</param>
    public void SetSkipped(string reason)
    {
        // An empty reason would otherwise read as "not skipped" (#7077).
        TestContext.SkipReason = SkipAttribute.NormalizeReason(reason);
        TestContext.Metadata.TestDetails.ClassInstance = SkippedTestInstance.Instance;
    }

    /// <summary>
    /// Queues an executor that is itself an <see cref="ITestRegisteredEventReceiver"/> for dispatch.
    /// </summary>
    /// <param name="executor">The executor a registration receiver has just installed.</param>
    /// <remarks>
    /// An executor installed during registration may not have been collected by the engine's
    /// eligible-object pass. An executor that is both an <see cref="ITestExecutor"/> and an
    /// <see cref="IHookExecutor"/> arrives through two calls and is queued once.
    /// </remarks>
    private void QueueExecutorEventReceiver(object executor)
    {
        if (executor is not ITestRegisteredEventReceiver receiver)
        {
            return;
        }

        _executorReceivers ??= [];

        // Identity, not equality: two distinct executors that compare equal each own their callback.
        foreach (var queued in _executorReceivers)
        {
            if (ReferenceEquals(queued, receiver))
            {
                return;
            }
        }

        _executorReceivers.Add(receiver);
    }

    /// <summary>
    /// Dequeues the next executor awaiting its registration callback.
    /// </summary>
    /// <param name="receiver">When this method returns, contains the executor to dispatch to.</param>
    /// <returns><see langword="true"/> if an executor was awaiting dispatch; otherwise, <see langword="false"/>.</returns>
    /// <remarks>Each executor is returned once, however many times it was installed.</remarks>
    internal bool TryDequeueExecutorEventReceiver([NotNullWhen(true)] out ITestRegisteredEventReceiver? receiver)
    {
        if (_executorReceivers is null || _dispatchedExecutorReceiverCount == _executorReceivers.Count)
        {
            receiver = null;
            return false;
        }

        receiver = _executorReceivers[_dispatchedExecutorReceiverCount++];
        return true;
    }
}
