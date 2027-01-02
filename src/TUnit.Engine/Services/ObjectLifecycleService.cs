using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using TUnit.Core;
using TUnit.Core.Discovery;
using TUnit.Core.Helpers;
using TUnit.Core.Interfaces;
using TUnit.Core.PropertyInjection;
using TUnit.Core.Tracking;
using TUnit.Engine.Scheduling;
#if NET
using System.Diagnostics;
using System.Threading;
#endif

namespace TUnit.Engine.Services;

/// <summary>
/// Unified service for managing object lifecycle.
/// Orchestrates: registration, property injection, initialization (IAsyncInitializer), and tracking.
/// Replaces the fragmented: PropertyInjectionService, DataSourceInitializer, PropertyInitializationOrchestrator,
/// PropertyDataResolver, and ObjectRegistrationService.
///
/// Uses Lazy&lt;T&gt; for dependencies to break circular references without manual Initialize() calls.
/// Follows clear phase separation: Register → Inject → Initialize → Cleanup.
/// </summary>
/// <remarks>
/// Implements <see cref="IInitializationCallback"/> to allow PropertyInjector to call back for initialization
/// without creating a direct dependency (breaking the circular reference pattern).
/// </remarks>
internal sealed class ObjectLifecycleService : IObjectRegistry, IInitializationCallback
{
    private readonly Lazy<PropertyInjector> _propertyInjector;
    private readonly ObjectGraphDiscoveryService _objectGraphDiscoveryService;
    private readonly ObjectTracker _objectTracker;
    private readonly MaxParallelismLimiter _maxParallelismLimiter;

    // Track initialization state per object. ConditionalWeakTable compares keys by reference, so objects
    // with custom Equals never share initialization state, and it does not keep per-test objects alive
    // for the rest of the session once their test has finished (#7260).
    private readonly ConditionalWeakTable<object, TaskCompletionSource<bool>> _initializationTasks = new();

#if NET
    // Gates span creation so only the first caller for a given object creates a trace span.
    // Subsequent callers (concurrent tests sharing the same object) skip span creation
    // and just await ObjectInitializer's deduplicated initialization task.
    // Uses ConditionalWeakTable so per-test objects can be GC'd after their test completes.
    private readonly ConditionalWeakTable<object, StrongBox<int>> _spannedObjects = new();
#endif

    public ObjectLifecycleService(
        Lazy<PropertyInjector> propertyInjector,
        ObjectGraphDiscoveryService objectGraphDiscoveryService,
        ObjectTracker objectTracker,
        MaxParallelismLimiter maxParallelismLimiter)
    {
        _propertyInjector = propertyInjector;
        _objectGraphDiscoveryService = objectGraphDiscoveryService;
        _objectTracker = objectTracker;
        _maxParallelismLimiter = maxParallelismLimiter;
    }

    private PropertyInjector PropertyInjector => _propertyInjector.Value;

    #region Phase 1: Registration (Discovery Time)

    /// <summary>
    /// Registers a test for lifecycle management during discovery.
    /// Resolves and caches property values (to create shared objects early) without setting them on the placeholder instance.
    /// Tracks the resolved objects so reference counting works correctly across all tests.
    /// Does NOT call IAsyncInitializer (deferred to execution).
    /// </summary>
    public async Task RegisterTestAsync(TestContext testContext, CancellationToken cancellationToken = default)
    {
        var methodMetadata = testContext.Metadata.TestDetails.MethodMetadata;
        var testClassType = testContext.Metadata.TestDetails.ClassType;

        try
        {
            // Resolve property values (creating shared objects) and cache them WITHOUT setting on placeholder instance
            // This ensures shared objects are created once and tracked with the correct reference count.
            // The state bag/events are only materialized when there are properties to resolve.
            if (PropertyInjectionCache.GetOrCreatePlan(testClassType).HasProperties)
            {
                try
                {
                    await PropertyInjector.ResolveAndCachePropertiesAsync(testClassType, testContext.StateBag.Items, methodMetadata, testContext.InternalEvents, testContext, cancellationToken);
                }
                catch
                {
                    // Sibling properties may have resolved before one threw, and the failed test's
                    // ITestEndEventReceiver invocation still sees them. Track them, so this test holds them
                    // until it ends: a registration hold released now (#7263) would otherwise dispose a
                    // shared value no other test holds before that invocation, and nothing else would
                    // dispose it before the session-end sweep.
                    TrackObjectsAfterFailedResolution(testContext);
                    throw;
                }
            }

            // Track the cached objects so they get the correct reference count
            _objectTracker.TrackObjects(testContext);
        }
        finally
        {
            // The per-context event receiver caches were already built and locked in before this
            // point (GetTestRegisteredReceivers runs first so SkipAttribute can short-circuit
            // expensive data sources). Injected property values can themselves be event receivers
            // (e.g. ITestStartEventReceiver), so drop the stale caches to pick them up (#6554).
            // Runs in finally because resolution is parallel (Task.WhenAll): when one property
            // throws, sibling properties may still have resolved and cached receivers, and the
            // failed test's ITestEndEventReceiver invocation must see them.
            if (testContext.Metadata.TestDetails.TestClassInjectedPropertyArguments.Count > 0)
            {
                testContext.InvalidateEventReceiverCaches();
            }
        }
    }

    internal void TrackObjectsAfterFailedResolution(TestContext testContext)
    {
        try
        {
            _objectTracker.TrackObjects(testContext);
        }
        catch
        {
            // A getter in a resolved value's object graph threw. TrackObjects still tracked the root
            // objects; the resolution failure is the one the test reports.
        }
    }

    /// <summary>
    /// Tracks the objects a test already holds for reference-counted disposal, without resolving
    /// injected properties or initializing anything. Used for tests that are skipped before they run.
    /// </summary>
    public void TrackTestObjects(TestContext testContext) => _objectTracker.TrackObjects(testContext);

    /// <summary>
    /// IObjectRegistry implementation - registers a single object.
    /// Injects properties but does NOT call IAsyncInitializer (deferred to execution).
    /// </summary>
    public Task RegisterObjectAsync(
        object instance,
        ConcurrentDictionary<string, object?> objectBag,
        MethodMetadata? methodMetadata,
        TestContextEvents events,
        CancellationToken cancellationToken = default)
    {
        if (instance == null)
        {
            throw new ArgumentNullException(nameof(instance));
        }

        // Inject properties during registration
        return PropertyInjector.InjectPropertiesAsync(instance, objectBag, methodMetadata, events, cancellationToken);
    }

    /// <summary>
    /// IObjectRegistry implementation - registers multiple argument objects.
    /// </summary>
    public Task RegisterArgumentsAsync(
        object?[] arguments,
        ConcurrentDictionary<string, object?> objectBag,
        MethodMetadata? methodMetadata,
        TestContextEvents events,
        CancellationToken cancellationToken = default)
    {
        if (arguments == null || arguments.Length == 0)
        {
            return Task.CompletedTask;
        }

        // Pre-allocate with expected capacity to avoid resizing
        var tasks = new ValueListBuilder<Task>(arguments.Length);
        foreach (var argument in arguments)
        {
            if (argument != null)
            {
                tasks.Append(RegisterObjectAsync(argument, objectBag, methodMetadata, events, cancellationToken));
            }
        }

#if NET9_0_OR_GREATER
        var returnTask = Task.WhenAll(tasks.AsSpan());
#else
        var returnTask = tasks.Length == 1
            ? tasks[0]
            : Task.WhenAll(tasks.AsSpan().ToArray());
#endif
        tasks.Dispose();
        return returnTask;
    }

    #endregion

    #region Phase 2: Preparation (Execution Time)

    /// <summary>
    /// Prepares a test for execution.
    /// Sets already-resolved cached property values on the current instance.
    /// This is needed because retries create new instances that don't have properties set yet.
    /// Does NOT call IAsyncInitializer - that is deferred until after BeforeClass hooks via InitializeTestObjectsAsync.
    /// </summary>
    public ValueTask PrepareTestAsync(TestContext testContext)
    {
        var testClassInstance = testContext.Metadata.TestDetails.ClassInstance;

        if (testContext.InternalDiscoveredTest?.TestExecutor is ITestInstanceExecutor executor)
        {
            return SetPropertiesWithExecutor(executor, testClassInstance, testContext);
        }

        // Set already-cached property values on the current instance
        // Properties were resolved and cached during RegisterTestAsync, so shared objects are already created
        // We just need to set them on the actual test instance (retries create new instances)
        SetCachedPropertiesOnInstance(testClassInstance, testContext);
        return default;
    }

    // Keep the action allocation off the default execution path.
    private ValueTask SetPropertiesWithExecutor(ITestInstanceExecutor executor, object instance, TestContext context)
        => executor.SetTestInstanceProperties(context, () =>
        {
            SetCachedPropertiesOnInstance(instance, context);
            return default;
        }, context.SessionCancellationToken);

    /// <summary>
    /// Initializes test objects (IAsyncInitializer) after BeforeClass hooks have run.
    /// This ensures resources like Docker containers are not started until needed.
    /// </summary>
    public Task InitializeTestObjectsAsync(TestContext testContext, CancellationToken cancellationToken)
    {
        // Initialize all tracked objects (IAsyncInitializer) depth-first
        return InitializeTrackedObjectsAsync(testContext, cancellationToken);
    }

    /// <summary>
    /// Initializes an object and its nested IAsyncInitializer objects for execution.
    /// Used to initialize data source objects before they are passed to the test constructor.
    /// </summary>
    public async Task InitializeObjectForExecutionAsync(object? obj, TestContext testContext)
    {
        if (obj is null)
        {
            return;
        }

        var test = testContext.InternalExecutableTest;

        // There is no per-test token yet: the test's own cancellation starts with its class instance.
        var cancellationToken = testContext.ClassContext.AssemblyContext.TestSessionContext.RunCancellationToken;

        try
        {
            ObjectGraph? graph = null;
            if (ObjectGraphDiscoverer.MayHaveNestedObjects(obj.GetType()))
            {
                graph = await InitializeNestedObjectsForExecutionAsync(obj, test, cancellationToken);
            }

            var initialization = ObjectInitializer.InitializeAsync(obj, cancellationToken, test);
            if (!initialization.IsCompleted && graph is { } nested && obj is not (IDisposable or IAsyncDisposable))
            {
                // Cleanup does not wait for the root, so the objects it uses wait for it.
                HoldGraph(nested, [obj]);
            }

            await (initialization.IsCompleted ? initialization : AwaitInitializationAsync(initialization.AsTask(), test));
        }
        catch (OperationCanceledException exception) when (cancellationToken.IsCancellationRequested && exception is not RunCanceledException)
        {
            throw new RunCanceledException(cancellationToken);
        }
    }

    /// <summary>
    /// Sets already-cached property values on a test class instance.
    /// This is used to apply cached property values to new instances created during retries.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection mode is not used in AOT")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "PropertyType is preserved through source generation or reflection discovery — annotation can't flow through PropertyInfo/PropertyInjectionMetadata")]
    private void SetCachedPropertiesOnInstance(object instance, TestContext testContext)
    {
        var plan = PropertyInjectionCache.GetOrCreatePlan(instance.GetType());

        if (!plan.HasProperties)
        {
            return;
        }

        var cachedProperties = testContext.Metadata.TestDetails.TestClassInjectedPropertyArguments;

        if (plan.SourceGeneratedProperties.Length > 0)
        {
            foreach (var metadata in plan.SourceGeneratedProperties)
            {
                var cacheKey = PropertyCacheKeyGenerator.GetCacheKey(metadata);

                if (cachedProperties.TryGetValue(cacheKey, out var cachedValue) && cachedValue != null)
                {
                    // Convert if needed — cached values may be unconverted when pre-resolved during registration
                    cachedValue = CastHelper.CastIfNeeded(metadata.PropertyType, cachedValue);
                    metadata.SetProperty(instance, cachedValue);
                }
            }
        }
        else if (plan.ReflectionProperties.Length > 0)
        {
            foreach (var injection in plan.ReflectionProperties)
            {
                var property = injection.Property;
                var cacheKey = PropertyCacheKeyGenerator.GetCacheKey(property);

                if (cachedProperties.TryGetValue(cacheKey, out var cachedValue) && cachedValue != null)
                {
                    // Convert if needed — cached values may be unconverted when pre-resolved during registration
                    cachedValue = CastHelper.CastIfNeeded(property.PropertyType, cachedValue);
                    var setter = PropertySetterFactory.CreateSetter(property);
                    setter(instance, cachedValue);
                }
            }
        }
    }

    /// <summary>
    /// Initializes all tracked objects depth-first (deepest objects first).
    /// This is called during test execution (after BeforeClass hooks) to initialize IAsyncInitializer objects.
    /// Objects at the same level are initialized in parallel.
    /// Each object gets its own OpenTelemetry span parented under the appropriate scope activity
    /// based on its <see cref="SharedType"/> (registered in <see cref="TraceScopeRegistry"/>).
    /// </summary>
    private async Task InitializeTrackedObjectsAsync(TestContext testContext, CancellationToken cancellationToken)
    {
        // SortedList keeps keys in ascending order; iterate by index in reverse for descending depth.
        var trackedObjects = testContext.TrackedObjectsIfCreated;
        var values = trackedObjects is not { Count: > 0 } ? (IList<HashSet<object>>)Array.Empty<HashSet<object>>() : trackedObjects.Values;
        // Objects reachable only from rows the test never receives are tracked for disposal only (#7157).
        var disposalOnly = testContext.DisposalOnlyTrackedObjects;

        for (var i = values.Count - 1; i >= 0; i--)
        {
            await InitializeTrackedLevelAsync(values[i], disposalOnly, testContext, cancellationToken);
        }

        // Finally initialize the test class and its nested objects.
        // The test class instance is unregistered in TraceScopeRegistry, so
        // GetSharedType returns null → defaults to per-test scope automatically.
        var classInstance = testContext.Metadata.TestDetails.ClassInstance;
        await InitializeObjectWithSpanAsync(classInstance, testContext, cancellationToken);
    }

    // Its own async method keeps changes to ambient state made by getters local to this level.
    private async Task InitializeTrackedLevelAsync(HashSet<object> objectsAtLevel, HashSet<object>? disposalOnly, TestContext testContext, CancellationToken cancellationToken)
    {
        // Initialize all objects at this level in parallel
        var tasks = new List<Task>(objectsAtLevel.Count);
        foreach (var obj in objectsAtLevel)
        {
            if (disposalOnly?.Contains(obj) == true)
            {
                continue;
            }

            // Tracked objects were discovered before execution and are already
            // ordered deepest-first, so nested graph traversal would be redundant.
            tasks.Add(InitializeObjectWithSpanAsync(obj, testContext, cancellationToken, includeNestedObjects: false));
        }

        if (tasks.Count > 0)
        {
            HoldTrackedParents(objectsAtLevel, testContext);
            await AwaitInitializationAsync(Task.WhenAll(tasks), testContext.InternalExecutableTest);
        }
    }

    // Cancellation ends the wait for these initializers before they have stopped. Until they have, the
    // objects that contain them must not be disposed. Unrelated fixtures must not wait for each other, so only
    // the objects that tracking found them in wait. Getters are not read again: by now they can return
    // something else or throw. This is only needed while an initializer that can be cancelled is still running.
    private static void HoldTrackedParents(HashSet<object> started, TestContext testContext)
    {
        if (testContext.CancellableInitializerContainers is not { } containers
            || ObjectInitializer.GetPendingCancellableInitializations(started) is null)
        {
            return;
        }

        var nested = new HashSet<object>(ReferenceEqualityComparer<object>.Instance);
        var queue = new Queue<object>();
        foreach (var parent in containers.Keys)
        {
            if (parent is not (IDisposable or IAsyncDisposable))
            {
                continue;
            }

            nested.Clear();
            queue.Enqueue(parent);
            while (queue.Count > 0)
            {
                if (!containers.TryGetValue(queue.Dequeue(), out var children))
                {
                    continue;
                }

                foreach (var child in children)
                {
                    if (!ReferenceEquals(child, parent) && nested.Add(child))
                    {
                        queue.Enqueue(child);
                    }
                }
            }

            if (ObjectInitializer.GetPendingCancellableInitializations(nested) is { } pending)
            {
                SharedFixtureRegistry.AddNestedInitializations(parent, pending);
            }
        }

        // Cleanup does not wait for an object that is not disposed, so the objects that a running one uses wait for it.
        foreach (var obj in started)
        {
            if (obj is IDisposable or IAsyncDisposable
                || !containers.ContainsKey(obj)
                || ObjectInitializer.GetPendingCancellableInitializations([obj]) is not { } running)
            {
                continue;
            }

            HoldDescendants(obj, containers, running);
        }
    }

    private static void HoldDescendants(object root, Dictionary<object, HashSet<object>> containers, List<Task> running)
    {
        var seen = new HashSet<object>(ReferenceEqualityComparer<object>.Instance) { root };
        var queue = new Queue<object>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            if (!containers.TryGetValue(queue.Dequeue(), out var children))
            {
                continue;
            }

            foreach (var child in children)
            {
                if (!seen.Add(child))
                {
                    continue;
                }

                if (child is IDisposable or IAsyncDisposable)
                {
                    SharedFixtureRegistry.AddNestedInitializations(child, running);
                }

                queue.Enqueue(child);
            }
        }
    }

    // The same for a graph with one root. As for an eager fixture, nothing in it is disposed until all of
    // it has stopped.
    private static void HoldGraph(ObjectGraph graph, IReadOnlyCollection<object> started)
    {
        if (ObjectInitializer.GetPendingCancellableInitializations(started) is not { } pending)
        {
            return;
        }

        foreach (var depth in graph.GetDepthsDescending())
        {
            foreach (var obj in graph.GetObjectsAtDepth(depth))
            {
                SharedFixtureRegistry.AddNestedInitializations(obj, pending);
            }
        }
    }

    // Unless this test has run an initializer itself, other tests are starting these shared fixtures
    // and it only waits, so it leaves its parallel slot to a test that can run.
    private ValueTask AwaitInitializationAsync(Task initialization, AbstractExecutableTest? test)
        => initialization.IsCompleted || test is null or { HasRunInitializers: true }
            ? new ValueTask(initialization)
            : _maxParallelismLimiter.AwaitSharedWorkAsync(initialization, test);

    /// <summary>
    /// Initializes an object and its nested objects, wrapped in a scope-aware OpenTelemetry span.
    /// Used for objects outside the tracked graph, such as the test class instance.
    /// </summary>
    private async Task InitializeObjectWithSpanAsync(
        object obj,
        TestContext testContext,
        CancellationToken cancellationToken,
        bool includeNestedObjects = true)
    {
        if (includeNestedObjects && ObjectGraphDiscoverer.MayHaveNestedObjects(obj.GetType()))
        {
            if (testContext.InternalDiscoveredTest?.TestExecutor is ITestInstancePropertyExecutor executor)
            {
                var graph = await DiscoverWithExecutorAsync(obj, testContext, executor, cancellationToken);
                await InitializeGraphAsync(graph, static (nested, token) => ObjectInitializer.InitializeAsync(nested, token), cancellationToken);
            }
            else
            {
                await _objectGraphDiscoveryService.VisitTestInstanceGraphAsync(obj, testContext, null,
                    static (graph, token) => InitializeGraphAsync(graph, static (nested, nestedToken) => ObjectInitializer.InitializeAsync(nested, nestedToken), token), cancellationToken);
            }
        }

#if NET
        var sharedType = TraceScopeRegistry.GetSharedType(obj);
        var activitySource = TUnitActivitySource.GetSourceForSharedType(sharedType);

        if (TryClaimSpan(obj, activitySource))
        {
            await InitializeWithSpanAsync(obj, testContext, sharedType, activitySource, cancellationToken);
        }
        else
        {
            await InitializeInstanceOrObjectAsync(obj, testContext, cancellationToken);
        }
#else
        await InitializeInstanceOrObjectAsync(obj, testContext, cancellationToken);
#endif
    }

#if NET
    // Only the first caller for a given object creates a trace span.
    // GetValue is atomic — exactly one concurrent caller's factory runs.
    // Interlocked.Exchange ensures exactly one caller wins the gate even if
    // multiple threads pass the TryGetValue fast-path simultaneously.
    private bool TryClaimSpan(object obj, ActivitySource activitySource)
    {
        if (obj is not IAsyncInitializer || !activitySource.HasListeners() || _spannedObjects.TryGetValue(obj, out _))
        {
            return false;
        }

        var box = _spannedObjects.GetValue(obj, _ => new StrongBox<int>(1));
        return Interlocked.Exchange(ref box.Value, 0) == 1;
    }
#endif

    /// <summary>
    /// Initializes one object of an eager fixture, before the tests that need it. No test, class or
    /// assembly has started yet, so its span goes under the session.
    /// </summary>
    internal Task InitializeEagerlyAsync(object obj, TestSessionContext session, CancellationToken cancellationToken)
    {
#if NET
        var sharedType = TraceScopeRegistry.GetSharedType(obj);
        var activitySource = TUnitActivitySource.GetSourceForSharedType(sharedType);

        if (TryClaimSpan(obj, activitySource))
        {
            return TUnitActivitySource.RunWithSpanAsync(
                activitySource,
                $"initialize {TUnitActivitySource.GetReadableTypeName(obj.GetType())}",
                session.Activity?.Context ?? default,
                [new(TUnitActivitySource.TagTraceScope, TUnitActivitySource.GetScopeTag(sharedType))],
                () => ObjectInitializer.InitializeEagerlyAsync(obj, cancellationToken).AsTask());
        }
#endif

        return ObjectInitializer.InitializeEagerlyAsync(obj, cancellationToken).AsTask();
    }

    private static ValueTask InitializeInstanceOrObjectAsync(object obj, TestContext context,
        CancellationToken cancellationToken)
    {
        // Nested and shared objects keep their own lifecycle. Only the actual test class
        // instance's initializer is dispatched, after the dependency traversal above.
        if (ReferenceEquals(obj, context.Metadata.TestDetails.ClassInstance)
            && context.InternalDiscoveredTest?.TestExecutor is ITestInstanceExecutor executor)
        {
            // During execution this token also observes cancellation of the individual test.
            var testToken = context.Execution.CancellationToken;
            return InitializeInstanceWithExecutor(executor, obj, context, testToken.CanBeCanceled ? testToken : cancellationToken);
        }

        return ObjectInitializer.InitializeAsync(obj, cancellationToken, context.InternalExecutableTest);
    }

    private async ValueTask<ObjectGraph> DiscoverWithExecutorAsync(object instance, TestContext context,
        ITestInstancePropertyExecutor executor, CancellationToken cancellationToken)
    {
        var testToken = context.Execution.CancellationToken;
        var token = testToken.CanBeCanceled ? testToken : cancellationToken;
        ObjectGraph graph = default;
        // Only getter reads belong to the cancellable fixture operation. Initialize the
        // returned dependencies after leaving that operation, as before.
        await RunFixtureOperationAsync(context, token, () =>
            _objectGraphDiscoveryService.VisitTestInstanceGraphAsync(instance, context, executor, (result, _) =>
            {
                graph = result;
                return Task.CompletedTask;
            }, token)).ConfigureAwait(false);
        return graph;
    }

    private static ValueTask InitializeInstanceWithExecutor(ITestInstanceExecutor executor, object instance,
        TestContext context, CancellationToken cancellationToken)
    {
        return RunFixtureOperationAsync(context, cancellationToken,
            () => executor.InitializeTestInstance(context, InitializeAsync, context.SessionCancellationToken));

        async ValueTask InitializeAsync()
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ObjectInitializer.InitializeOwnedFixtureAsync(instance, context, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private static async ValueTask RunFixtureOperationAsync(TestContext context, CancellationToken cancellationToken,
        Func<ValueTask> operation)
    {
        if (context.FixtureInitializationCancelled is { } cancelled)
        {
            var cleanup = ((AfterHookPairTracker)context.Services.GetService(typeof(AfterHookPairTracker))!).FixtureCleanup;
            var test = context.InternalExecutableTest!;
            cleanup.Begin(test);
            try
            {
                using var registration = cancellationToken.Register(static state => ((TaskCompletionSource<bool>)state!).TrySetResult(true), cancelled);
                // Let the coordinator observe cancellation even if user code blocks before its first await.
                await Task.Yield();
                cancellationToken.ThrowIfCancellationRequested();
                await operation().ConfigureAwait(false);
            }
            finally
            {
                // Disposing the registration can remove a callback that cancellation hasn't reached yet.
                if (cancellationToken.IsCancellationRequested)
                {
                    cancelled.TrySetResult(true);
                    await context.FixtureCancellationReported!.Task.ConfigureAwait(false);
                }
                else
                {
                    cleanup.End(test);
                }
            }
            if (cancelled.Task.IsCompleted) throw new OperationCanceledException(cancellationToken);
            return;
        }

        await operation().ConfigureAwait(false);
    }

#if NET
    /// <summary>
    /// Initializes an object within an OpenTelemetry span parented under the appropriate scope activity.
    /// </summary>
    private static async Task InitializeWithSpanAsync(
        object obj,
        TestContext testContext,
        SharedType? sharedType,
        ActivitySource activitySource,
        CancellationToken cancellationToken)
    {
        var parentContext = TUnitActivitySource.GetSharedObjectParentContext(testContext, sharedType);

        var scopeTag = TUnitActivitySource.GetScopeTag(sharedType);
        var isShared = sharedType is not null and not SharedType.None;

        KeyValuePair<string, object?>[] tags = isShared
            ?
            [
                new(TUnitActivitySource.TagTestClass, testContext.Metadata.TestDetails.ClassType.FullName),
                new(TUnitActivitySource.TagTraceScope, scopeTag)
            ]
            :
            [
                new(TUnitActivitySource.TagTestId, testContext.Id),
                new(TUnitActivitySource.TagTestClass, testContext.Metadata.TestDetails.ClassType.FullName),
                new(TUnitActivitySource.TagTraceScope, scopeTag)
            ];

        await TUnitActivitySource.RunWithSpanAsync(
            activitySource,
            $"initialize {TUnitActivitySource.GetReadableTypeName(obj.GetType())}",
            parentContext,
            tags,
            () => InitializeInstanceOrObjectAsync(obj, testContext, cancellationToken).AsTask());
    }

#endif

    /// <summary>
    /// Initializes nested objects during execution phase - all IAsyncInitializer objects.
    /// </summary>
    private async Task<ObjectGraph> InitializeNestedObjectsForExecutionAsync(object rootObject, AbstractExecutableTest? test, CancellationToken cancellationToken)
    {
        // Keep changes to ambient state made by getters local to nested initialization.
        var graph = _objectGraphDiscoveryService.DiscoverNestedObjectGraph(rootObject, CancellationToken.None);

        foreach (var depth in graph.GetDepthsDescending())
        {
            if (depth == 0)
            {
                continue; // The root is initialized by the caller
            }

            var objectsAtDepth = graph.GetObjectsAtDepth(depth);
            var tasks = new List<Task>();
            foreach (var obj in objectsAtDepth)
            {
                tasks.Add(ObjectInitializer.InitializeAsync(obj, cancellationToken, test).AsTask());
            }

            if (tasks.Count > 0)
            {
                HoldGraph(graph, objectsAtDepth);
                await AwaitInitializationAsync(Task.WhenAll(tasks), test);
            }
        }

        return graph;
    }

    #endregion

    #region Phase 3: Object Initialization

    /// <summary>
    /// Injects properties into an object without calling IAsyncInitializer.
    /// Used during test discovery to prepare data sources without triggering async initialization.
    /// </summary>
    public async ValueTask<T> InjectPropertiesAsync<T>(
        T obj,
        ConcurrentDictionary<string, object?>? objectBag = null,
        MethodMetadata? methodMetadata = null,
        TestContextEvents? events = null,
        CancellationToken cancellationToken = default) where T : notnull
    {
        if (obj == null)
        {
            throw new ArgumentNullException(nameof(obj));
        }

        // Nothing to inject: skip the placeholder bag/events allocations and the injector walk.
        if (!PropertyInjectionCache.HasInjectableProperties(obj.GetType()))
        {
            return obj;
        }

        objectBag ??= new ConcurrentDictionary<string, object?>();
        events ??= new TestContextEvents();

        // Only inject properties, do not call IAsyncInitializer
        await PropertyInjector.InjectPropertiesAsync(obj, objectBag, methodMetadata, events, cancellationToken);

        return obj;
    }

    /// <summary>
    /// Ensures an object is fully initialized (property injection + IAsyncInitializer).
    /// Thread-safe with fast-path for already-initialized objects.
    /// Called during test execution to initialize all IAsyncInitializer objects.
    /// </summary>
    public async ValueTask<T> EnsureInitializedAsync<T>(
        T obj,
        ConcurrentDictionary<string, object?>? objectBag = null,
        MethodMetadata? methodMetadata = null,
        TestContextEvents? events = null,
        CancellationToken cancellationToken = default) where T : notnull
    {
        if (obj == null)
        {
            throw new ArgumentNullException(nameof(obj));
        }

        // Fast path: already processed by this service
        if (_initializationTasks.TryGetValue(obj, out var existingTcs) && existingTcs.Task.IsCompleted)
        {
            if (existingTcs.Task.IsFaulted || existingTcs.Task.IsCanceled)
            {
                await existingTcs.Task.ConfigureAwait(false);
            }

            // EnsureInitializedAsync is only called during discovery (from PropertyInjector).
            // If the object is shared and has already been processed, just return it.
            // Regular IAsyncInitializer objects will be initialized during execution via InitializeTrackedObjectsAsync.
            return obj;
        }

        // Slow path: need to initialize
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Lock instead of GetValue(obj, _ => tcs) so the slow path does not allocate a closure.
        lock (_initializationTasks)
        {
            if (!_initializationTasks.TryGetValue(obj, out existingTcs))
            {
                _initializationTasks.Add(obj, tcs);
                existingTcs = tcs;
            }
        }

        if (existingTcs == tcs)
        {
            try
            {
                await InitializeObjectCoreAsync(obj, objectBag, methodMetadata, events, cancellationToken);
                tcs.SetResult(true);
            }
            catch (OperationCanceledException)
            {
                // Do NOT remove from cache - the cancelled TCS stays so subsequent
                // callers get the cancellation immediately. Retrying can cause hangs
                // when InitializeAsync partially initialized resources (#4715).
                tcs.SetCanceled();
                throw;
            }
            catch (Exception ex)
            {
                // Do NOT remove from cache - the faulted TCS stays so subsequent
                // callers get the same error immediately. Retrying can cause hangs
                // when InitializeAsync partially initialized resources (#4715).
                tcs.SetException(ex);
                throw;
            }
        }
        else
        {
            await existingTcs.Task.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }

        return obj;
    }

    /// <summary>
    /// Core initialization: property injection + IAsyncDiscoveryInitializer only.
    /// Regular IAsyncInitializer objects are NOT initialized here - they are deferred to execution phase.
    /// </summary>
    private async Task InitializeObjectCoreAsync(
        object obj,
        ConcurrentDictionary<string, object?>? objectBag,
        MethodMetadata? methodMetadata,
        TestContextEvents? events,
        CancellationToken cancellationToken)
    {
        objectBag ??= new ConcurrentDictionary<string, object?>();
        events ??= new TestContextEvents();

        // Let exceptions propagate naturally - don't wrap in InvalidOperationException
        // This aligns with ObjectInitializer behavior and provides cleaner stack traces

        // Step 1: Inject properties
        await PropertyInjector.InjectPropertiesAsync(obj, objectBag, methodMetadata, events, cancellationToken);

        // Static fixtures need the exact discovery identities for ownership and cleanup.
        if (events.StaticDiscovery is { } discover && obj is not IDataSourceAttribute)
        {
            await discover(obj, cancellationToken);
            return;
        }

        // Step 2: Initialize nested objects depth-first (discovery-only)
        await InitializeNestedObjectsAsync(obj, ObjectInitializer.InitializeForDiscoveryAsync, cancellationToken);

        // Step 3: Call IAsyncDiscoveryInitializer only (not regular IAsyncInitializer)
        // Regular IAsyncInitializer objects are deferred to execution phase via InitializeTestObjectsAsync
        await ObjectInitializer.InitializeForDiscoveryAsync(obj, cancellationToken);
    }

    /// <summary>
    /// Shared implementation for nested object initialization (DRY).
    /// Discovers nested objects and initializes them depth-first using the provided initializer.
    /// </summary>
    /// <param name="rootObject">The root object to discover nested objects from.</param>
    /// <param name="initializer">The initializer function to call for each object.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    private Task InitializeNestedObjectsAsync(
        object rootObject,
        Func<object?, CancellationToken, ValueTask> initializer,
        CancellationToken cancellationToken)
    {
        // Plain objects (e.g. a test class with no injected/initializer properties) have no nested
        // graph — skip building one and the async state machine that walks it.
        if (!ObjectGraphDiscoverer.MayHaveNestedObjects(rootObject.GetType()))
        {
            return Task.CompletedTask;
        }

        return InitializeNestedObjectsCoreAsync(rootObject, initializer, cancellationToken);
    }

    private async Task InitializeNestedObjectsCoreAsync(
        object rootObject,
        Func<object?, CancellationToken, ValueTask> initializer,
        CancellationToken cancellationToken)
    {
        // Keep changes to ambient state made by getters local to nested initialization.
        var graph = _objectGraphDiscoveryService.DiscoverNestedObjectGraph(rootObject, cancellationToken);
        await InitializeGraphAsync(graph, initializer, cancellationToken);
    }

    private static async Task InitializeGraphAsync(ObjectGraph graph,
        Func<object?, CancellationToken, ValueTask> initializer, CancellationToken cancellationToken)
    {
        // Initialize from deepest to shallowest (skip depth 0 which is the root itself)
        foreach (var depth in graph.GetDepthsDescending())
        {
            if (depth == 0)
            {
                continue; // Root handled separately
            }

            var objectsAtDepth = graph.GetObjectsAtDepth(depth);

            // Pre-allocate task list without LINQ Select
            var tasks = new List<Task>();
            foreach (var obj in objectsAtDepth)
            {
                tasks.Add(initializer(obj, cancellationToken).AsTask());
            }

            if (tasks.Count > 0)
            {
                HoldGraph(graph, objectsAtDepth);
                await Task.WhenAll(tasks);
            }
        }
    }

    #endregion

    #region Phase 4: Cleanup

    /// <summary>
    /// Cleans up after test execution.
    /// Decrements reference counts and disposes objects when count reaches zero.
    /// </summary>
    public Task<List<Exception>?> CleanupTestAsync(TestContext testContext)
    {
        return _objectTracker.UntrackObjects(testContext).AsTask();
    }

    #endregion
}
