using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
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
    private readonly Lazy<StaticPropertyHandler>? _staticProperties;

    // Object pool for visited dictionaries to reduce allocations
    private static readonly ConcurrentBag<ConcurrentDictionary<object, byte>> _visitedObjectsPool = new();

    public PropertyInjector(Lazy<IInitializationCallback> initializationCallback, string testSessionId, Lazy<StaticPropertyHandler>? staticProperties = null)
    {
        _staticProperties = staticProperties;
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
            prop => InjectSourceGeneratedPropertyAsync(instance, prop, objectBag, methodMetadata, events, visitedObjects, cancellationToken));
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Source-gen properties are AOT-safe")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "PropertyType is preserved through source generation — annotation can't flow through PropertyInjectionMetadata interface")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "ContainingType is annotated with DynamicallyAccessedMembers in PropertyInjectionMetadata")]
    private async Task InjectSourceGeneratedPropertyAsync(
        object instance,
        PropertyInjectionMetadata metadata,
        ConcurrentDictionary<string, object?> objectBag,
        MethodMetadata? methodMetadata,
        TestContextEvents events,
        ConcurrentDictionary<object, byte> visitedObjects,
        CancellationToken cancellationToken)
    {
        var getter = metadata.GetOrCreateGetter();
        if (_staticProperties != null && metadata.StaticDeclaringType is { } declaringType)
        {
            await BorrowStaticPropertyAsync(instance, declaringType, metadata.PropertyName, metadata.PropertyType, getter, events, metadata, cancellationToken);
            return;
        }

        // A hand-written source can supply a setter for an unannotated property.
        // Preserve that contract without acquiring unreadable attribute-owned dependencies.
        if (getter == null && !IsScalar(metadata.PropertyType) && PropertyHelper.GetPropertyInfo(metadata.ContainingType, metadata.PropertyName)
            .IsDefined(typeof(IDataSourceAttribute), inherit: false)) throw MissingGetter(instance, metadata.PropertyName);
        if (!metadata.PropertyType.IsValueType && ReadProperty(instance, getter, events) != null)
        {
            return;
        }

        var testContext = TestContext.Current;
        object? resolvedValue = null;

        // Use a composite key to avoid conflicts when nested classes have properties with the same name
        var cacheKey = PropertyCacheKeyGenerator.GetCacheKey(metadata);
        var useTestClassPropertyCache = testContext?.Metadata.TestDetails.ClassType.IsInstanceOfType(instance) == true;

        // Check if property was pre-resolved during registration
        if (!useTestClassPropertyCache ||
            testContext?.Metadata.TestDetails.TestClassInjectedPropertyArguments.TryGetValue(cacheKey, out resolvedValue) != true)
        {
            // Resolve the property value from the data source
            resolvedValue = await ResolvePropertyDataAsync(
                PropertyInitializationContext.ForSourceGenerated(
                    instance, metadata, objectBag, methodMetadata, events, visitedObjects, testContext),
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
            pair => InjectReflectionPropertyAsync(instance, pair, objectBag, methodMetadata, events, visitedObjects, cancellationToken));
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection mode is not used in AOT")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "PropertyType is preserved through reflection discovery — annotation can't flow through PropertyInfo.PropertyType")]
    private async Task InjectReflectionPropertyAsync(
        object instance,
        ReflectedInjection injection,
        ConcurrentDictionary<string, object?> objectBag,
        MethodMetadata? methodMetadata,
        TestContextEvents events,
        ConcurrentDictionary<object, byte> visitedObjects,
        CancellationToken cancellationToken)
    {
        var property = injection.Property;
        if (_staticProperties != null && injection.StaticDeclaringType is { } declaringType)
        {
            await BorrowStaticPropertyAsync(instance, declaringType, property.Name, property.PropertyType, injection.Getter, events, supplied: null, cancellationToken);
            return;
        }

        if (injection.Getter == null && !IsScalar(property.PropertyType)) throw MissingGetter(instance, property.Name);
        if (!property.PropertyType.IsValueType && ReadProperty(instance, injection.Getter, events) != null)
        {
            return;
        }

        var testContext = TestContext.Current;
        var propertySetter = PropertySetterFactory.CreateSetter(property);

        var resolvedValue = await ResolvePropertyDataAsync(
            PropertyInitializationContext.ForReflection(
                instance, injection, propertySetter, objectBag, methodMetadata, events, visitedObjects, testContext),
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
        events.StaticPropertyAssigned?.Invoke(instance, resolvedValue);
    }

    // The session resolves and assigns the value. The object only reports that it depends on it.
    private async Task BorrowStaticPropertyAsync(object instance, Type declaringType, string name, Type propertyType,
        Func<object, object?>? getter, TestContextEvents events, PropertyInjectionMetadata? supplied, CancellationToken cancellationToken)
    {
        await _staticProperties!.Value.GetValueAsync(declaringType, name, propertyType, cancellationToken, supplied);
        if (events.StaticPropertyRead != null) ReadProperty(instance, getter, events);
    }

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
                // The session has already injected the value of a static property.
                if (getter == null || (_staticProperties != null && metadata.StaticDeclaringType != null))
                {
                    continue;
                }

                events.StaticPropertyReading?.Invoke(instance, metadata.PropertyName);
                var value = ReadProperty(instance, getter, events);
                await RecurseIntoPropertyValueAsync(value, objectBag, methodMetadata, events, visitedObjects, cancellationToken);
            }
        }
        else if (plan.ReflectionProperties.Length > 0)
        {
            for (var i = 0; i < plan.ReflectionProperties.Length; i++)
            {
                var injection = plan.ReflectionProperties[i];
                if (injection.Getter == null || (_staticProperties != null && injection.StaticDeclaringType != null)) continue;
                events.StaticPropertyReading?.Invoke(instance, injection.Property.Name);
                var value = ReadProperty(instance, injection.Getter, events);
                await RecurseIntoPropertyValueAsync(value, objectBag, methodMetadata, events, visitedObjects, cancellationToken);
            }
        }
    }

    private Task RecurseIntoPropertyValueAsync(
        object? propertyValue,
        ConcurrentDictionary<string, object?> objectBag,
        MethodMetadata? methodMetadata,
        TestContextEvents events,
        ConcurrentDictionary<object, byte> visitedObjects,
        CancellationToken cancellationToken)
    {
        if (propertyValue == null)
        {
            return Task.CompletedTask;
        }

        if (!PropertyInjectionCache.HasInjectableProperties(propertyValue.GetType()))
        {
            return Task.CompletedTask;
        }

        return InjectPropertiesRecursiveAsync(propertyValue, objectBag, methodMetadata, events, visitedObjects, cancellationToken);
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
        var resolvedValue = _staticProperties != null && metadata.StaticDeclaringType is { } declaringType
            ? await _staticProperties.Value.GetValueAsync(declaringType, metadata.PropertyName, metadata.PropertyType, cancellationToken, metadata)
            : await ResolvePropertyDataAsync(
            PropertyInitializationContext.ForCaching(metadata, objectBag, methodMetadata, events, testContext),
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

        var resolvedValue = _staticProperties != null && injection.StaticDeclaringType is { } declaringType
            ? await _staticProperties.Value.GetValueAsync(declaringType, property.Name, property.PropertyType, cancellationToken)
            : await ResolvePropertyDataAsync(
            PropertyInitializationContext.ForReflectionCaching(injection, PropertySetterFactory.CreateSetter(property), objectBag, methodMetadata, events, testContext),
            cancellationToken);

        if (resolvedValue != null)
        {
            testContext.Metadata.TestDetails.GetOrCreateInjectedPropertyArguments().TryAdd(cacheKey, resolvedValue);
        }
    }

    /// <summary>
    /// Creates the context that resolves and assigns a static property for the session. Returns null if the
    /// injection plan of the declaring type does not contain the property.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Generated plans do not use reflected setters.")]
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Reflection mode is not used in AOT.")]
    public static PropertyInitializationContext? CreateStaticContext(Type declaringType, string name,
        ConcurrentDictionary<string, object?> objectBag, TestContextEvents events)
    {
        if (!SourceRegistrar.IsEnabled)
        {
            // Read only this property. A throwing attribute on another one must not affect it.
            var property = declaringType.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .FirstOrDefault(p => p.Name == name && p.CanWrite);
            return property != null && PropertyInjectionPlanBuilder.CreateReflectedInjection(property) is { } found ? ForReflection(found) : null;
        }

        var plan = PropertyInjectionCache.GetOrCreatePlan(declaringType);
        foreach (var metadata in plan.SourceGeneratedProperties)
        {
            if (metadata.PropertyName == name && metadata.StaticDeclaringType == declaringType)
                return PropertyInitializationContext.ForCaching(metadata, objectBag, null, events, null);
        }

        foreach (var injection in plan.ReflectionProperties)
        {
            if (injection.Property.Name == name && injection.StaticDeclaringType == declaringType)
                return ForReflection(injection);
        }

        return null;

        PropertyInitializationContext ForReflection(ReflectedInjection injection)
            => PropertyInitializationContext.ForReflectionCaching(injection, PropertySetterFactory.CreateSetter(injection.Property),
                objectBag, null, events, null);
    }

    /// <summary>Injects and prepares a value as <see cref="ResolvePropertyDataAsync"/> does for an instance property.</summary>
    public ValueTask<object> EnsureInitializedAsync(object value, ConcurrentDictionary<string, object?> objectBag, TestContextEvents events)
        => _initializationCallback.Value.EnsureInitializedAsync(value, objectBag, null, events);

    /// <summary>
    /// Resolves data from a property's data source.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Property data resolution handles both modes")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "PropertyType is properly preserved through source generation")]
    private async Task<object?> ResolvePropertyDataAsync(PropertyInitializationContext context, CancellationToken cancellationToken = default)
    {
        // Keep the data source's enumerator open until the value is prepared, because it can own resources of the value.
        await using var data = await ReadPropertyDataAsync(context, cancellationToken);
        if (data.Value is not { } value)
        {
            return null;
        }

        context.Events.StaticPropertyResolved?.Invoke(context.Instance, value, data.IsUnsharedInstance);
        // EnsureInitializedAsync handles property injection and initialization.
        // ObjectInitializer is phase-aware: during Discovery phase, only IAsyncDiscoveryInitializer
        // objects are initialized; regular IAsyncInitializer objects are deferred to Execution phase.
        return await _initializationCallback.Value.EnsureInitializedAsync(
            value,
            context.ObjectBag,
            context.MethodMetadata,
            context.Events,
            cancellationToken);
    }

    /// <summary>The first value of a property's data source. Disposing it ends the enumeration of the source.</summary>
    public readonly struct PropertyData(object? value, bool isUnsharedInstance, IAsyncDisposable? enumerator) : IAsyncDisposable
    {
        public object? Value => value;
        public bool IsUnsharedInstance => isUnsharedInstance;
        public ValueTask DisposeAsync() => enumerator?.DisposeAsync() ?? default;
    }

    /// <summary>
    /// Prepares a property's data source and reads its first value, without preparing the value itself.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Property data resolution handles both modes")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "PropertyType is properly preserved through source generation")]
    public async Task<PropertyData> ReadPropertyDataAsync(PropertyInitializationContext context, CancellationToken cancellationToken)
    {
        var dataSource = await GetInitializedDataSourceAsync(context, cancellationToken);
        if (dataSource == null)
        {
            return default;
        }

        var dataGeneratorMetadata = CreateDataGeneratorMetadata(context, dataSource);

        var rows = dataSource.GetDataRowsAsync(dataGeneratorMetadata).GetAsyncEnumerator();
        var keepOpen = false;
        try
        {
            while (await rows.MoveNextAsync())
            {
                var args = await rows.Current();
                var value = TupleValueResolver.ResolveTupleValue(context.PropertyType, args);

                // Resolve any Func<T> wrappers
                value = await PropertyValueProcessor.ResolveTestDataValueAsync(typeof(object), value);

                if (value != null)
                {
#if NET
                    TraceScopeRegistry.RegisterFromDataSource(dataSource, args);
#endif
                    keepOpen = true;
                    return new(value, args is [var created] && ReferenceEquals(created, value) &&
                        dataSource is ITraceScopeProvider source && source.GetSharedTypes().FirstOrDefault() == SharedType.None, rows);
                }
            }
        }
        finally
        {
            if (!keepOpen) await rows.DisposeAsync();
        }

        return default;
    }

    private async Task<IDataSourceAttribute?> GetInitializedDataSourceAsync(PropertyInitializationContext context, CancellationToken cancellationToken = default)
    {
        IDataSourceAttribute? dataSource = context.DataSource ?? context.SourceGeneratedMetadata?.CreateDataSource();

        if (dataSource == null)
        {
            return null;
        }

        // Ensure the data source is initialized
        return await _initializationCallback.Value.EnsureInitializedAsync(
            dataSource,
            context.ObjectBag,
            context.MethodMetadata,
            context.Events,
            cancellationToken);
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
            IsStatic = metadata.StaticDeclaringType != null,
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
