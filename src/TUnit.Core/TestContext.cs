using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using TUnit.Core.Enums;
using TUnit.Core.Helpers;
using TUnit.Core.Interfaces;
using TUnit.Core.Services;

namespace TUnit.Core;

/// <summary>
/// Provides access to the current test's metadata, execution state, output, and configuration.
/// Use <see cref="Current"/> to access the context of the currently executing test.
/// </summary>
/// <remarks>
/// <para>
/// TestContext exposes its functionality through organized interface properties:
/// <see cref="Execution"/> for test lifecycle and result management,
/// <see cref="Output"/> for capturing output and attaching artifacts,
/// <see cref="Metadata"/> for test identity and details,
/// <see cref="Parallelism"/> for parallel execution control,
/// <see cref="Dependencies"/> for test dependency information,
/// <see cref="StateBag"/> for storing custom state during test execution,
/// <see cref="Events"/> for subscribing to test lifecycle events,
/// and <see cref="Isolation"/> for creating unique resource names.
/// </para>
/// </remarks>
[DebuggerDisplay("{TestDetails.ClassType.Name}.{GetDisplayName(),nq}")]
public partial class TestContext : Context,
    ITestExecution, ITestParallelization, ITestOutput, ITestMetadata, ITestDependencies, ITestStateBag, ITestEvents, ITestIsolation
{
    private static readonly ConcurrentDictionary<Guid, TestContext> _testContextsByGuid = new();
    private readonly TestBuilderContext _testBuilderContext;
    private readonly Guid _idGuid;
    private string? _idString;
    private string? _cachedDisplayName;

    public TestContext(string testName, IServiceProvider serviceProvider, ClassHookContext classContext, TestBuilderContext testBuilderContext, CancellationToken cancellationToken) : base(classContext)
    {
        _testBuilderContext = testBuilderContext;
        _baseCancellationToken = cancellationToken;
        CancellationToken = cancellationToken;
        ServiceProvider = serviceProvider;
        ClassContext = classContext;

        _idGuid = Guid.NewGuid();
        IsolationUniqueId = Interlocked.Increment(ref _isolationIdCounter);

        _testContextsByGuid[_idGuid] = this;
    }

    /// <summary>
    /// Gets the unique identifier for this test instance.
    /// The string form is materialized lazily on first access — most tests never need it
    /// unless OTel is active or user code queries the context by Id.
    /// </summary>
    public string Id
    {
        get
        {
            // Volatile read gives ARM/WASM acquire semantics without a volatile field.
            if (Volatile.Read(ref _idString) is { } existing)
            {
                return existing;
            }

            var materialized = _idGuid.ToString();
            return Interlocked.CompareExchange(ref _idString, materialized, null) ?? materialized;
        }
    }

    /// <summary>
    /// Gets access to test execution state, result management, cancellation, and retry information.
    /// </summary>
    public ITestExecution Execution => this;

    /// <summary>
    /// Gets access to parallel execution control and priority configuration.
    /// </summary>
    public ITestParallelization Parallelism => this;

    /// <summary>
    /// Gets access to test output capture, timing, and artifact management.
    /// </summary>
    public ITestOutput Output => this;

    /// <summary>
    /// Gets access to test identity, details, and display name configuration.
    /// </summary>
    public ITestMetadata Metadata => this;

    /// <summary>
    /// Gets access to test dependency information and relationship queries.
    /// </summary>
    public ITestDependencies Dependencies => this;

    /// <summary>
    /// Gets access to a thread-safe bag for storing custom state during test execution.
    /// </summary>
    public ITestStateBag StateBag => this;

    /// <summary>
    /// Gets access to test lifecycle events (registered, start, end, skip, retry, dispose).
    /// </summary>
    public ITestEvents Events => this;

    /// <summary>
    /// Gets access to helpers for creating isolated resource names unique to this test instance.
    /// </summary>
    public ITestIsolation Isolation => this;

    internal IServiceProvider Services => ServiceProvider;

    // Use ConcurrentDictionary for thread-safe access during parallel test discovery
    internal static readonly ConcurrentDictionary<string, List<string>> InternalParametersDictionary = new();

    private string? _buildTimeOutput;
    private string? _buildTimeErrorOutput;

    /// <summary>
    /// Gets the <see cref="TestContext"/> for the currently executing test, or <c>null</c> if no test is running.
    /// This is an async-local property that is automatically set by the test engine.
    /// </summary>
    /// <example>
    /// <code>
    /// [Test]
    /// public void MyTest()
    /// {
    ///     var context = TestContext.GetRequiredCurrent();
    ///     context.Output.WriteLine("Running test: " + context.Metadata.TestName);
    /// }
    /// </code>
    /// </example>
    public static new TestContext? Current
    {
        get => AmbientContexts.Current?.Test
#if NET
            ?? ResolveFromActivityBaggage()
#endif
            ;
        // Cascades to the class/assembly/session/discovery contexts in a single AsyncLocal write.
        internal set => AmbientContexts.SetTest(value);
    }

    /// <summary>
    /// Gets the current test context. Use <see cref="Current"/> when the context is optional.
    /// </summary>
    /// <exception cref="InvalidOperationException">No test is associated with the current async flow.</exception>
    public static TestContext GetRequiredCurrent() =>
        Current ?? throw new InvalidOperationException("No test is associated with the current async flow.");

#if NET
    // Fallback: resolve test context from Activity.Current baggage when the AsyncLocal
    // is null (e.g., on a server thread pool processing an OTel-propagated request).
    // Note: GetBaggageItem only traverses in-process Activity.Parent references.
    // When a child Activity is created with an ActivityContext (not an Activity object)
    // as parent, it won't inherit the parent's baggage. This is fine for the cross-process
    // case (OTel propagators attach baggage directly to the new root Activity).
    private static TestContext? ResolveFromActivityBaggage()
    {
        if (System.Diagnostics.Activity.Current?.GetBaggageItem(TUnitActivitySource.TagTestId) is { } testId)
        {
            return GetById(testId);
        }

        return null;
    }
#endif

    /// <summary>
    /// Associates the current async scope with this test context so that console output
    /// and log routing within the scope are attributed to this test.
    /// Dispose the returned <see cref="ContextScope"/> to restore the previous context.
    /// </summary>
    /// <remarks>
    /// Use this in protocol handlers (gRPC, MCP, message queue consumers, etc.) after
    /// extracting the test ID from the incoming request.
    /// </remarks>
    /// <example>
    /// <code>
    /// // In a gRPC handler:
    /// var testId = context.RequestHeaders.GetValue("x-tunit-test-id");
    /// if (TestContext.GetById(testId) is { } testContext)
    /// {
    ///     using (testContext.MakeCurrent())
    ///     {
    ///         // All Console.Write / ILogger calls here route to the test
    ///         await ProcessRequest();
    ///     }
    /// }
    /// </code>
    /// </example>
    /// <returns>A disposable scope that restores the previous context on disposal.</returns>
    public ContextScope MakeCurrent()
    {
        var previous = Current;
        Current = this;
        return new ContextScope(previous);
    }

    /// <summary>
    /// A disposable scope returned by <see cref="MakeCurrent"/> that restores the previous
    /// <see cref="TestContext.Current"/> value when disposed.
    /// This is a value type — do not dispose more than once.
    /// </summary>
    public readonly struct ContextScope : IDisposable
    {
        private readonly TestContext? _previous;

        internal ContextScope(TestContext? previous) => _previous = previous;

        /// <summary>
        /// Restores the previous test context.
        /// </summary>
        public void Dispose() => Current = _previous;
    }

    /// <summary>
    /// Gets a <see cref="TestContext"/> by its unique identifier, or <c>null</c> if not found.
    /// </summary>
    /// <param name="id">The unique identifier of the test context.</param>
    /// <returns>The matching <see cref="TestContext"/>, or <c>null</c>.</returns>
    public static TestContext? GetById(string id) =>
        Guid.TryParse(id, out var guid) ? _testContextsByGuid.GetValueOrDefault(guid) : null;

    internal void RemoveFromRegistry()
    {
        _testContextsByGuid.TryRemove(_idGuid, out _);
        // Reporting has completed. Do not retain its cached properties with a
        // context that user code or session summaries keep alive after execution.
        Volatile.Write(ref CachedReportingProperties, null);
    }

    /// <summary>
    /// Drops this context's references to the disposed class instance and untracked objects once the
    /// test has finished, so per-test state can be collected while the session keeps the context alive (#7260).
    /// </summary>
    internal void ReleaseFinishedTestState()
    {
        var details = Metadata.TestDetails;
        if (details.ClassInstance is not (SkippedTestInstance or PlaceholderInstance))
        {
            details.ClassInstance = PlaceholderInstance.Instance;
        }

        // The cached receiver lists can hold the instance when it implements event receiver interfaces.
        InvalidateEventReceiverCaches();

        // Tracked objects were untracked (and disposed when no longer shared) during cleanup.
        Volatile.Write(ref _trackedObjects, null);
        DisposalOnlyTrackedObjects = null;
        CancellableInitializerContainers = null;
        details.ReleaseInjectedPropertyArguments();
    }

    internal static void ClearReportingCaches()
    {
        // Discovery-only sessions and failures before execution can leave contexts
        // registered. Release their reporting metadata when the engine resets.
        foreach (var entry in _testContextsByGuid)
        {
            Volatile.Write(ref entry.Value.CachedReportingProperties, null);
        }
    }

    /// <summary>
    /// Gets the dictionary of test parameters indexed by parameter name.
    /// </summary>
    public static IReadOnlyDictionary<string, List<string>> Parameters => InternalParametersDictionary;

    private static IConfiguration? _configuration;
    private static string? _resultsDirectory;

    /// <summary>
    /// Gets the test configuration. Throws a descriptive exception if accessed before initialization.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown if Configuration is accessed before the test engine initializes it.</exception>
    public static IConfiguration Configuration
    {
        get => _configuration ?? throw new InvalidOperationException(
            "TestContext.Configuration has not been initialized. " +
            "This property is only available after the TUnit test engine has started. " +
            "If you are accessing this from a static constructor or field initializer, " +
            "consider moving the code to a test setup method or test body instead.");
        internal set => _configuration = value;
    }

    /// <summary>
    /// Gets the absolute path to the directory where test results are written.
    /// This respects Microsoft.Testing.Platform configuration, including the
    /// <c>--results-directory</c> command-line option.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown if accessed before the test engine initializes it.</exception>
    public static string ResultsDirectory
    {
        get => _resultsDirectory ?? throw new InvalidOperationException(
            "TestContext.ResultsDirectory has not been initialized. " +
            "This property is only available after the TUnit test engine has started. " +
            "If you are accessing this from a static constructor or field initializer, " +
            "consider moving the code to a test setup method or test body instead.");
        internal set => _resultsDirectory = value;
    }

    /// <summary>
    /// Gets the output directory of the test assembly, or <c>null</c> if it cannot be determined.
    /// This is typically the directory where the test binaries are located.
    /// </summary>
    public static string? OutputDirectory
    {
        get
        {
#if NET
            if (!RuntimeFeature.IsDynamicCodeSupported)
            {
                return AppContext.BaseDirectory;
            }
#endif
            [UnconditionalSuppressMessage("SingleFile", "IL3000:Avoid accessing Assembly file path when publishing as a single file", Justification = "Dynamic code check implemented")]
            string GetOutputDirectory()
            {
                return Path.GetDirectoryName(Assembly.GetEntryAssembly()?.Location)
                       ?? Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!;
            }

            return GetOutputDirectory();
        }
    }

    /// <summary>
    /// Gets the directory containing the test assembly, or <c>null</c> if it cannot be determined.
    /// </summary>
    public static string? TestDirectory => OutputDirectory;

    /// <summary>
    /// Gets or sets the current working directory for the test process.
    /// </summary>
    public static string WorkingDirectory
    {
        get => Environment.CurrentDirectory;
        set => Environment.CurrentDirectory = value;
    }

    internal string? CustomDisplayName { get; set; }

    /// <summary>
    /// Display name provided by the data source (from TestDataRow or ArgumentsAttribute.DisplayName).
    /// This takes precedence over the default generated display name but can be overridden by CustomDisplayName.
    /// Supports $paramName substitution.
    /// </summary>
    internal string? DataSourceDisplayName { get; private set; }

    /// <summary>
    /// Sets the display name from the data source (TestDataRow or ArgumentsAttribute.DisplayName).
    /// </summary>
    internal void SetDataSourceDisplayName(string displayName)
    {
        DataSourceDisplayName = displayName;
    }

    /// <summary>
    /// Expression text from CallerArgumentExpression on TestDataRow.
    /// Used as the argument representation in the default TestName(expression) format.
    /// </summary>
    internal string? DataSourceExpression { get; private set; }

    internal void SetDataSourceExpression(string expression)
    {
        DataSourceExpression = expression;
    }

    internal TestDetails TestDetails { get; set; } = null!;

    internal IParallelLimit? ParallelLimiter { get; set; }

    internal Type? DisplayNameFormatter { get; set; }

    // New: Support multiple parallel constraints
    private List<IParallelConstraint>? _parallelConstraints;


    /// <summary>
    /// Gets the class-level hook context for this test, providing access to class-scoped hooks and state.
    /// </summary>
    public ClassHookContext ClassContext { get; }

    private List<Func<object?, string?>>? _argumentDisplayFormatters;
    internal List<Func<object?, string?>> ArgumentDisplayFormatters =>
        _argumentDisplayFormatters ??= [];


    internal DiscoveredTest? InternalDiscoveredTest { get; set; }

    internal IServiceProvider ServiceProvider
    {
        get;
    }

    internal override void SetAsyncLocalContext()
    {
        AmbientContexts.SetTestOnly(this);
    }

    internal bool RunOnTestDiscovery { get; set; }

    /// <summary>
    /// Gets a synchronization object that can be used for thread-safe operations within this test context.
    /// </summary>
    public object Lock { get; } = new();

#if NET
    /// <summary>
    /// Gets the <see cref="System.Diagnostics.Activity"/> associated with this test's execution,
    /// or <c>null</c> if no activity is active.
    /// Use <c>Activity.Context</c> to parent external work (e.g., HttpClient calls) under this test's trace.
    /// </summary>
    public new System.Diagnostics.Activity? Activity
    {
        get => base.Activity;
        internal set => base.Activity = value;
    }

    /// <summary>
    /// Registers an external trace ID to be associated with this test.
    /// Registered traces will be captured by the activity collector and displayed
    /// in the HTML report as linked traces.
    /// </summary>
    /// <param name="traceId">The trace ID of the external trace to associate with this test.</param>
    public void RegisterTrace(System.Diagnostics.ActivityTraceId traceId)
    {
        // TestDetails.TestId is the stable test node UID (e.g. "MyNs.MyClass.MyTest:0")
        // used as the key in GetTestSpanLookup and HtmlReporter's BuildReportData loop.
        TraceRegistry.Register(traceId.ToString(), TestDetails.TestId);
    }
#endif

    internal IClassConstructor? ClassConstructor => _testBuilderContext.ClassConstructor;

    internal object[]? CachedEligibleEventObjects { get; set; }

    // Owned by the engine; object keeps Core independent of MTP reporting types.
    internal object? CachedReportingProperties;

    // Pre-computed typed event receivers (filtered, sorted, scoped-attribute filtered)
    // These are computed lazily on first access and cached
#if NET
    // Stage-specific caches for .NET 8+ (avoids runtime filtering by stage)
    internal ITestStartEventReceiver[]? CachedTestStartReceiversEarly { get; set; }
    internal ITestStartEventReceiver[]? CachedTestStartReceiversLate { get; set; }
    internal ITestEndEventReceiver[]? CachedTestEndReceiversEarly { get; set; }
    internal ITestEndEventReceiver[]? CachedTestEndReceiversLate { get; set; }
#else
    // Single cache for older frameworks (no stage concept)
    internal ITestStartEventReceiver[]? CachedTestStartReceivers { get; set; }
    internal ITestEndEventReceiver[]? CachedTestEndReceivers { get; set; }
#endif
    internal ITestSkippedEventReceiver[]? CachedTestSkippedReceivers { get; set; }
    internal ITestDiscoveryEventReceiver[]? CachedTestDiscoveryReceivers { get; set; }
    internal ITestRegisteredEventReceiver[]? CachedTestRegisteredReceivers { get; set; }

    // Track the class instance used when building caches for invalidation on retry
    internal object? CachedClassInstance { get; set; }

    /// <summary>
    /// Fast-path gate for EnsureEventReceiversCached. A single bool check replaces the
    /// previous "cache-array is non-null" inspection that ran in every per-test receiver
    /// getter (see <see cref="TUnit.Engine.Extensions.TestContextExtensions"/>).
    /// </summary>
    internal bool EventReceiversBuilt { get; set; }

    /// <summary>
    /// Set once this context's eligible event objects have been pushed into the
    /// EventReceiverOrchestrator registry (normally by the eager PrepareForExecution pass).
    /// Lets the per-test fallback registration skip re-scanning the eligible-object set.
    /// Deliberately not cleared by <see cref="InvalidateEventReceiverCaches"/>: retry
    /// invalidation rebuilds the same object instances (only ClassInstance changes, and
    /// that is registered separately), so re-registration would be a pure dedup no-op.
    /// </summary>
    internal bool EventObjectsRegistered { get; set; }

    /// <summary>
    /// Invalidates all cached event receiver data. Called when class instance changes (e.g., on retry).
    /// </summary>
    internal void InvalidateEventReceiverCaches()
    {
        CachedEligibleEventObjects = null;
#if NET
        CachedTestStartReceiversEarly = null;
        CachedTestStartReceiversLate = null;
        CachedTestEndReceiversEarly = null;
        CachedTestEndReceiversLate = null;
#else
        CachedTestStartReceivers = null;
        CachedTestEndReceivers = null;
#endif
        CachedTestSkippedReceivers = null;
        CachedTestDiscoveryReceivers = null;
        CachedTestRegisteredReceivers = null;
        CachedClassInstance = null;
        EventReceiversBuilt = false;
    }

    internal ConcurrentDictionary<string, object?> ObjectBag => _testBuilderContext.StateBag;

    internal AbstractExecutableTest InternalExecutableTest { get; set; } = null!;

    private SortedList<int, HashSet<object>>? _trackedObjects;

    // Created on first write: only tests with arguments or injected properties track objects.
    internal SortedList<int, HashSet<object>> TrackedObjects
    {
        get
        {
            if (Volatile.Read(ref _trackedObjects) is { } existing)
            {
                return existing;
            }

            var created = new SortedList<int, HashSet<object>>();
            return Interlocked.CompareExchange(ref _trackedObjects, created, null) ?? created;
        }
    }

    internal SortedList<int, HashSet<object>>? TrackedObjectsIfCreated => Volatile.Read(ref _trackedObjects);

    private int _holdsSharedReferences;

    /// <summary>
    /// True while the test's own lifecycle runs (from instance creation until its tracked objects
    /// are untracked). Shared instances that the test fetches through <see cref="SharedDataSources"/>
    /// during this window are held by the test (<see cref="Tracking.ObjectTracker.TryHoldForRunningTest"/>).
    /// False during discovery and registration, where data-source objects are counted by the
    /// object-graph walk instead.
    /// </summary>
    internal bool HoldsSharedReferences => Volatile.Read(ref _holdsSharedReferences) == 1;

    internal void StartHoldingSharedReferences() => Volatile.Write(ref _holdsSharedReferences, 1);

    private HashSet<object>? _heldSharedInstances;

    /// <summary>
    /// Shared instances the test fetched itself through <see cref="SharedDataSources"/> while
    /// <see cref="HoldsSharedReferences"/> was true. Each holds one reference, released when the
    /// test's tracked objects are untracked. Kept apart from <see cref="TrackedObjects"/> so the
    /// engine does not initialize them and its initialization walk never sees the set change.
    /// Lock on the set itself to read or change it.
    /// </summary>
    internal HashSet<object> HeldSharedInstances
    {
        get
        {
            if (Volatile.Read(ref _heldSharedInstances) is { } existing)
            {
                return existing;
            }

            var created = new HashSet<object>(Helpers.ReferenceEqualityComparer<object>.Instance);
            return Interlocked.CompareExchange(ref _heldSharedInstances, created, null) ?? created;
        }
    }

    internal HashSet<object>? HeldSharedInstancesIfCreated => Volatile.Read(ref _heldSharedInstances);

    /// <summary>
    /// Stops new shared references being added, and waits for any add in progress, so the held
    /// instances can be untracked safely.
    /// </summary>
    internal void StopHoldingSharedReferences()
    {
        // Full fence: either an adder that creates the held set after this sees the flag
        // cleared, or this sees the set and waits on its lock.
        Interlocked.Exchange(ref _holdsSharedReferences, 0);

        if (HeldSharedInstancesIfCreated is { } heldSharedInstances)
        {
            lock (heldSharedInstances)
            {
            }
        }
    }

    /// <summary>
    /// Tracked objects that are reachable only from data rows the test never receives
    /// (<see cref="TestDetails.UnreceivedDataRowObjects"/>). They are tracked for reference-counted
    /// disposal but are not initialized for execution. Null when there are none.
    /// </summary>
    internal HashSet<object>? DisposalOnlyTrackedObjects { get; set; }

    /// <summary>
    /// For each tracked object that holds an <see cref="ICancellableAsyncInitializer"/>, the objects directly inside
    /// it that are or hold one, as found when the objects were tracked. Lets disposal of a parent wait for a child
    /// that cancellation stopped waiting for, without reading its properties again. Null when there are none.
    /// </summary>
    internal Dictionary<object, HashSet<object>>? CancellableInitializerContainers { get; set; }

    /// <summary>
    /// Sets the output captured during test building phase.
    /// This output is prepended to the test's execution output.
    /// </summary>
    internal void SetBuildTimeOutput(string? output, string? errorOutput)
    {
        _buildTimeOutput = output;
        _buildTimeErrorOutput = errorOutput;
    }
}
