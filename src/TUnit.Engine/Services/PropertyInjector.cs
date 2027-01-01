using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using TUnit.Core;
using TUnit.Core.Helpers;
using TUnit.Core.Interfaces;
using TUnit.Core.Interfaces.SourceGenerator;
using TUnit.Core.PropertyInjection;
using TUnit.Core.PropertyInjection.Initialization;

namespace TUnit.Engine.Services;

/// <summary>
/// Pure property injection service.
/// Follows Single Responsibility Principle - only injects property values, doesn't initialize objects.
/// Uses Lazy initialization to break circular dependencies without manual Initialize() calls.
/// </summary>
/// <remarks>
/// Depends on <see cref="IInitializationCallback"/> rather than a concrete service,
/// enabling testability and following Dependency Inversion Principle.
/// </remarks>
internal sealed class PropertyInjector
{
    private readonly Lazy<IInitializationCallback> _initializationCallback;
    private readonly string _testSessionId;

    // Object pool for visited dictionaries to reduce allocations
    private static readonly ConcurrentBag<ConcurrentDictionary<object, byte>> _visitedObjectsPool = new();

    // The data sources behind each object's injected properties, including those of its nested objects.
    // A filled property is not injected again, so tests that reuse the object get its sources from here.
    private readonly ConditionalWeakTable<object, List<object>> _injectedDataSources = new();

    private readonly ConditionalWeakTable<object, ConcurrentDictionary<string, PropertyState>> _propertyStates = new();

    // Tests register in parallel and can reach the same object through different arguments. Without a
    // gate, each could find a property empty and inject its own value, so the losing tests would not
    // hold the sources behind the surviving one.
    private sealed class PropertyState : IDisposable
    {
        private readonly SemaphoreSlim _gate = new(1, 1);

        // The value cannot show this for a value type: a default struct looks the same as one that was never injected.
        internal volatile bool ValueTypeInjected;

        // Another caller has held the gate, so it may have filled the property since it was read.
        internal bool Reentered { get; private set; }
        private bool _entered;

        internal async Task<IDisposable> EnterAsync(CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            Reentered = _entered;
            _entered = true;
            return this;
        }

        public void Dispose() => _gate.Release();
    }

    // Every instance shares a static property's value, so these stand in for the instance as the owner of
    // its state and data sources.
    private readonly ConcurrentDictionary<(Type DeclaringType, string Name), object> _staticPropertyOwners = new();

    public PropertyInjector(Lazy<IInitializationCallback> initializationCallback, string testSessionId)
    {
        _initializationCallback = initializationCallback;
        _testSessionId = testSessionId;
    }

    /// <summary>
    /// Resolves and caches property values for a test class type WITHOUT setting them on an instance.
    /// Used during registration to create shared objects early and enable proper reference counting.
    /// </summary>
    public Task ResolveAndCachePropertiesAsync(
        Type testClassType,
        ConcurrentDictionary<string, object?> objectBag,
        MethodMetadata? methodMetadata,
        TestContextEvents events,
        TestContext testContext,
        CancellationToken cancellationToken = default)
    {
        // Resolve cached property values here so shared fixtures get ref-counted before execution.
        var plan = PropertyInjectionCache.GetOrCreatePlan(testClassType);

        if (!plan.HasProperties)
        {
            return Task.CompletedTask;
        }

        return ResolveAndCachePropertiesCoreAsync(objectBag, methodMetadata, events, testContext, plan, cancellationToken);
    }

    private Task ResolveAndCachePropertiesCoreAsync(
        ConcurrentDictionary<string, object?> objectBag,
        MethodMetadata? methodMetadata,
        TestContextEvents events,
        TestContext testContext,
        PropertyInjectionPlan plan,
        CancellationToken cancellationToken)
    {
        if (plan.SourceGeneratedProperties.Length > 0)
        {
            return ResolveAndCacheSourceGeneratedPropertiesAsync(
                plan.SourceGeneratedProperties, objectBag, methodMetadata, events, testContext, cancellationToken);
        }

        if (plan.ReflectionProperties.Length > 0)
        {
            return ResolveAndCacheReflectionPropertiesAsync(
                plan.ReflectionProperties, objectBag, methodMetadata, events, testContext, cancellationToken);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Injects properties into an object and recursively into nested objects.
    /// </summary>
    public Task InjectPropertiesAsync(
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

        if (objectBag == null)
        {
            throw new ArgumentNullException(nameof(objectBag));
        }

        if (events == null)
        {
            throw new ArgumentNullException(nameof(events));
        }

        // A root without injectable properties is a no-op (nested recursion is also plan-driven),
        // so skip renting/clearing a visited ConcurrentDictionary — Clear() reallocates its tables.
        if (!PropertyInjectionCache.HasInjectableProperties(instance.GetType()))
        {
            return Task.CompletedTask;
        }

        return InjectPropertiesCoreAsync(instance, objectBag, methodMetadata, events, cancellationToken);
    }

    private async Task InjectPropertiesCoreAsync(
        object instance,
        ConcurrentDictionary<string, object?> objectBag,
        MethodMetadata? methodMetadata,
        TestContextEvents events,
        CancellationToken cancellationToken)
    {
        var visitedObjects = RentVisitedDictionary();

        try
        {
            await InjectPropertiesRecursiveAsync(instance, objectBag, methodMetadata, events, visitedObjects, cancellationToken);
        }
        finally
        {
            ReturnVisitedDictionary(visitedObjects);
            ReplayInjectedDataSources(instance, events);
        }
    }

    /// <summary>
    /// Adds the data sources recorded for an object to the events of a test that uses it.
    /// </summary>
    internal void ReplayInjectedDataSources(object instance, TestContextEvents? events)
    {
        if (events is null || !_injectedDataSources.TryGetValue(instance, out var sources))
        {
            return;
        }

        lock (sources)
        {
            foreach (var source in sources)
            {
                events.AddInjectedDataSource(source);
            }
        }
    }

    private void RecordInjectedDataSource(object owner, object dataSource)
    {
        // Caching for a test class has no instance yet; its events already hold the source.
        if (ReferenceEquals(owner, PlaceholderInstance.Instance))
        {
            return;
        }

        var sources = _injectedDataSources.GetValue(owner, static _ => []);
        lock (sources)
        {
            foreach (var source in sources)
            {
                if (ReferenceEquals(source, dataSource))
                {
                    return;
                }
            }

            sources.Add(dataSource);
        }
    }

    private void RecordNestedDataSources(object owner, object nested)
    {
        if (ReferenceEquals(owner, nested) || !_injectedDataSources.TryGetValue(nested, out var sources))
        {
            return;
        }

        // Copy first: objects can reference each other, so never hold both locks.
        object[] snapshot;
        lock (sources)
        {
            snapshot = [.. sources];
        }

        foreach (var source in snapshot)
        {
            RecordInjectedDataSource(owner, source);
        }
    }

    /// <summary>
    /// Injects properties into multiple argument objects in parallel.
    /// </summary>
    public async Task InjectPropertiesIntoArgumentsAsync(
        object?[] arguments,
        ConcurrentDictionary<string, object?> objectBag,
        MethodMetadata methodMetadata,
        TestContextEvents events,
        CancellationToken cancellationToken = default)
    {
        if (arguments.Length == 0)
        {
            return;
        }

        // Build list of injectable args without LINQ
        var injectableArgs = new List<object>(arguments.Length);
        for (var i = 0; i < arguments.Length; i++)
        {
            var arg = arguments[i];
            if (arg != null && PropertyInjectionCache.HasInjectableProperties(arg.GetType()))
            {
                injectableArgs.Add(arg);
            }
        }

        if (injectableArgs.Count == 0)
        {
            return;
        }

        // Build task list without LINQ Select
        var tasks = new List<Task>(injectableArgs.Count);
        for (var i = 0; i < injectableArgs.Count; i++)
        {
            tasks.Add(InjectPropertiesAsync(injectableArgs[i], objectBag, methodMetadata, events, cancellationToken));
        }

        await Task.WhenAll(tasks);
    }

    private async Task InjectPropertiesRecursiveAsync(
        object? instance,
        ConcurrentDictionary<string, object?> objectBag,
        MethodMetadata? methodMetadata,
        TestContextEvents events,
        ConcurrentDictionary<object, byte> visitedObjects,
        CancellationToken cancellationToken)
    {
        if (instance == null)
        {
            return;
        }

        // Prevent cycles
        if (!visitedObjects.TryAdd(instance, 0))
        {
            return;
        }

        try
        {
            var plan = PropertyInjectionCache.GetOrCreatePlan(instance.GetType());

            if (plan.HasProperties)
            {
                await InjectPropertiesFromPlanAsync(instance, plan, objectBag, methodMetadata, events, visitedObjects, cancellationToken);
            }

            // Recurse into nested properties
            await RecurseIntoNestedPropertiesAsync(instance, plan, objectBag, methodMetadata, events, visitedObjects, cancellationToken);
        }
        catch (Exception ex)
        {
            events.StaticInjectionFailed?.Invoke(instance);
            throw new InvalidOperationException(
                $"Failed to inject properties for type '{instance.GetType().Name}': {ex.Message}", ex);
        }
    }

    private Task InjectPropertiesFromPlanAsync(
        object instance,
        PropertyInjectionPlan plan,
        ConcurrentDictionary<string, object?> objectBag,
        MethodMetadata? methodMetadata,
        TestContextEvents events,
        ConcurrentDictionary<object, byte> visitedObjects,
        CancellationToken cancellationToken)
    {
        if (plan.SourceGeneratedProperties.Length > 0)
        {
            return InjectSourceGeneratedPropertiesAsync(
                instance, plan.SourceGeneratedProperties, objectBag, methodMetadata, events, visitedObjects, cancellationToken);
        }

        if (plan.ReflectionProperties.Length > 0)
        {
            return InjectReflectionPropertiesAsync(
                instance, plan.ReflectionProperties, objectBag, methodMetadata, events, visitedObjects, cancellationToken);
        }

        return Task.CompletedTask;
    }

    private Task InjectSourceGeneratedPropertiesAsync(
        object instance,
        PropertyInjectionMetadata[] properties,
        ConcurrentDictionary<string, object?> objectBag,
        MethodMetadata? methodMetadata,
        TestContextEvents events,
        ConcurrentDictionary<object, byte> visitedObjects,
        CancellationToken cancellationToken)
    {
        return ParallelTaskHelper.ForEachAsync(properties,
            prop => prop.IsStatic
                ? InjectStaticPropertyAsync(instance, prop.ContainingType, prop.PropertyName,
                    owner => InjectSourceGeneratedPropertyAsync(instance, owner, prop, objectBag, methodMetadata, events, visitedObjects, cancellationToken))
                : InjectSourceGeneratedPropertyAsync(instance, instance, prop, objectBag, methodMetadata, events, visitedObjects, cancellationToken));
    }

    private async Task InjectStaticPropertyAsync(object instance, Type declaringType, string name, Func<object, Task> inject)
    {
        var owner = _staticPropertyOwners.GetOrAdd((declaringType, name), static _ => new object());
        try
        {
            await inject(owner);
        }
        finally
        {
            // Another instance can have filled the property, so copy its sources even when nothing was injected.
            RecordNestedDataSources(instance, owner);
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Source-gen properties are AOT-safe")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "PropertyType is preserved through source generation — annotation can't flow through PropertyInjectionMetadata interface")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "ContainingType is annotated with DynamicallyAccessedMembers in PropertyInjectionMetadata")]
    private async Task InjectSourceGeneratedPropertyAsync(
        object instance,
        object owner,
        PropertyInjectionMetadata metadata,
        ConcurrentDictionary<string, object?> objectBag,
        MethodMetadata? methodMetadata,
        TestContextEvents events,
        ConcurrentDictionary<object, byte> visitedObjects,
        CancellationToken cancellationToken)
    {
        var getter = metadata.GetOrCreateGetter();
        // A hand-written source can supply a setter for an unannotated property.
        // Preserve that contract without acquiring unreadable attribute-owned dependencies.
        if (getter == null && !IsScalar(metadata.PropertyType) && PropertyHelper.GetPropertyInfo(metadata.ContainingType, metadata.PropertyName)
            .IsDefined(typeof(IDataSourceAttribute), inherit: false)) throw MissingGetter(instance, metadata.PropertyName);
        // Use a composite key to avoid conflicts when nested classes have properties with the same name
        var cacheKey = PropertyCacheKeyGenerator.GetCacheKey(metadata);
        var state = GetPropertyState(owner, cacheKey);
        bool IsFilled() => metadata.PropertyType.IsValueType ? state.ValueTypeInjected : ReadProperty(instance, getter, events) != null;

        // Check before waiting: a data source can publish its value early, and initializing that value
        // can lead back to this property while the gate is held.
        if (IsFilled())
        {
            return;
        }

        using var gate = await state.EnterAsync(cancellationToken);
        if (state.Reentered && IsFilled())
        {
            return;
        }

        var testContext = TestContext.Current;
        object? resolvedValue = null;

        var useTestClassPropertyCache = testContext?.Metadata.TestDetails.ClassType.IsInstanceOfType(instance) == true;

        // Check if property was pre-resolved during registration
        if (!useTestClassPropertyCache ||
            testContext?.Metadata.TestDetails.TestClassInjectedPropertyArguments.TryGetValue(cacheKey, out resolvedValue) != true)
        {
            // Resolve the property value from the data source
            resolvedValue = await ResolvePropertyDataAsync(
                PropertyInitializationContext.ForSourceGenerated(
                    instance, metadata, objectBag, methodMetadata, events, visitedObjects, testContext),
                owner,
                cancellationToken);

            if (resolvedValue == null)
            {
                return;
            }
        }

        // Convert the value if the runtime type doesn't match the property type.
        // This handles implicit/explicit conversion operators when the source generator
        // doesn't know the data source type (e.g., custom data sources).
        resolvedValue = CastHelper.CastIfNeeded(metadata.PropertyType, resolvedValue);

        // Set the property value
        events.StaticPropertyAssigning?.Invoke(instance, resolvedValue, metadata.PropertyName, metadata.PropertyType, getter);
        metadata.SetProperty(instance, resolvedValue);
        state.ValueTypeInjected = metadata.PropertyType.IsValueType;
        events.StaticPropertyAssigned?.Invoke(instance, resolvedValue);

        // Store the converted value for potential reuse (e.g., retries).
        // Use indexer to overwrite any pre-resolved unconverted value so that
        // SetCachedPropertiesOnInstance can use the value directly without re-converting.
        if (useTestClassPropertyCache)
        {
            testContext!.Metadata.TestDetails.GetOrCreateInjectedPropertyArguments()[cacheKey] = resolvedValue;
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection mode is not used in AOT")]
    private Task InjectReflectionPropertiesAsync(
        object instance,
        ReflectedInjection[] properties,
        ConcurrentDictionary<string, object?> objectBag,
        MethodMetadata? methodMetadata,
        TestContextEvents events,
        ConcurrentDictionary<object, byte> visitedObjects,
        CancellationToken cancellationToken)
    {
        return ParallelTaskHelper.ForEachAsync(properties,
            pair => (pair.Property.GetMethod ?? pair.Property.SetMethod)!.IsStatic
                ? InjectStaticPropertyAsync(instance, pair.Property.DeclaringType!, pair.Property.Name,
                    owner => InjectReflectionPropertyAsync(instance, owner, pair, objectBag, methodMetadata, events, visitedObjects, cancellationToken))
                : InjectReflectionPropertyAsync(instance, instance, pair, objectBag, methodMetadata, events, visitedObjects, cancellationToken));
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection mode is not used in AOT")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "PropertyType is preserved through reflection discovery — annotation can't flow through PropertyInfo.PropertyType")]
    private async Task InjectReflectionPropertyAsync(
        object instance,
        object owner,
        ReflectedInjection injection,
        ConcurrentDictionary<string, object?> objectBag,
        MethodMetadata? methodMetadata,
        TestContextEvents events,
        ConcurrentDictionary<object, byte> visitedObjects,
        CancellationToken cancellationToken)
    {
        var property = injection.Property;
        if (injection.Getter == null && !IsScalar(property.PropertyType)) throw MissingGetter(instance, property.Name);
        var cacheKey = PropertyCacheKeyGenerator.GetCacheKey(property);
        var state = GetPropertyState(owner, cacheKey);
        bool IsFilled() => property.PropertyType.IsValueType ? state.ValueTypeInjected : ReadProperty(instance, injection.Getter, events) != null;

        // As in source-generated mode, check before waiting.
        if (IsFilled())
        {
            return;
        }

        using var gate = await state.EnterAsync(cancellationToken);
        if (state.Reentered && IsFilled())
        {
            return;
        }

        var testContext = TestContext.Current;
        var propertySetter = PropertySetterFactory.CreateSetter(property);

        var resolvedValue = await ResolvePropertyDataAsync(
            PropertyInitializationContext.ForReflection(
                instance, injection, propertySetter, objectBag, methodMetadata, events, visitedObjects, testContext),
            owner,
            cancellationToken);

        if (resolvedValue == null)
        {
            return;
        }

        // Convert the value if the runtime type doesn't match the property type.
        // This handles implicit/explicit conversion operators when the source generator
        // doesn't know the data source type (e.g., custom data sources).
        resolvedValue = CastHelper.CastIfNeeded(property.PropertyType, resolvedValue);

        events.StaticPropertyAssigning?.Invoke(instance, resolvedValue, property.Name, property.PropertyType, injection.Getter);
        propertySetter(instance, resolvedValue);
        state.ValueTypeInjected = property.PropertyType.IsValueType;
        events.StaticPropertyAssigned?.Invoke(instance, resolvedValue);
    }

    private PropertyState GetPropertyState(object owner, string key)
        => _propertyStates.GetValue(owner, static _ => new()).GetOrAdd(key, static _ => new());

    private static object? ReadProperty(object instance, Func<object, object?>? getter, TestContextEvents events)
    {
        if (getter == null) return null;
        using var hold = events.HoldStaticRead?.Invoke();
        var value = getter(instance);
        events.StaticPropertyRead?.Invoke(instance, value);
        return value;
    }

    // A write-only setter can consume a scalar without hiding a dependency from cleanup.
    private static bool IsScalar(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type.IsEnum || TUnit.Core.Discovery.ObjectGraphDiscoverer.IsSimpleValue(type);
    }

    // Test-class registration caches its values separately. Static and nested
    // injection must be able to read a dependency before acquiring it for tracking.
    private static InvalidOperationException MissingGetter(object instance, string name)
        => new($"Injected property '{instance.GetType().Name}.{name}' requires a getter for lifecycle tracking.");

    private Task RecurseIntoNestedPropertiesAsync(
        object instance,
        PropertyInjectionPlan plan,
        ConcurrentDictionary<string, object?> objectBag,
        MethodMetadata? methodMetadata,
        TestContextEvents events,
        ConcurrentDictionary<object, byte> visitedObjects,
        CancellationToken cancellationToken)
    {
        if (!plan.HasProperties)
        {
            return Task.CompletedTask;
        }

        return RecurseIntoNestedPropertiesCoreAsync(instance, plan, objectBag, methodMetadata, events, visitedObjects, cancellationToken);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "ContainingType is annotated with DynamicallyAccessedMembers in PropertyInjectionMetadata")]
    private async Task RecurseIntoNestedPropertiesCoreAsync(
        object instance,
        PropertyInjectionPlan plan,
        ConcurrentDictionary<string, object?> objectBag,
        MethodMetadata? methodMetadata,
        TestContextEvents events,
        ConcurrentDictionary<object, byte> visitedObjects,
        CancellationToken cancellationToken)
    {
        if (plan.SourceGeneratedProperties.Length > 0)
        {
            for (var i = 0; i < plan.SourceGeneratedProperties.Length; i++)
            {
                var metadata = plan.SourceGeneratedProperties[i];
                var getter = metadata.GetOrCreateGetter();
                if (getter == null)
                {
                    continue;
                }

                events.StaticPropertyReading?.Invoke(instance, metadata.PropertyName);
                var value = ReadProperty(instance, getter, events);
                await RecurseIntoPropertyValueAsync(instance, value, objectBag, methodMetadata, events, visitedObjects, cancellationToken);
            }
        }
        else if (plan.ReflectionProperties.Length > 0)
        {
            for (var i = 0; i < plan.ReflectionProperties.Length; i++)
            {
                var injection = plan.ReflectionProperties[i];
                if (injection.Getter == null) continue;
                events.StaticPropertyReading?.Invoke(instance, injection.Property.Name);
                var value = ReadProperty(instance, injection.Getter, events);
                await RecurseIntoPropertyValueAsync(instance, value, objectBag, methodMetadata, events, visitedObjects, cancellationToken);
            }
        }
    }

    private async Task RecurseIntoPropertyValueAsync(
        object owner,
        object? propertyValue,
        ConcurrentDictionary<string, object?> objectBag,
        MethodMetadata? methodMetadata,
        TestContextEvents events,
        ConcurrentDictionary<object, byte> visitedObjects,
        CancellationToken cancellationToken)
    {
        if (propertyValue == null)
        {
            return;
        }

        if (!PropertyInjectionCache.HasInjectableProperties(propertyValue.GetType()))
        {
            return;
        }

        try
        {
            await InjectPropertiesRecursiveAsync(propertyValue, objectBag, methodMetadata, events, visitedObjects, cancellationToken);
        }
        finally
        {
            RecordNestedDataSources(owner, propertyValue);
        }
    }

    private Task ResolveAndCacheSourceGeneratedPropertiesAsync(
        PropertyInjectionMetadata[] properties,
        ConcurrentDictionary<string, object?> objectBag,
        MethodMetadata? methodMetadata,
        TestContextEvents events,
        TestContext testContext,
        CancellationToken cancellationToken)
    {
        return ParallelTaskHelper.ForEachAsync(properties,
            prop => ResolveAndCacheSourceGeneratedPropertyAsync(prop, objectBag, methodMetadata, events, testContext, cancellationToken));
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Source-gen properties are AOT-safe")]
    private async Task ResolveAndCacheSourceGeneratedPropertyAsync(
        PropertyInjectionMetadata metadata,
        ConcurrentDictionary<string, object?> objectBag,
        MethodMetadata? methodMetadata,
        TestContextEvents events,
        TestContext testContext,
        CancellationToken cancellationToken)
    {
        var cacheKey = PropertyCacheKeyGenerator.GetCacheKey(metadata);

        // Check if already cached. Read through the public property (which returns the empty
        // read-only singleton when nothing has been stored yet) so we do NOT materialise a
        // per-test dictionary on the common no-cache path — the dictionary is only created
        // lazily below, when we actually have a value to store.
        if (testContext.Metadata.TestDetails.TestClassInjectedPropertyArguments.ContainsKey(cacheKey))
        {
            return;
        }

        // Resolve the property value from the data source
        var resolvedValue = await ResolvePropertyDataAsync(
            PropertyInitializationContext.ForCaching(metadata, objectBag, methodMetadata, events, testContext),
            PlaceholderInstance.Instance,
            cancellationToken);

        if (resolvedValue != null)
        {
            testContext.Metadata.TestDetails.GetOrCreateInjectedPropertyArguments().TryAdd(cacheKey, resolvedValue);
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection mode is not used in AOT")]
    private Task ResolveAndCacheReflectionPropertiesAsync(
        ReflectedInjection[] properties,
        ConcurrentDictionary<string, object?> objectBag,
        MethodMetadata? methodMetadata,
        TestContextEvents events,
        TestContext testContext,
        CancellationToken cancellationToken)
    {
        return ParallelTaskHelper.ForEachAsync(properties,
            pair => ResolveAndCacheReflectionPropertyAsync(pair, objectBag, methodMetadata, events, testContext, cancellationToken));
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection mode is not used in AOT")]
    private async Task ResolveAndCacheReflectionPropertyAsync(
        ReflectedInjection injection,
        ConcurrentDictionary<string, object?> objectBag,
        MethodMetadata? methodMetadata,
        TestContextEvents events,
        TestContext testContext,
        CancellationToken cancellationToken)
    {
        var property = injection.Property;
        var cacheKey = PropertyCacheKeyGenerator.GetCacheKey(property);

        // Check if already cached. Read through the public property (which returns the empty
        // read-only singleton when nothing has been stored yet) so we do NOT materialise a
        // per-test dictionary on the common no-cache path — the dictionary is only created
        // lazily below, when we actually have a value to store.
        if (testContext.Metadata.TestDetails.TestClassInjectedPropertyArguments.ContainsKey(cacheKey))
        {
            return;
        }

        var propertySetter = PropertySetterFactory.CreateSetter(property);

        var resolvedValue = await ResolvePropertyDataAsync(
            PropertyInitializationContext.ForReflectionCaching(injection, propertySetter, objectBag, methodMetadata, events, testContext),
            PlaceholderInstance.Instance,
            cancellationToken);

        if (resolvedValue != null)
        {
            testContext.Metadata.TestDetails.GetOrCreateInjectedPropertyArguments().TryAdd(cacheKey, resolvedValue);
        }
    }

    /// <summary>
    /// Resolves data from a property's data source.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Property data resolution handles both modes")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "PropertyType is properly preserved through source generation")]
    private async Task<object?> ResolvePropertyDataAsync(PropertyInitializationContext context, object owner, CancellationToken cancellationToken = default)
    {
        var dataSource = await GetInitializedDataSourceAsync(context, owner, cancellationToken);
        if (dataSource == null)
        {
            return null;
        }

        var dataGeneratorMetadata = CreateDataGeneratorMetadata(context, dataSource);

        var dataRows = dataSource.GetDataRowsAsync(dataGeneratorMetadata);

        await foreach (var factory in dataRows)
        {
            var args = await factory();
            var value = TupleValueResolver.ResolveTupleValue(context.PropertyType, args);

            // Resolve any Func<T> wrappers
            value = await PropertyValueProcessor.ResolveTestDataValueAsync(typeof(object), value);

            if (value != null)
            {
#if NET
                TraceScopeRegistry.RegisterFromDataSource(dataSource, args);
#endif
                context.Events.StaticPropertyResolved?.Invoke(context.Instance, value,
                    args is [var created] && ReferenceEquals(created, value) &&
                    dataSource is ITraceScopeProvider source && source.GetSharedTypes().FirstOrDefault() == SharedType.None);
                // EnsureInitializedAsync handles property injection and initialization.
                // ObjectInitializer is phase-aware: during Discovery phase, only IAsyncDiscoveryInitializer
                // objects are initialized; regular IAsyncInitializer objects are deferred to Execution phase.
                try
                {
                    await _initializationCallback.Value.EnsureInitializedAsync(
                        value,
                        context.ObjectBag,
                        context.MethodMetadata,
                        context.Events,
                        cancellationToken);
                }
                finally
                {
                    RecordNestedDataSources(owner, value);
                }

                return value;
            }
        }

        return null;
    }

    private async Task<IDataSourceAttribute?> GetInitializedDataSourceAsync(PropertyInitializationContext context, object owner, CancellationToken cancellationToken = default)
    {
        IDataSourceAttribute? dataSource = context.DataSource ?? context.SourceGeneratedMetadata?.CreateDataSource();

        if (dataSource == null)
        {
            return null;
        }

        // Ensure the data source is initialized
        try
        {
            return await _initializationCallback.Value.EnsureInitializedAsync(
                dataSource,
                context.ObjectBag,
                context.MethodMetadata,
                context.Events,
                cancellationToken);
        }
        finally
        {
            if (PropertyInjectionCache.HasInjectableProperties(dataSource.GetType()))
            {
                RecordInjectedDataSource(owner, dataSource);
                RecordNestedDataSources(owner, dataSource);
            }
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Metadata creation handles both modes")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "ContainingType and PropertyType are preserved through source generation")]
    private DataGeneratorMetadata CreateDataGeneratorMetadata(
        PropertyInitializationContext context,
        IDataSourceAttribute dataSource)
    {
        if (context.SourceGeneratedMetadata != null)
        {
            return CreateSourceGeneratedDataGeneratorMetadata(context, dataSource);
        }

        if (context.PropertyInfo != null)
        {
            return DataGeneratorMetadataCreator.CreateForPropertyInjection(
                context.PropertyInfo,
                context.PropertyInfo.DeclaringType!,
                context.MethodMetadata,
                dataSource,
                _testSessionId,
                context.TestContext,
                context.Instance,
                context.Events,
                context.ObjectBag);
        }

        throw new InvalidOperationException("Cannot create data generator metadata: no property information available");
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Metadata creation handles both modes")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "ContainingType and PropertyType are preserved through source generation")]
    private DataGeneratorMetadata CreateSourceGeneratedDataGeneratorMetadata(
        PropertyInitializationContext context,
        IDataSourceAttribute dataSource)
    {
        var metadata = context.SourceGeneratedMetadata!;

        if (metadata.ContainingType == null)
        {
            throw new InvalidOperationException(
                $"ContainingType is null for property '{context.PropertyName}'.");
        }

        // Cache the PropertyInfo lookup to avoid repeated reflection
        var propertyInfo = PropertyHelper.GetPropertyInfo(metadata.ContainingType, context.PropertyName);

        var propertyMetadata = new PropertyMetadata
        {
            IsStatic = false,
            Name = context.PropertyName,
            ClassMetadata = ClassMetadataHelper.GetOrCreateClassMetadata(metadata.ContainingType),
            Type = context.PropertyType,
            ReflectionInfo = propertyInfo,
            Getter = parent => metadata.GetOrCreateGetter()?.Invoke(parent!),
            ContainingTypeMetadata = ClassMetadataHelper.GetOrCreateClassMetadata(metadata.ContainingType)
        };

        return DataGeneratorMetadataCreator.CreateForPropertyInjection(
            propertyMetadata,
            context.MethodMetadata,
            dataSource,
            _testSessionId,
            context.TestContext,
            context.TestContext?.Metadata.TestDetails.ClassInstance,
            context.Events,
            context.ObjectBag);
    }

    /// <summary>
    /// Rents a visited objects dictionary from the pool or creates a new one.
    /// </summary>
    private static ConcurrentDictionary<object, byte> RentVisitedDictionary()
    {
        if (_visitedObjectsPool.TryTake(out var visitedObjects))
        {
            return visitedObjects;
        }

#if NETSTANDARD2_0
        return new ConcurrentDictionary<object, byte>();
#else
        return new ConcurrentDictionary<object, byte>(Core.Helpers.ReferenceEqualityComparer<object>.Instance);
#endif
    }

    /// <summary>
    /// Returns a visited objects dictionary to the pool for reuse.
    /// </summary>
    private static void ReturnVisitedDictionary(ConcurrentDictionary<object, byte> visitedObjects)
    {
        visitedObjects.Clear();
        _visitedObjectsPool.Add(visitedObjects);
    }
}
