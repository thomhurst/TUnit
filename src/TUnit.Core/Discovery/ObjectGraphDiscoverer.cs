using System.Collections.Concurrent;
#if NET8_0_OR_GREATER
using System.Collections.Frozen;
#endif
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.ExceptionServices;
using TUnit.Core.Extensions;
using TUnit.Core.Interfaces;
using TUnit.Core.Interfaces.SourceGenerator;
using TUnit.Core.PropertyInjection;
using TUnit.Core.Tracking;

namespace TUnit.Core.Discovery;

/// <summary>
/// Represents an error that occurred during object graph discovery.
/// </summary>
/// <param name="TypeName">The name of the type being inspected.</param>
/// <param name="PropertyName">The name of the property that failed to access.</param>
/// <param name="ErrorMessage">The error message.</param>
/// <param name="Exception">The exception that occurred.</param>
internal readonly record struct DiscoveryError(string TypeName, string PropertyName, string ErrorMessage, Exception Exception);

/// <summary>
/// Centralized service for discovering and organizing object graphs.
/// Consolidates duplicate graph traversal logic from ObjectGraphDiscoveryService and TrackableObjectGraphProvider.
/// Follows Single Responsibility Principle - only discovers objects, doesn't modify them.
/// </summary>
/// <remarks>
/// <para>
/// This class is thread-safe and uses cached reflection for performance.
/// Objects are organized by their nesting depth in the hierarchy:
/// </para>
/// <list type="bullet">
/// <item><description>Depth 0: Root objects (class args, method args, property values)</description></item>
/// <item><description>Depth 1+: Nested objects found in properties of objects at previous depth</description></item>
/// </list>
/// <para>
/// Discovery errors (e.g., property access failures) are collected in <see cref="GetDiscoveryErrors"/>
/// rather than thrown, allowing discovery to continue despite individual property failures.
/// </para>
/// </remarks>
internal sealed class ObjectGraphDiscoverer : IObjectGraphTracker
{
    /// <summary>
    /// Maximum recursion depth for object graph discovery.
    /// Prevents stack overflow on deep or circular object graphs.
    /// </summary>
    private const int MaxRecursionDepth = 50;

    // Reference equality comparer for object tracking (ignores Equals overrides)
    private static readonly Helpers.ReferenceEqualityComparer<object> ReferenceComparer = Helpers.ReferenceEqualityComparer<object>.Instance;

    // Types to skip during discovery (primitives, strings, system types).
    // Frozen on net8+ for faster lookups; this set is read-many during per-test traversal.
#if NET8_0_OR_GREATER
    private static readonly System.Collections.Frozen.FrozenSet<Type> SkipTypes =
#else
    private static readonly HashSet<Type> SkipTypes =
#endif
        new HashSet<Type>
        {
            typeof(string),
            typeof(decimal),
            typeof(DateTime),
            typeof(DateTimeOffset),
            typeof(TimeSpan),
            typeof(Guid)
        }
#if NET8_0_OR_GREATER
        .ToFrozenSet()
#endif
        ;

    // Thread-safe collection of discovery errors for diagnostics
    private static readonly ConcurrentBag<DiscoveryError> DiscoveryErrors = [];

    // Memoize ShouldSkipType — Namespace.StartsWith("System") is expensive when repeated
    // across every per-test initializer traversal.
    private static readonly ConcurrentDictionary<Type, bool> ShouldSkipTypeCache = new();

    // Cached flattened InitializerPropertyInfo[] for each type, including base-class
    // properties with derived-first precedence. Traversal would otherwise walk the
    // inheritance chain and allocate a HashSet<string> on every call.
    // Both paths exclude getters handled by injection once per runtime type.
    private readonly record struct InitializerPlan(InitializerPropertyInfo[]? Generated, PropertyInfo[]? Reflected);
    private static readonly ConcurrentDictionary<Type, InitializerPlan> FlattenedInitializerPropertiesCache = new();

    /// <summary>
    /// Gets all discovery errors that occurred during object graph traversal.
    /// Useful for debugging and diagnostics when property access fails.
    /// </summary>
    /// <returns>A read-only list of discovery errors.</returns>
    public static IReadOnlyList<DiscoveryError> GetDiscoveryErrors()
    {
        return DiscoveryErrors.ToArray();
    }

    /// <summary>
    /// Clears all recorded discovery errors. Call at end of test session.
    /// </summary>
    public static void ClearDiscoveryErrors()
    {
        DiscoveryErrors.Clear();
    }

    /// <summary>
    /// Delegate for adding discovered objects to collections.
    /// Returns true if the object was newly added (not a duplicate).
    /// </summary>
    private delegate bool TryAddObjectFunc(object obj, int depth);

    /// <summary>
    /// Delegate for recursive discovery after an object is added.
    /// </summary>
    private delegate void RecurseFunc(object obj, int depth);

    /// <summary>
    /// Delegate for processing a root object after it's been added.
    /// </summary>
    private delegate void RootObjectCallback(object obj);

    /// <inheritdoc />
    public ObjectGraph DiscoverObjectGraph(TestContext testContext, CancellationToken cancellationToken = default)
    {
        var objectsByDepth = new Dictionary<int, HashSet<object>>();
        var visitedObjects = new HashSet<object>(ReferenceComparer);

        // Standard mode add callback (thread-safe)
        bool TryAddStandard(object obj, int depth)
        {
            if (!visitedObjects.Add(obj))
            {
                return false;
            }

            TryAddToHashSet(objectsByDepth, depth, obj);

            return true;
        }

        // Collect root-level objects and discover nested objects
        CollectRootObjects(
            testContext.Metadata.TestDetails,
            TryAddStandard,
            obj => DiscoverNestedObjects(obj, objectsByDepth, visitedObjects, currentDepth: 1, cancellationToken),
            cancellationToken);

        return new ObjectGraph(objectsByDepth);
    }

    /// <inheritdoc />
    public ObjectGraph DiscoverNestedObjectGraph(object rootObject, CancellationToken cancellationToken = default)
    {
        var objectsByDepth = new Dictionary<int, HashSet<object>>();
        var visitedObjects = new HashSet<object>(ReferenceComparer);

        if (visitedObjects.Add(rootObject))
        {
            TryAddToHashSet(objectsByDepth, 0, rootObject);

            if (MayHaveNestedObjects(rootObject.GetType()))
            {
                DiscoverNestedObjects(rootObject, objectsByDepth, visitedObjects, currentDepth: 1, cancellationToken);
            }
        }

        return new ObjectGraph(objectsByDepth);
    }

    /// <summary>
    /// Discovers objects and adds them to the existing tracked objects dictionary.
    /// Used by TrackableObjectGraphProvider to populate TestContext.TrackedObjects.
    /// </summary>
    /// <param name="testContext">The test context to discover objects from.</param>
    /// <param name="cancellationToken">Cancellation token for the operation.</param>
    /// <returns>The tracked objects dictionary (same as testContext.TrackedObjects).</returns>
    public SortedList<int, HashSet<object>> DiscoverAndTrackObjects(TestContext testContext, CancellationToken cancellationToken = default)
        => TrackObjectsCore(testContext, discoverNested: true, cancellationToken);

    /// <inheritdoc />
    public SortedList<int, HashSet<object>> TrackRootObjects(TestContext testContext)
        // No nested traversal: reading the roots' properties is what failed.
        => TrackObjectsCore(testContext, discoverNested: false, CancellationToken.None);

    internal SortedList<int, HashSet<object>> DiscoverStaticPropertyTrackableObjects(object root, CancellationToken cancellationToken)
        => DiscoverTrackableObjectGraph(root, cancellationToken);

    internal SortedList<int, HashSet<object>> DiscoverTrackableObjectGraph(object root, CancellationToken cancellationToken, bool retainPartialGraphOnError = false)
    {
        var objects = new SortedList<int, HashSet<object>> { [0] = new(ReferenceComparer) { root } };
        try
        {
            DiscoverNestedObjectsForTracking(root, objects, 1, cancellationToken, retainPartialGraphOnError);
        }
        catch when (retainPartialGraphOnError && !cancellationToken.IsCancellationRequested)
        {
            // A failed factory already has an error to report. Retain the root and anything
            // discovered before traversal failed without replacing that original error.
        }
        return objects;
    }

    // Failed assignments need actual dependencies: aliases can reach the same value at
    // different depths, and a cycle can put both parent and child in the final bucket.
    internal static List<(object Value, HashSet<object> Dependencies)> DiscoverPropertyCleanup(IEnumerable<object> roots, Dictionary<object, List<object>>? captured = null)
    {
        // Discover each identity at its shortest distance from the root. A long path
        // listed first must not exhaust the getter budget for a shallower alias.
        var edges = new Dictionary<object, List<object>>(ReferenceComparer);
        var order = new List<(object Value, HashSet<object> Dependencies)>();
        var pending = new Queue<(object Item, int Depth)>();
        foreach (var root in roots)
        {
            if (edges.ContainsKey(root)) continue;
            edges.Add(root, []);
            pending.Enqueue((root, 1));
        }
        while (pending.Count > 0)
        {
            var (item, depth) = pending.Dequeue();
            order.Add((item, new HashSet<object>(ReferenceComparer)));
            var children = edges[item];
            void AddDependency(object child, int childDepth)
            {
                children.Add(child);
                if (edges.ContainsKey(child)) return;
                edges.Add(child, []);
                pending.Enqueue((child, childDepth));
            }

            try
            {
                if (CheckRecursionDepth(item, depth) && MayHaveNestedObjects(item.GetType()))
                {
                    // This pass can defer another scope sharing the same objects.
                    // Reuse its getter results, keeping the new root's depth budget.
                    if (captured != null)
                    {
                        if (captured.TryGetValue(item, out var previous))
                        {
                            foreach (var child in previous) AddDependency(child, depth + 1);
                            continue;
                        }
                        captured.Add(item, children);
                    }
                    TraverseInjectableProperties(item, static (_, _) => true, AddDependency, depth, default, useSourceRegistrarCheck: true, retainPartialGraphOnError: true);
                    TraverseInitializerProperties(item, static (_, _) => true, AddDependency, depth, default, retainPartialGraphOnError: true);
                }
            }
            catch
            {
                // A failed property plan must not replace the original setter error.
            }
        }

        // A cycle member can reach a service only through a back-edge. Follow the
        // captured edges from each node without re-reading getters or recursing.
        var stack = new Stack<object>();
        foreach (var (item, dependencies) in order)
        {
            dependencies.Add(item);
            stack.Push(item);
            while (stack.Count > 0)
            {
                foreach (var child in edges[stack.Pop()])
                    if (dependencies.Add(child)) stack.Push(child);
            }
            dependencies.Remove(item);
        }

        // A child reaches strictly fewer nodes than its parent unless they share
        // a cycle. Break ties in reverse discovery order so the root registers last.
        order.Reverse();
        return order.OrderBy(entry => entry.Dependencies.Count).ToList();
    }

    private SortedList<int, HashSet<object>> TrackObjectsCore(TestContext testContext, bool discoverNested, CancellationToken cancellationToken)
    {
        var visitedObjects = testContext.TrackedObjects;

        var testDetails = testContext.Metadata.TestDetails;
        if (testDetails.TestClassArguments.Length == 0
            && testDetails.TestMethodArguments.Length == 0
            && testDetails.TestClassInjectedPropertyArguments.Count == 0
            && testDetails.UnreceivedDataRowObjects.Length == 0)
        {
            // No root objects, so nothing to discover — skip the traversal closures.
            return visitedObjects;
        }

        TryAddObjectFunc tryAdd = (obj, depth) => TryAddToHashSet(visitedObjects, depth, obj);
        RootObjectCallback onRootObjectAdded = discoverNested
            ? obj => DiscoverNestedObjectsForTracking(obj, visitedObjects, 1, cancellationToken)
            : static _ => { };

        // Collect root-level objects and discover nested objects for tracking
        CollectRootObjects(testDetails, tryAdd, onRootObjectAdded, cancellationToken);

        // Row objects that the test never receives (a failed test's row, or a class row that only a
        // temporary instance used) are tracked here only, never initialized: tracking them gives them
        // the same reference-counted disposal as arguments, so they are disposed when the test completes
        // unless another test still holds a shared instance (#7123, #7157).
        if (testDetails.UnreceivedDataRowObjects.Length > 0)
        {
            TrackUnreceivedDataRowObjects(testContext, visitedObjects, tryAdd, onRootObjectAdded, cancellationToken);
        }

        return visitedObjects;
    }

    private static void TrackUnreceivedDataRowObjects(
        TestContext testContext,
        SortedList<int, HashSet<object>> visitedObjects,
        TryAddObjectFunc tryAdd,
        RootObjectCallback onRootObjectAdded,
        CancellationToken cancellationToken)
    {
        // Objects the test receives were added above. Anything this step adds is reachable only from the
        // unreceived rows, so execution must not initialize it: it may already be disposed, for example
        // by the temporary instance that used it (#7157).
        var receivedObjects = new HashSet<object>(ReferenceComparer);
        foreach (var bucket in visitedObjects.Values)
        {
            receivedObjects.UnionWith(bucket);
        }

        ProcessRootCollection(testContext.Metadata.TestDetails.UnreceivedDataRowObjects, tryAdd, onRootObjectAdded, cancellationToken);

        HashSet<object>? disposalOnly = null;
        foreach (var bucket in visitedObjects.Values)
        {
            foreach (var obj in bucket)
            {
                if (!receivedObjects.Contains(obj))
                {
                    (disposalOnly ??= new HashSet<object>(ReferenceComparer)).Add(obj);
                }
            }
        }

        if (disposalOnly is not null)
        {
            testContext.DisposalOnlyTrackedObjects = disposalOnly;
        }
    }

    /// <summary>
    /// Recursively discovers nested objects that have injectable properties OR implement IAsyncInitializer.
    /// Uses consolidated TraverseInjectableProperties and TraverseInitializerProperties methods.
    /// </summary>
    private void DiscoverNestedObjects(
        object obj,
        Dictionary<int, HashSet<object>> objectsByDepth,
        HashSet<object> visitedObjects,
        int currentDepth,
        CancellationToken cancellationToken)
    {
        if (!CheckRecursionDepth(obj, currentDepth))
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();

        // Nothing can be found beneath this object (e.g. a primitive argument) — skip the
        // traversal and its per-call closures.
        if (!MayHaveNestedObjects(obj.GetType()))
        {
            return;
        }

        DiscoverNestedObjectsCore(obj, objectsByDepth, visitedObjects, currentDepth, cancellationToken);
    }

    private void DiscoverNestedObjectsCore(
        object obj,
        Dictionary<int, HashSet<object>> objectsByDepth,
        HashSet<object> visitedObjects,
        int currentDepth,
        CancellationToken cancellationToken)
    {
        // Standard mode add callback: visitedObjects + objectsByDepth + allObjects (thread-safe)
        bool TryAddStandard(object value, int depth)
        {
            if (!visitedObjects.Add(value))
            {
                return false;
            }

            TryAddToHashSet(objectsByDepth, depth, value);

            return true;
        }

        // Recursive callback
        void Recurse(object value, int depth)
        {
            DiscoverNestedObjects(value, objectsByDepth, visitedObjects, depth, cancellationToken);
        }

        // Traverse injectable properties (useSourceRegistrarCheck = false)
        TraverseInjectableProperties(obj, TryAddStandard, Recurse, currentDepth, cancellationToken, useSourceRegistrarCheck: false);

        // Also discover nested IAsyncInitializer objects from ALL properties
        TraverseInitializerProperties(obj, TryAddStandard, Recurse, currentDepth, cancellationToken);
    }

    /// <summary>
    /// Discovers nested objects for tracking (uses HashSet pattern for compatibility with TestContext.TrackedObjects).
    /// Uses consolidated TraverseInjectableProperties and TraverseInitializerProperties methods.
    /// </summary>
    private void DiscoverNestedObjectsForTracking(
        object obj,
        IDictionary<int, HashSet<object>> visitedObjects,
        int currentDepth,
        CancellationToken cancellationToken,
        bool retainPartialGraphOnError = false)
    {
        if (!CheckRecursionDepth(obj, currentDepth)) return;
        cancellationToken.ThrowIfCancellationRequested();
        if (!MayHaveNestedObjects(obj.GetType())) return;

        bool TryAdd(object value, int depth) => TryAddToHashSet(visitedObjects, depth, value);
        void Recurse(object value, int depth) =>
            DiscoverNestedObjectsForTracking(value, visitedObjects, depth, cancellationToken, retainPartialGraphOnError);

        TraverseInjectableProperties(obj, TryAdd, Recurse, currentDepth, cancellationToken, useSourceRegistrarCheck: true, retainPartialGraphOnError);
        TraverseInitializerProperties(obj, TryAdd, Recurse, currentDepth, cancellationToken, retainPartialGraphOnError);
    }

    /// <summary>
    /// Returns an owner's initializer graph without changing the objects or registering ownership.
    /// Injected values anywhere in the graph remain TUnit-owned, including aliases reached first
    /// through an ordinary initializer property.
    /// </summary>
    internal static HashSet<object> DiscoverOwnedObjects(object[] roots, IEnumerable<object?> injectedRoots, HashSet<object>? knownInjected = null, bool retainPartialGraphOnError = false)
    {
        var injected = knownInjected ?? new HashSet<object>(ReferenceComparer);
        foreach (var value in injectedRoots)
            if (value is not null) injected.Add(value);

        var visited = new HashSet<object>(ReferenceComparer);
        bool Visit(object value, int _) => visited.Add(value);
        bool AddInjected(object value, int _)
        {
            injected.Add(value);
            return visited.Add(value);
        }
        void FindInjected(object value, int depth)
        {
            if (!CheckRecursionDepth(value, depth) || !MayHaveNestedObjects(value.GetType())) return;
            PropertyAssignment.IncludeFailedAssignments(value, injected);
            TraverseInjectableProperties(value, AddInjected, FindInjected, depth, default, useSourceRegistrarCheck: true, retainPartialGraphOnError);
            TraverseInitializerProperties(value, Visit, FindInjected, depth, default, retainPartialGraphOnError);
        }
        foreach (var root in roots)
            if (visited.Add(root)) FindInjected(root, 1);

        var owned = new HashSet<object>(roots, ReferenceComparer);
        bool AddOwned(object value, int _) => !injected.Contains(value) && owned.Add(value);
        void FindOwned(object value, int depth)
        {
            if (!CheckRecursionDepth(value, depth) || !MayHaveNestedObjects(value.GetType())) return;
            TraverseInitializerProperties(value, AddOwned, FindOwned, depth, default, retainPartialGraphOnError);
        }
        foreach (var root in roots) FindOwned(root, 1);
        return owned;
    }

    /// <summary>
    /// Clears all caches. Called at end of test session to release memory.
    /// </summary>
    public static void ClearCache()
    {
        PropertyCacheManager.ClearCache();
        TypeHierarchyCache.Clear();
        ShouldSkipTypeCache.Clear();
        FlattenedInitializerPropertiesCache.Clear();
        MayHaveNestedObjectsCache.Clear();
        ClearDiscoveryErrors();
    }

    // Memoized per type: whether DiscoverNestedObjects could find anything beneath an instance.
    private static readonly ConcurrentDictionary<Type, bool> MayHaveNestedObjectsCache = new();

    /// <summary>
    /// Returns <c>false</c> when <see cref="DiscoverNestedObjectGraph"/> is guaranteed to find nothing
    /// beneath an instance of <paramref name="type"/> (no injectable properties and no property that
    /// could hold an <see cref="IAsyncInitializer"/>). Lets callers skip building a graph — two
    /// collections, a set and several closures — for the common plain test class.
    /// Mirrors the traversal rules of <see cref="DiscoverNestedObjects"/> exactly.
    /// </summary>
    internal static bool MayHaveNestedObjects(Type type)
        => MayHaveNestedObjectsCache.GetOrAdd(type, static t =>
        {
            if (PropertyInjectionCache.GetOrCreatePlan(t).HasProperties)
            {
                return true;
            }

            if (ShouldSkipType(t))
            {
                return false;
            }

            var plan = GetFlattenedInitializerProperties(t);
            return plan.Generated is { Length: > 0 } || plan.Reflected is { Length: > 0 };
        });

    internal static bool IsSimpleValue(Type type) => type.IsPrimitive || SkipTypes.Contains(type);

    /// <summary>
    /// Checks if a type should be skipped during discovery. Result is memoized per type —
    /// the underlying check (Namespace.StartsWith) is stable for any given type.
    /// </summary>
    private static bool ShouldSkipType(Type type)
        => ShouldSkipTypeCache.GetOrAdd(type, static t =>
            IsSimpleValue(t) ||
            t.Namespace?.StartsWith("System", StringComparison.Ordinal) == true);

    /// <summary>
    /// Add to HashSet at specified depth. Returns true if added (not duplicate).
    /// </summary>
    private static bool TryAddToHashSet(IDictionary<int, HashSet<object>> dict, int depth, object obj)
    {
        var hashSet = dict.GetOrAdd(depth, _ => new HashSet<object>(ReferenceComparer));
        return hashSet.Add(obj);
    }

    #region Consolidated Traversal Methods (DRY)

    /// <summary>
    /// Checks recursion depth guard. Returns false if depth exceeded (caller should return early).
    /// </summary>
    private static bool CheckRecursionDepth(object obj, int currentDepth)
    {
        if (currentDepth > MaxRecursionDepth)
        {
#if DEBUG
            Debug.WriteLine($"[ObjectGraphDiscoverer] Max recursion depth ({MaxRecursionDepth}) reached for type '{obj.GetType().Name}'");
#endif
            return false;
        }

        return true;
    }

    /// <summary>
    /// Unified traversal for injectable properties (from PropertyInjectionCache).
    /// Eliminates duplicate code between DiscoverNestedObjects and DiscoverNestedObjectsForTracking.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Property discovery handles both AOT and reflection modes")]
    private static void TraverseInjectableProperties(
        object obj,
        TryAddObjectFunc tryAdd,
        RecurseFunc recurse,
        int currentDepth,
        CancellationToken cancellationToken,
        bool useSourceRegistrarCheck,
        bool retainPartialGraphOnError = false)
    {
        var plan = PropertyInjectionCache.GetOrCreatePlan(obj.GetType());

        if (!plan.HasProperties && !useSourceRegistrarCheck)
        {
            return;
        }

        // Both modes should use source-gen ONLY if we actually have source-generated properties.
        // This ensures fallback to reflection when source-gen is enabled but no metadata was generated
        // for a specific type (e.g., user's WebApplicationFactory that wasn't processed by the generator).
        bool useSourceGen = plan.SourceGeneratedProperties.Length > 0;

        if (useSourceGen)
        {
            TraverseSourceGeneratedProperties(obj, plan.SourceGeneratedProperties, tryAdd, recurse, currentDepth, cancellationToken, retainPartialGraphOnError);
        }
        else if (plan.ReflectionProperties.Length > 0)
        {
            TraverseReflectionProperties(obj, plan.ReflectionProperties, tryAdd, recurse, currentDepth, cancellationToken, retainPartialGraphOnError);
        }
    }

    /// <summary>
    /// Traverses source-generated properties and discovers nested objects.
    /// Extracted for reduced complexity in TraverseInjectableProperties.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Property discovery handles both AOT and reflection modes")]
    private static void TraverseSourceGeneratedProperties(
        object obj,
        PropertyInjectionMetadata[] sourceGeneratedProperties,
        TryAddObjectFunc tryAdd,
        RecurseFunc recurse,
        int currentDepth,
        CancellationToken cancellationToken,
        bool retainPartialGraphOnError)
    {
        foreach (var metadata in sourceGeneratedProperties)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                // Use the compile-time-generated getter when the source generator emitted one,
                // otherwise fall back to a cached reflection-based getter. Eliminates the
                // per-test Type.GetProperty reflection lookup on the hot path.
                // null getter => property is not readable; skip.
                var getter = metadata.GetOrCreateGetter();
                if (getter is null)
                {
                    continue;
                }

                var value = getter(obj);
                if (value != null && tryAdd(value, currentDepth))
                {
                    recurse(value, currentDepth + 1);
                }
            }
            catch when (retainPartialGraphOnError && !cancellationToken.IsCancellationRequested)
            {
                // Failed-row cleanup must still discover independent sibling properties.
            }
        }
    }

    /// <summary>
    /// Traverses reflection-based properties and discovers nested objects.
    /// Extracted for reduced complexity in TraverseInjectableProperties.
    /// </summary>
    private static void TraverseReflectionProperties(
        object obj,
        ReflectedInjection[] reflectionProperties,
        TryAddObjectFunc tryAdd,
        RecurseFunc recurse,
        int currentDepth,
        CancellationToken cancellationToken,
        bool retainPartialGraphOnError)
    {
        foreach (var prop in reflectionProperties)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (prop.Getter == null) continue;
                var value = prop.Getter(obj);
                if (value != null && tryAdd(value, currentDepth))
                {
                    recurse(value, currentDepth + 1);
                }
            }
            catch when (retainPartialGraphOnError && !cancellationToken.IsCancellationRequested)
            {
                // Failed-row cleanup must still discover independent sibling properties.
            }
        }
    }

    /// <summary>
    /// Unified traversal for IAsyncInitializer objects (from all properties).
    /// Eliminates duplicate code between DiscoverNestedInitializerObjects and DiscoverNestedInitializerObjectsForTracking.
    /// </summary>
    /// <remarks>
    /// Uses source-generated metadata when available (AOT-compatible), falling back to reflection otherwise.
    /// Exceptions during property access are propagated to the caller with context about
    /// which type/property failed. This ensures data source initialization failures are
    /// properly reported as test failures rather than silently swallowed. Failed-row cleanup
    /// can opt into retaining partial graphs, continuing past failed getters to discover siblings.
    /// </remarks>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection fallback for nested initializers. In AOT, source-gen handles primary discovery.")]
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Reflection fallback for nested initializers. In AOT, source-gen handles primary discovery.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Reflection fallback for nested initializers. In AOT, source-gen handles primary discovery.")]
    private static void TraverseInitializerProperties(
        object obj,
        TryAddObjectFunc tryAdd,
        RecurseFunc recurse,
        int currentDepth,
        CancellationToken cancellationToken,
        bool retainPartialGraphOnError = false)
    {
        var type = obj.GetType();

        if (ShouldSkipType(type))
        {
            return;
        }

        // Fetch the pre-flattened source-gen property list for this type. The flattening
        // walks the inheritance chain once and caches the deduplicated result, so per-test
        // traversal does not re-walk BaseType nor allocate a HashSet<string>.
        var plan = GetFlattenedInitializerProperties(type);
        if (plan.Generated is { } flattened)
        {
            TraverseFlattenedInitializerProperties(obj, type, flattened, tryAdd, recurse, currentDepth, cancellationToken, retainPartialGraphOnError);
            return;
        }

        // No source-gen registration anywhere in the hierarchy → fall back to reflection.
        TraverseInitializerPropertiesViaReflection(obj, type, plan.Reflected!, tryAdd, recurse, currentDepth, cancellationToken, retainPartialGraphOnError);
    }

    // An inherited setter can have an excluded getter. The initializer pass
    // must not restore it through a base delegate or a reflected override.
    private static bool WasInjected(Type type, Type? declaringType, string name, Type propertyType)
    {
        if (declaringType == null) return false;
        var plan = PropertyInjectionCache.GetOrCreatePlan(type);
        foreach (var metadata in plan.SourceGeneratedProperties)
        {
            if (metadata.PropertyName == name && metadata.PropertyType == propertyType && SameGetter(metadata.ContainingType, declaringType, name, propertyType))
                return true;
        }
        foreach (var injection in plan.ReflectionProperties)
        {
            var property = injection.Property;
            if (property.Name == name && property.PropertyType == propertyType && SameGetter(property.DeclaringType, declaringType, name, propertyType))
                return true;
        }
        return false;
    }

    private static bool SameGetter(Type? injected, Type declared, string name, Type propertyType)
    {
        if (injected == declared) return true;
        // A base injection can dispatch to the override seen by the initializer
        // plan. A new property with the same signature has a different slot.
        if (injected == null || Getter(injected) is not { IsVirtual: true } first) return false;
        return Getter(declared) is { IsVirtual: true } second && first.GetBaseDefinition() == second.GetBaseDefinition();

        [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Only retained declarations can establish that two generated getters share a virtual slot.")]
        MethodInfo? Getter(Type owner)
        {
            var property = owner.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly,
                binder: null, propertyType, Type.EmptyTypes, modifiers: null);
            // A setter-only override still reads the getter from its base slot.
            if (property is { CanRead: false, SetMethod.IsVirtual: true } &&
                property.SetMethod.GetBaseDefinition().DeclaringType is { } origin && origin != owner)
                return Getter(origin);
            return property?.GetMethod;
        }
    }

    /// <summary>
    /// Returns the cached initializer getters for a type, falling back to reflection
    /// when no source-gen registration exists in the type's inheritance chain.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "Reflection fallback for types without source-generated metadata requires retained properties.")]
    private static InitializerPlan GetFlattenedInitializerProperties(Type type)
        => FlattenedInitializerPropertiesCache.GetOrAdd(type, static t =>
        {
            List<InitializerPropertyInfo>? merged = null;
            List<InitializerPropertyInfo>? genericCandidates = null;
            List<InitializerPropertyInfo>? fallbacks = null;
            HashSet<string>? seen = null;
            Dictionary<(string Name, Type Type), (Type Owner, PropertyInfo? Getter)>? replacements = null;
            Type? gapStart = null;

            for (var currentType = t; currentType != null && currentType != typeof(object); currentType = currentType.BaseType)
            {
                var (registered, hidden) = InitializerPropertyRegistry.GetRegistration(currentType);
                if (registered == null && hidden == null)
                {
                    gapStart ??= currentType;
                    continue;
                }

                // Manual registrations can leave an unregistered middle class as well as a leaf.
                if (gapStart != null)
                {
                    AddUnregisteredProperties(t, gapStart, currentType, ref replacements);
                    gapStart = null;
                }

                // A private property can hide a getter in this same registration. Descendants
                // still need that delegate if its declaring base has no metadata.
                if (hidden is { Length: > 0 })
                {
                    foreach (var signature in hidden)
                    {
                        if (signature.DeclaredOnly && currentType != t)
                            continue;

                        var key = (signature.Name, signature.PropertyType);
                        replacements ??= new();
                        // A consumer can copy a protected getter from a reference assembly
                        // that omits a nearer internal declaration in the implementation.
                        var owner = signature.Replacement?.DeclaringType ?? currentType;
                        if (!replacements.TryGetValue(key, out var previous) || owner.IsSubclassOf(previous.Owner))
                        {
                            // A public property is inherited even when its private getter is not.
                            // The declaring-type lookup still includes that accessor.
                            var replacement = signature.Replacement;
                            // A retired override identifies the owner of the exclusion only.
                            if (replacement != null && (!replacement.CanRead || (replacement.GetMethod is { IsPrivate: true } && owner != t)
                                || IsObsoleteGetter(replacement) || owner.GetCustomAttribute<ObsoleteAttribute>()?.IsError == true))
                                replacement = null;
                            replacements[key] = (owner, replacement);
                        }
                    }
                }

                if (registered != null)
                {
                    merged ??= new List<InitializerPropertyInfo>(registered.Length);
                    seen ??= new HashSet<string>(StringComparer.Ordinal);
                    foreach (var p in registered)
                    {
                        if (p.IsFallback && hidden != null && currentType.IsGenericType)
                            (genericCandidates ??= new()).Add(p);
                        else if (p.IsFallback && hidden != null)
                            (fallbacks ??= new()).Add(p);
                        else
                            AddIfVisible(p, generated: hidden != null, registeredOwner: currentType);
                    }
                }

                // A readable override can restore a signature even if the registration that
                // excluded it was the only one with knowledge of the plain base property.
                if (hidden is { Length: > 0 } && replacements != null)
                {
                    foreach (var signature in hidden)
                    {
                        if (signature.DeclaredOnly && currentType != t)
                            continue;
                        if (replacements.TryGetValue((signature.Name, signature.PropertyType), out var replacement) && replacement.Getter != null)
                            (fallbacks ??= new()).Add(CreateReplacement(replacement.Getter, true));
                    }
                }

                // Legacy registrations have no exclusion metadata. Check this level too
                // before accepting an ancestor delegate, after honoring its own selections.
                if (hidden == null)
                    gapStart = currentType;
            }

            // Exclusions alone must not disable reflection when no ancestor has metadata.
            if (merged == null || seen == null)
            {
                // Skip unrelated getters, which can have side effects such as starting a test host.
                var properties = PropertyCacheManager.GetCachedProperties(t);
                var excluded = ObsoleteOverrides(properties);
                var reflected = Array.FindAll(properties, p =>
                    typeof(IAsyncInitializer).IsAssignableFrom(p.PropertyType) && !WasInjected(t, p.DeclaringType, p.Name, p.PropertyType)
                    && excluded?.Contains(p.GetMethod!) != true
                    && !(IsObsoleteGetter(p) && p.IsDefined(typeof(IDataSourceAttribute), inherit: false)));
                return new InitializerPlan(null, reflected);
            }

            // A plain base has no registration to end the last gap. Its implementation can
            // still hide a copied getter with an internal member absent from the reference.
            if (gapStart != null && (fallbacks != null || genericCandidates != null))
                AddUnregisteredProperties(t, gapStart, null, ref replacements);

            // A library can register exclusions for internal members omitted from its reference
            // assembly. Check copied getters only after collecting the entire hierarchy.
            if (genericCandidates != null)
            {
                // Closed generics already selected inherited getters before generated bases.
                seen.Clear();
                foreach (var selected in merged)
                    seen.Add(selected.PropertyName);
                foreach (var candidate in genericCandidates)
                    AddIfVisible(candidate, generated: candidate.IsFallback);
            }

            if (fallbacks != null)
            {
                foreach (var getter in fallbacks)
                    AddIfVisible(getter, generated: true);
            }

            merged.RemoveAll(p => WasInjected(t, p.DeclaringType, p.PropertyName, p.PropertyType));
            return new InitializerPlan(merged.ToArray(), null);

            bool PreferGenericCopy(InitializerPropertyInfo property, Type owner)
            {
                if (genericCandidates == null) return false;
                // A reference assembly can omit a nearer internal declaration even when the
                // signature is identical. Compare only the first copy that could win replay.
                foreach (var copy in genericCandidates)
                {
                    if (!copy.IsFallback || copy.PropertyName != property.PropertyName) continue;
                    if (TryGetReplacement(copy, out var getter) && getter == null) continue;
                    var declaringType = getter?.DeclaringType ?? copy.DeclaringType;
                    return declaringType?.IsSubclassOf(owner) ?? (copy.PropertyType == property.PropertyType);
                }
                return false;
            }

            bool TryGetReplacement(InitializerPropertyInfo candidate, out PropertyInfo? getter)
            {
                getter = null;
                if (replacements == null || !replacements.TryGetValue((candidate.PropertyName, candidate.PropertyType), out var replacement)
                    || (candidate.DeclaringType != null && !candidate.DeclaringType.IsAssignableFrom(replacement.Owner)))
                    return false;
                getter = replacement.Getter;
                return true;
            }

            void AddIfVisible(InitializerPropertyInfo candidate, bool generated, Type? registeredOwner = null)
            {
                // Only generated registrations identify CLR-bound getters. A two-argument
                // registration can select a different object even if the property is hidden.
                // A deferred copy can restore a public getter above an older hider.
                if (generated && TryGetReplacement(candidate, out var getter))
                {
                    if (getter == null)
                        return;
                    candidate = CreateReplacement(getter, candidate.IsFallback);
                }

                if (!seen.Add(candidate.PropertyName)) return;
                // A two-argument registration supplies an explicit delegate even
                // when it copied the declaring type from generated metadata.
                if (!generated && candidate.DeclaringType != null)
                {
                    candidate = new InitializerPropertyInfo
                    {
                        PropertyName = candidate.PropertyName, PropertyType = candidate.PropertyType,
                        GetValue = candidate.GetValue, IsFallback = candidate.IsFallback
                    };
                }
                if (generated && registeredOwner != null && PreferGenericCopy(candidate, candidate.DeclaringType ?? registeredOwner))
                    genericCandidates!.Add(candidate);
                else
                    merged.Add(candidate);
            }

            static InitializerPropertyInfo CreateReplacement(PropertyInfo property, bool isFallback)
                => new()
                {
                    DeclaringType = property.DeclaringType,
                    PropertyName = property.Name,
                    PropertyType = property.PropertyType,
                    IsFallback = isFallback,
                    GetValue = obj => ReadReflectedGetter(property, obj)
                };
        });

    private static object? ReadReflectedGetter(PropertyInfo property, object instance)
    {
        try
        {
            return property.GetValue(instance);
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            // Match generated delegates, including the traversal's cancellation handling.
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    private static HashSet<MethodInfo>? ObsoleteOverrides(PropertyInfo[] properties)
    {
        HashSet<MethodInfo>? excluded = null;
        foreach (var property in properties)
        {
            if (property.GetMethod is not { IsVirtual: true } getter || getter.DeclaringType != property.DeclaringType || !IsObsoleteGetter(property))
                continue;

            // Covariant overrides can be their own base definition. Reflection reports
            // both property signatures with the same getter, unlike a new virtual slot.
            if (getter.GetBaseDefinition().DeclaringType != getter.DeclaringType || HasOtherSignature(properties, property, getter))
                (excluded ??= []).Add(getter);
        }
        return excluded;

        static bool HasOtherSignature(PropertyInfo[] properties, PropertyInfo property, MethodInfo getter)
            => Array.Exists(properties, other => other.PropertyType != property.PropertyType && other.GetMethod == getter);
    }

    private static bool IsObsoleteGetter(PropertyInfo property)
        => property.GetMethod is { } getter && (property.GetCustomAttribute<ObsoleteAttribute>()?.IsError == true || getter.GetCustomAttribute<ObsoleteAttribute>()?.IsError == true);

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Best-effort fallback for unregistered types. Only retained declarations can replace or exclude an ancestor.")]
    private static PropertyInfo[] GetUnregisteredProperties(Type type)
        => type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

    private static void AddUnregisteredProperties(Type type, Type gapStart, Type? registeredBase, ref Dictionary<(string Name, Type Type), (Type Owner, PropertyInfo? Getter)>? replacements)
    {
        var properties = GetUnregisteredProperties(type);
        var excluded = ObsoleteOverrides(properties);
        foreach (var property in properties)
        {
            var obsolete = property.GetMethod is { } getter && excluded?.Contains(getter) == true;
            var owner = obsolete ? property.GetMethod!.DeclaringType : property.DeclaringType;
            if (owner == null || !owner.IsAssignableFrom(gapStart) || property.GetIndexParameters().Length != 0)
                continue;
            // Keep the emitted delegate for public getters on plain bases.
            if (registeredBase == null ? property.GetMethod is { IsPublic: true } : owner.IsAssignableFrom(registeredBase))
                continue;
            // Ignore obsolete hiders, but suppress delegates that would call an obsolete override.
            if (!obsolete && IsObsoleteGetter(property))
            {
                // GetProperties hides same-signature declarations. Look behind an ignored
                // hider for an override that the inherited delegate would still invoke.
                for (var parent = owner.BaseType; parent != null && parent != registeredBase; parent = parent.BaseType)
                {
                    var inherited = GetUnregisteredProperties(parent);
                    var candidate = FindSignature(inherited, property);
                    if (candidate?.GetMethod is not { } method) break;
                    if (ObsoleteOverrides(inherited)?.Contains(method) != true)
                    {
                        if (!IsObsoleteGetter(candidate)) break;
                        continue;
                    }
                    owner = parent;
                    obsolete = true;
                    break;
                }
                if (!obsolete) continue;
            }

            // Only signatures in a registration are considered. A new property name on
            // an unregistered type does not add a dependency to a generated plan.
            var key = (property.Name, property.PropertyType);
            replacements ??= new();
            if (!replacements.TryGetValue(key, out var previous) || owner.IsSubclassOf(previous.Owner))
                replacements[key] = (owner, property.CanRead && !obsolete ? property : null);
        }

        static PropertyInfo? FindSignature(PropertyInfo[] properties, PropertyInfo property)
            => Array.Find(properties, p => p.Name == property.Name && p.PropertyType == property.PropertyType && p.GetIndexParameters().Length == 0);
    }

    /// <summary>
    /// Traverses the pre-flattened source-generated IAsyncInitializer properties.
    /// No per-call inheritance walk or HashSet allocation — that work was done once
    /// during flattening and cached in <see cref="FlattenedInitializerPropertiesCache"/>.
    /// </summary>
    private static void TraverseFlattenedInitializerProperties(
        object obj,
        Type type,
        InitializerPropertyInfo[] properties,
        TryAddObjectFunc tryAdd,
        RecurseFunc recurse,
        int currentDepth,
        CancellationToken cancellationToken,
        bool retainPartialGraphOnError = false)
    {
        foreach (var propInfo in properties)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var value = propInfo.GetValue(obj);
                if (value == null)
                {
                    continue;
                }

                if (value is IAsyncInitializer && tryAdd(value, currentDepth))
                {
                    recurse(value, currentDepth + 1);
                }
            }
            catch when (retainPartialGraphOnError && !cancellationToken.IsCancellationRequested)
            {
                // Failed-row cleanup must still visit independent sibling properties.
                // Normal discovery continues to report getter failures below.
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                DiscoveryErrors.Add(new DiscoveryError(type.Name, propInfo.PropertyName, ex.Message, ex));

                throw DataSourceException.FromNestedFailure(
                    $"Failed to access property '{propInfo.PropertyName}' on type '{type.Name}' during object graph discovery. " +
                    $"This may indicate that a data source or its nested dependencies failed to initialize. " +
                    $"See inner exception for details.",
                    ex);
            }
        }
    }

    /// <summary>
    /// Traverses IAsyncInitializer properties using reflection (fallback for non-source-generated types).
    /// </summary>
    private static void TraverseInitializerPropertiesViaReflection(
        object obj,
        Type type,
        PropertyInfo[] properties,
        TryAddObjectFunc tryAdd,
        RecurseFunc recurse,
        int currentDepth,
        CancellationToken cancellationToken,
        bool retainPartialGraphOnError = false)
    {
        foreach (var property in properties)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var value = ReadReflectedGetter(property, obj);
                if (value == null)
                {
                    continue;
                }

                // Only discover IAsyncInitializer objects
                if (value is IAsyncInitializer && tryAdd(value, currentDepth))
                {
                    recurse(value, currentDepth + 1);
                }
            }
            catch when (retainPartialGraphOnError && !cancellationToken.IsCancellationRequested)
            {
                // Failed-row cleanup must still visit independent sibling properties.
                // Normal discovery continues to report getter failures below.
            }
            catch (OperationCanceledException)
            {
                throw; // Propagate cancellation
            }
            catch (Exception ex)
            {
                // Record error for diagnostics (still available via GetDiscoveryErrors())
                DiscoveryErrors.Add(new DiscoveryError(type.Name, property.Name, ex.Message, ex));

                // Propagate the exception with context about which property failed
                // This ensures data source failures are reported as test failures
                throw DataSourceException.FromNestedFailure(
                    $"Failed to access property '{property.Name}' on type '{type.Name}' during object graph discovery. " +
                    $"This may indicate that a data source or its nested dependencies failed to initialize. " +
                    $"See inner exception for details.",
                    ex);
            }
        }
    }

    /// <summary>
    /// Collects root-level objects (class args, method args, properties) from test details.
    /// Eliminates duplicate loops in DiscoverObjectGraph and DiscoverAndTrackObjects.
    /// </summary>
    /// <remarks>
    /// For injected properties, only DIRECT test class properties (including inherited) are added at depth 0.
    /// Nested properties (properties of injected objects) are discovered through normal
    /// graph traversal at appropriate depths (1+), ensuring correct initialization order
    /// for nested IAsyncInitializer dependencies. See GitHub issue #4032.
    /// </remarks>
    private static void CollectRootObjects(
        TestDetails testDetails,
        TryAddObjectFunc tryAdd,
        RootObjectCallback onRootObjectAdded,
        CancellationToken cancellationToken)
    {
        // Process class arguments
        ProcessRootCollection(testDetails.TestClassArguments, tryAdd, onRootObjectAdded, cancellationToken);

        // Process method arguments
        ProcessRootCollection(testDetails.TestMethodArguments, tryAdd, onRootObjectAdded, cancellationToken);

        // Build set of types in the test class hierarchy (for identifying direct properties)
        var hierarchyTypes = GetTypeHierarchy(testDetails.ClassType);

        // Process ONLY direct test class injected properties at depth 0.
        // Nested properties will be discovered through normal graph traversal at depth 1+.
        // This ensures proper initialization order for nested IAsyncInitializer dependencies.
        foreach (var kvp in testDetails.TestClassInjectedPropertyArguments)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (kvp.Value == null)
            {
                continue;
            }

            // Check if this property belongs to the test class hierarchy (not nested object properties)
            // Cache key format: "{DeclaringType.FullName}.{PropertyName}"
            if (IsDirectProperty(kvp.Key, hierarchyTypes))
            {
                if (tryAdd(kvp.Value, 0))
                {
                    onRootObjectAdded(kvp.Value);
                }
            }
        }
    }

    /// <summary>
    /// Cache of type hierarchy sets keyed by <see cref="Type"/>. Per-type hierarchy is invariant,
    /// and each invocation otherwise allocates a fresh <see cref="HashSet{T}"/> of strings.
    /// Populated on first access per type and read-only thereafter. The stored
    /// <see cref="HashSet{T}"/> instance is shared — callers MUST treat it as read-only.
    /// (Not typed as <c>IReadOnlySet{T}</c> because netstandard2.0 lacks the interface and
    /// the only consumer, <see cref="IsDirectProperty"/>, needs the concrete type for
    /// <see cref="HashSet{T}.GetAlternateLookup"/> on newer TFMs.)
    /// </summary>
    private static readonly ConcurrentDictionary<Type, HashSet<string>> TypeHierarchyCache = new();

    /// <summary>
    /// Gets all types in the inheritance hierarchy from the given type up to (but not including) object.
    /// The returned <see cref="HashSet{T}"/> is shared across callers and MUST NOT be mutated.
    /// </summary>
    private static HashSet<string> GetTypeHierarchy(Type type)
        => TypeHierarchyCache.GetOrAdd(type, static t =>
        {
            var result = new HashSet<string>();
            var currentType = t;

            while (currentType != null && currentType != typeof(object))
            {
                if (currentType.FullName != null)
                {
                    result.Add(currentType.FullName);
                }

                currentType = currentType.BaseType;
            }

            return result;
        });

    /// <summary>
    /// Determines if a cache key represents a direct property (belonging to test class hierarchy)
    /// vs a nested property (belonging to an injected object).
    /// Cache key format: "{DeclaringType.FullName}.{PropertyName}"
    /// </summary>
    private static bool IsDirectProperty(string cacheKey, HashSet<string> hierarchyTypes)
    {
        // Find the last dot to separate type from property name
        var lastDotIndex = cacheKey.LastIndexOf('.');
        if (lastDotIndex <= 0)
        {
            return true; // Malformed key, treat as direct
        }

#if NET9_0_OR_GREATER
        var declaringTypeName = cacheKey.AsSpan()[..lastDotIndex];
        return hierarchyTypes.GetAlternateLookup<ReadOnlySpan<char>>().Contains(declaringTypeName);
#else
        var declaringTypeName = cacheKey.Substring(0, lastDotIndex);
        return hierarchyTypes.Contains(declaringTypeName);
#endif
    }

    /// <summary>
    /// Processes a collection of root objects, adding them to the graph and invoking callback.
    /// Extracted to eliminate duplicate iteration patterns in CollectRootObjects.
    /// </summary>
    private static void ProcessRootCollection<T>(
        IEnumerable<T> collection,
        TryAddObjectFunc tryAdd,
        RootObjectCallback onRootObjectAdded,
        CancellationToken cancellationToken)
    {
        foreach (var item in collection)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProcessRootObject(item, tryAdd, onRootObjectAdded, cancellationToken, 0);
        }
    }

    private static void ProcessRootObject(
        object? item,
        TryAddObjectFunc tryAdd,
        RootObjectCallback onRootObjectAdded,
        CancellationToken cancellationToken,
        int tupleDepth)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (item is null || !tryAdd(item, 0))
        {
            return;
        }

        onRootObjectAdded(item);

        // A tuple is an argument container. Its elements retain the same lifecycle ownership
        // as separate row arguments, including disposable objects without an initializer.
        // Keep elements at root depth so wrapping a row does not alter initialization order.
        if (tupleDepth >= MaxRecursionDepth)
        {
            return;
        }

        if (item is Helpers.TupleArgument retained)
        {
            foreach (var element in retained.Elements)
            {
                ProcessRootObject(element, tryAdd, onRootObjectAdded, cancellationToken, tupleDepth + 1);
            }
            return;
        }

#if NET
        if (item is System.Runtime.CompilerServices.ITuple tuple)
        {
            for (var i = 0; i < tuple.Length; i++)
            {
                ProcessRootObject(tuple[i], tryAdd, onRootObjectAdded, cancellationToken, tupleDepth + 1);
            }
        }
#else
        if (Helpers.TupleHelper.IsTupleType(item))
        {
            foreach (var element in Helpers.DataSourceHelpers.UnwrapTupleAot(item))
            {
                ProcessRootObject(element, tryAdd, onRootObjectAdded, cancellationToken, tupleDepth + 1);
            }
        }
#endif
    }

    #endregion
}
