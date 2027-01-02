using TUnit.Core;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Which tests a test may run beside: the phases of the old scheduler, expressed as a
/// resource. Tests in the same mode may overlap; a test in another mode waits until nothing in
/// the current mode runs. <see cref="Exclusive"/> (global <c>[NotInParallel]</c>) runs alone.
/// </summary>
internal enum SchedulingMode : byte
{
    Ungrouped,
    Group,
    Exclusive,
}

internal enum NodeState : byte
{
    /// <summary>Waiting for its predecessors (DependsOn) to complete.</summary>
    Waiting,

    /// <summary>In the ready set: every predecessor has completed.</summary>
    Ready,

    /// <summary>Ready, but parked on a resource that a running test holds.</summary>
    Parked,

    Running,
    Done,
}

/// <summary>
/// One test in the scheduling graph. Only the <see cref="TestDispatcher"/> reads or writes
/// its scheduling state; a worker touches only <see cref="LimiterFailed"/> and
/// <see cref="LimiterContention"/> before it posts the completion.
/// </summary>
internal sealed class SchedulerNode
{
    /// <summary>The order in which ready tests try to start: by phase, then rank.</summary>
    public static readonly IComparer<SchedulerNode> ReadyOrder = Comparer<SchedulerNode>.Create(static (a, b) =>
    {
        var phase = a.Phase.CompareTo(b.Phase);
        return phase != 0 ? phase : a.Rank.CompareTo(b.Rank);
    });

    public SchedulerNode(AbstractExecutableTest test)
    {
        Test = test;
    }

    public AbstractExecutableTest Test { get; }

    /// <summary>0 = ungrouped, 1 = ParallelGroups, 2 = global [NotInParallel].</summary>
    public int Phase { get; set; }

    /// <summary>
    /// The planning call that made the node: 0 for the tests of the run, then one per batch of
    /// dynamic tests. Phases order the nodes of one batch only.
    /// </summary>
    public int Batch { get; set; }

    /// <summary>Order within the phase: lower starts first. Unique per node.</summary>
    public long Rank { get; set; }

    public SchedulingMode Mode { get; set; }

    /// <summary>
    /// The ParallelGroup, for <see cref="SchedulingMode.Group"/>. The group's [NotInParallel]
    /// tests have a group of their own, so they never run beside its other tests.
    /// </summary>
    public string? Group { get; set; }

    /// <summary>
    /// Identifies the mode within the node's batch: tests with the same key share one count of
    /// holders. Each global [NotInParallel] test has a key of its own.
    /// </summary>
    /// <remarks>
    /// The planner gives the nodes of one mode the same string, rather than one each.
    /// </remarks>
    public string ModeKey
    {
        get => _modeKey ??= Mode switch
        {
            SchedulingMode.Ungrouped => "\0ungrouped#" + Batch.ToString(System.Globalization.CultureInfo.InvariantCulture),
            SchedulingMode.Group => "\0group#" + Batch.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + Group,
            _ => "\0exclusive:" + Test.TestId + "#" + Rank.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        set => _modeKey = value;
    }

    /// <summary>
    /// Whether this node may run beside a running node in <paramref name="other"/>'s mode.
    /// </summary>
    /// <remarks>
    /// A global [NotInParallel] test runs alone. Tests of different ParallelGroups never overlap.
    /// A group and ungrouped tests only keep apart within one batch: a batch of dynamic tests
    /// does not wait for the ungrouped tests of the batches before it, which may include the
    /// test that added it (#8095).
    /// </remarks>
    public bool CanRunBeside(SchedulerNode other) => (Mode, other.Mode) switch
    {
        (SchedulingMode.Exclusive, _) or (_, SchedulingMode.Exclusive) => false,
        (SchedulingMode.Ungrouped, SchedulingMode.Ungrouped) => true,
        (SchedulingMode.Group, SchedulingMode.Group) => string.Equals(Group, other.Group, StringComparison.Ordinal),
        _ => Batch != other.Batch,
    };

    private string? _modeKey;

    public bool StartsBefore(SchedulerNode other) => ReadyOrder.Compare(this, other) < 0;

    /// <summary>
    /// Whether this dynamic test may use what <paramref name="holder"/> holds: the running test
    /// that added it, directly or through tests it added. That test can be waiting for it, and
    /// keeping it out would then block both for good (#8223).
    /// </summary>
    public bool MayBorrowFrom(SchedulerNode holder)
    {
        if (holder.State != NodeState.Running)
        {
            return false;
        }

        for (var test = Test.AddedBy; test is not null; test = test.AddedBy)
        {
            if (ReferenceEquals(test, holder.Test))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a running test added this dynamic test, directly or through tests it added. That
    /// test may be waiting for it.
    /// </summary>
    public bool AddedByRunningTest
    {
        get
        {
            for (var adder = Adder; adder is not null; adder = adder.Adder)
            {
                if (adder.State == NodeState.Running)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Whether this dynamic test may use a mode that <paramref name="holders"/> hold: they all
    /// wait for tests they added, one of them for this one. Holders that wait for each other's
    /// dynamic tests would otherwise block for good.
    /// </summary>
    /// <remarks>
    /// "Wait" is an approximation: nothing tells whether a test awaits the tests it added, so a
    /// holder counts as waiting while tests it added have not completed. A dynamic test can
    /// therefore run beside a still-running adder that does not await it, even a global
    /// [NotInParallel] one or one of another ParallelGroup. Keeping it out instead would block
    /// an adder that does await it for good (#8223).
    /// </remarks>
    public bool MayBorrowFrom(HashSet<SchedulerNode> holders)
    {
        if (Test.AddedBy is null || !AllWaitForAddedTests(holders))
        {
            return false;
        }

        foreach (var holder in holders)
        {
            if (MayBorrowFrom(holder))
            {
                return true;
            }
        }

        return false;
    }

    public static bool AllWaitForAddedTests(HashSet<SchedulerNode> holders)
    {
        foreach (var holder in holders)
        {
            if (holder.PendingAddedTests == 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// What the test's first user opens for the others: its shared fixtures (objects initialized
    /// once: data sources, injected properties and what they hold, nested ones included), and its
    /// class and assembly when they have Before hooks. Known when the test is planned.
    /// </summary>
    public IReadOnlyList<object> Scopes { get; set; } = [];

    /// <summary>The [NotInParallel] keys the test holds exclusively while it runs.</summary>
    public IReadOnlyList<string> Keys { get; set; } = [];

    public ParallelLimitLock? Limiter { get; set; }

    public NodeState State { get; set; }

    /// <summary>
    /// What the test takes when it starts and gives back when it completes; set when it
    /// becomes ready. An array: empty, it allocates nothing, and it is never added to.
    /// </summary>
    public SchedulerResource[] Resources { get; set; } = [];

    /// <summary>
    /// Whether the dispatcher started the test holding its resources, rather than it being run
    /// directly.
    /// </summary>
    public bool HoldsResources => State == NodeState.Running && Resources.Length > 0;

    /// <summary>The node of the running test that added this dynamic test, if any.</summary>
    public SchedulerNode? Adder { get; set; }

    public int PendingPredecessors { get; set; }

    public List<SchedulerNode>? Successors { get; set; }

    /// <summary>
    /// Only reports a skip (a dependency failed): takes its keys and mode, because its teardown
    /// can run After(Class/Assembly) hooks and dispose fixtures, but no slot or limiter place.
    /// </summary>
    public bool OnlyReportsSkip { get; set; }

    /// <summary>Dynamic tests this test added that have not completed yet.</summary>
    public int PendingAddedTests { get; set; }

    // Set by the worker before it posts the completion; read by the dispatcher after.
    public bool LimiterFailed { get; set; }

    public bool LimiterContention { get; set; }

    /// <summary>
    /// The resource that woke this test ahead of its other waiters, while the test has neither
    /// started nor parked again (see <see cref="SchedulerResource.WakeInto"/>).
    /// </summary>
    public SchedulerResource? WokenAhead { get; set; }

    // Observation only (adaptive parallelism and --parallel-constraint-report): what the test
    // is parked on, and the waits reported for it.
    public SchedulerResource? ParkedOn { get; set; }

    public string? WaitingForKey { get; set; }

    public long KeyWaitStartedAt { get; set; }

    public IDisposable? ReportedWait { get; set; }
}
