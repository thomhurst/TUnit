using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using TUnit.Core.Interfaces.SourceGenerator;

namespace TUnit.Core.PropertyInjection;

/// <summary>
/// Responsible for building property injection plans for types.
/// Follows Single Responsibility Principle by focusing only on plan creation.
/// </summary>
internal static class PropertyInjectionPlanBuilder
{
    /// <summary>
    /// Walks up the inheritance chain from the given type to typeof(object),
    /// invoking the action for each type in the hierarchy.
    /// </summary>
    /// <param name="type">The starting type.</param>
    /// <param name="action">The action to invoke for each type in the inheritance chain.</param>
    private static void WalkInheritanceChain(Type type, Action<Type> action)
    {
        var currentType = type;
        while (currentType != null && currentType != typeof(object))
        {
            action(currentType);
            currentType = currentType.BaseType;
        }
    }

    /// <summary>
    /// Creates an injection plan for source-generated mode.
    /// Walks the inheritance chain to include all injectable properties from base classes.
    /// </summary>
    public static PropertyInjectionPlan BuildSourceGeneratedPlan(Type type)
    {
        var allProperties = new List<PropertyInjectionMetadata>();
        var processedProperties = new HashSet<string>();

        // Walk up the inheritance chain to find all properties with data sources
        WalkInheritanceChain(type, currentType =>
        {
            var propertySource = PropertySourceRegistry.GetSource(currentType);

            if (propertySource?.ShouldInitialize == true)
            {
                foreach (var metadata in propertySource.GetPropertyMetadata())
                {
                    // Skip if we've already processed a property with this name (overridden in derived class)
                    if (processedProperties.Contains(metadata.PropertyName)) continue;
                    var selected = metadata;
                    if (metadata.ContainingType != type)
                    {
                        var declared = metadata.ContainingType.GetProperty(metadata.PropertyName, DeclaredProperties, null, metadata.PropertyType, Type.EmptyTypes, null);
                        if (metadata.GetProperty == null && declared is { CanRead: false } && IsHiddenWriteOnly(type, metadata)) continue;
                        var excluded = ExcludedOverrides(type, declared);
                        if (excluded.Setter) continue;
                        if (excluded.Getter) selected = metadata.TrackAssignment();
                    }
                    processedProperties.Add(metadata.PropertyName);
                    allProperties.Add(selected);
                }
            }
        });

        var sourceGenProps = allProperties.ToArray();

        return new PropertyInjectionPlan
        {
            Type = type,
            SourceGeneratedProperties = sourceGenProps,
            ReflectionProperties = [],
            HasProperties = sourceGenProps.Length > 0
        };
    }

    private const BindingFlags DeclaredProperties = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    // Calling a base accessor still dispatches to the nearest override. A new
    // property with the same name does not override either virtual slot.
    private static (bool Getter, bool Setter) ExcludedOverrides(Type type, PropertyInfo? property)
    {
        if (property == null || type == property.DeclaringType) return default;
        var accessor = property.GetMethod is { IsVirtual: true } getter ? getter : property.SetMethod;
        if (accessor is not { IsVirtual: true }) return default;
        var origin = accessor.GetBaseDefinition().DeclaringType;
        bool? excludeGetter = null;
        bool? excludeSetter = null;
        for (var current = type; current != null && current != property.DeclaringType; current = current.BaseType)
        {
            var candidate = DeclaredOverride(current, property);
            if (candidate == null) continue;
            if (candidate.GetMethod is { } get && get.GetBaseDefinition().DeclaringType == origin)
                excludeGetter ??= candidate.IsObsoleteError() || get.IsObsoleteError();
            if (candidate.SetMethod is { } set && set.GetBaseDefinition().DeclaringType == origin)
                excludeSetter ??= candidate.IsObsoleteError() || IsExcludedSetter(set);
            if (excludeGetter.HasValue && excludeSetter.HasValue) break;
        }
        return (excludeGetter == true, excludeSetter == true);

        [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Inspect retained overrides only. The registered base declaration supplies the accessors.")]
        static PropertyInfo? DeclaredOverride(Type owner, PropertyInfo source)
            => owner.GetProperty(source.Name, DeclaredProperties, null, source.PropertyType, Type.EmptyTypes, null);
    }

    private static bool IsObsoleteError(this MemberInfo member) => member.GetCustomAttribute<ObsoleteAttribute>()?.IsError == true;

    private static bool IsExcludedSetter(MethodInfo setter) => setter.IsObsoleteError() && !PropertySetterFactory.IsNonVirtualInit(setter);

    private static bool IsHiddenWriteOnly(Type type, PropertyInjectionMetadata metadata)
    {
        for (var current = type; current != null && current != metadata.ContainingType; current = current.BaseType)
            if (DeclaresProperty(current, metadata.PropertyName)) return true;
        return false;

        [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Only retained derived declarations can hide a write-only setter from an independently registered base.")]
        static bool DeclaresProperty(Type owner, string name)
            => owner.GetProperties(DeclaredProperties).Any(property => property.CanWrite && property.Name == name && property.GetIndexParameters().Length == 0);
    }

    /// <summary>
    /// Creates an injection plan for reflection mode.
    /// </summary>
    [RequiresUnreferencedCode("Reflection mode requires runtime property discovery")]
    public static PropertyInjectionPlan BuildReflectionPlan(Type type)
    {
        var propertyDataSourcePairs = new List<ReflectedInjection>();
        var processedProperties = new HashSet<string>();
        var declaredNames = new HashSet<string>();

        // Walk up the inheritance chain to find all properties with data source attributes
        WalkInheritanceChain(type, currentType =>
        {
            var properties = currentType.GetProperties(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);

            foreach (var property in properties)
            {
                // Only an annotated declaration can replace an inherited injection.
                if (!property.CanWrite || processedProperties.Contains(property.Name) || property.GetIndexParameters().Length != 0)
                {
                    continue;
                }
                var hidden = !declaredNames.Add(property.Name);

                // Check visibility before constructing data sources on excluded declarations.
                // A setter override can still inherit a readable base getter.
                var readable = property.CanRead ? property : null;
                if (readable == null && property.SetMethod!.GetBaseDefinition().DeclaringType is { } origin && origin != currentType)
                {
                    // The slot identifies the override chain, but the nearest getter
                    // determines accessibility and obsolescence.
                    for (var owner = currentType.BaseType; owner != null; owner = owner.BaseType)
                    {
                        var candidate = owner.GetProperty(property.Name, BindingFlags.Public | BindingFlags.NonPublic |
                            BindingFlags.Instance | BindingFlags.DeclaredOnly, null, property.PropertyType, Type.EmptyTypes, null);
                        if (candidate?.GetMethod?.GetBaseDefinition().DeclaringType == origin)
                        {
                            readable = candidate;
                            break;
                        }
                        if (owner == origin) break;
                    }
                }
                if (readable == null && hidden) continue;
                if (!property.CanRead && readable?.IsObsoleteError() == true) continue;
                if (property.IsObsoleteError() || readable?.GetMethod?.IsObsoleteError() == true || IsExcludedSetter(property.SetMethod!)) continue;
                var excluded = ExcludedOverrides(type, property);
                if (excluded.Setter) continue;
                if (excluded.Getter) readable = null;

                // Looking past a hider for an inherited data source must not
                // construct unrelated attributes on the hidden declaration.
                var attributes = hidden ? property.GetCustomAttributes(typeof(IDataSourceAttribute), inherit: true) : property.GetCustomAttributes(inherit: true);
                foreach (var attr in attributes)
                {
                    if (attr is IDataSourceAttribute dataSourceAttr)
                    {
                        processedProperties.Add(property.Name);
                        var injection = new ReflectedInjection(property, readable, CreateFactory(property, dataSourceAttr));
                        if (excluded.Getter)
                        {
                            var slot = new PropertyAssignment(PropertySetterFactory.CreateSetter(property));
                            injection = injection with { Getter = slot.Get, TrackedSetter = slot.Set };
                        }
                        propertyDataSourcePairs.Add(injection);
                        break; // Only one data source per property
                    }
                }
            }
        });

        return new PropertyInjectionPlan
        {
            Type = type,
            SourceGeneratedProperties = [],
            ReflectionProperties = propertyDataSourcePairs.ToArray(),
            HasProperties = propertyDataSourcePairs.Count > 0
        };

        // Use the attribute constructed during planning once. A source may keep a
        // disposable client even in a private field, so never reuse it across resolutions.
        static Func<IDataSourceAttribute> CreateFactory(PropertyInfo property, IDataSourceAttribute? first)
            => () => Interlocked.Exchange(ref first, null) ?? (IDataSourceAttribute)property.GetCustomAttributes(typeof(IDataSourceAttribute), inherit: true)[0];
    }

    /// <summary>
    /// Builds an injection plan based on the current execution mode.
    /// Falls back to reflection when source-gen mode has no registered source for a type.
    /// This handles generic types like ErrFixture&lt;MyType&gt; where the source generator
    /// couldn't register a property source for the closed generic type.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code", Justification = "Source gen mode has its own path")]
    public static PropertyInjectionPlan Build(Type type)
    {
        if (!SourceRegistrar.IsEnabled)
        {
            return BuildReflectionPlan(type);
        }

        // Try source-generated plan first
        var plan = BuildSourceGeneratedPlan(type);

        // If no properties found in source-gen mode, fall back to reflection
        // This handles generic types that couldn't be registered at compile time
        if (!plan.HasProperties)
        {
            var reflectionPlan = BuildReflectionPlan(type);
            if (reflectionPlan.HasProperties)
            {
                return reflectionPlan;
            }
        }

        return plan;
    }
}

// The annotated declaration owns the data source, setter and cache key. Only reads
// can use a different declaration when an override provides just the setter.
internal readonly record struct ReflectedInjection(PropertyInfo Property, PropertyInfo? Readable, Func<IDataSourceAttribute> CreateDataSource)
{
    internal Func<object, object?>? Getter { get; init; } = Readable == null ? null : PropertyInjectionMetadata.CreateReflectedGetter(Readable);
    internal Action<object, object?>? TrackedSetter { get; init; }
}

/// <summary>
/// Represents a plan for injecting properties into an object.
/// Provides iterator methods to abstract source-gen vs reflection branching (DRY).
/// </summary>
internal sealed class PropertyInjectionPlan
{
    public required Type Type { get; init; }
    public required PropertyInjectionMetadata[] SourceGeneratedProperties { get; init; }
    public required ReflectedInjection[] ReflectionProperties { get; init; }
    public required bool HasProperties { get; init; }

    /// <summary>
    /// Iterates over all properties in the plan, abstracting source-gen vs reflection.
    /// Call the appropriate callback based on which mode has properties.
    /// </summary>
    /// <param name="onSourceGenerated">Action to invoke for each source-generated property.</param>
    /// <param name="onReflection">Action to invoke for each reflection property.</param>
    public void ForEachProperty(
        Action<PropertyInjectionMetadata> onSourceGenerated,
        Action<ReflectedInjection> onReflection)
    {
        if (SourceGeneratedProperties.Length > 0)
        {
            foreach (var metadata in SourceGeneratedProperties)
            {
                onSourceGenerated(metadata);
            }
        }
        else if (ReflectionProperties.Length > 0)
        {
            foreach (var prop in ReflectionProperties)
            {
                onReflection(prop);
            }
        }
    }

    /// <summary>
    /// Iterates over all properties in the plan asynchronously.
    /// </summary>
    public async Task ForEachPropertyAsync(
        Func<PropertyInjectionMetadata, Task> onSourceGenerated,
        Func<ReflectedInjection, Task> onReflection)
    {
        if (SourceGeneratedProperties.Length > 0)
        {
            foreach (var metadata in SourceGeneratedProperties)
            {
                await onSourceGenerated(metadata);
            }
        }
        else if (ReflectionProperties.Length > 0)
        {
            foreach (var prop in ReflectionProperties)
            {
                await onReflection(prop);
            }
        }
    }

    /// <summary>
    /// Executes actions for all properties in parallel.
    /// </summary>
    public Task ForEachPropertyParallelAsync(
        Func<PropertyInjectionMetadata, Task> onSourceGenerated,
        Func<ReflectedInjection, Task> onReflection)
    {
        if (SourceGeneratedProperties.Length > 0)
        {
            return Helpers.ParallelTaskHelper.ForEachAsync(SourceGeneratedProperties, onSourceGenerated);
        }
        else if (ReflectionProperties.Length > 0)
        {
            return Helpers.ParallelTaskHelper.ForEachAsync(ReflectionProperties, onReflection);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Gets property values from an instance, abstracting source-gen vs reflection.
    /// Uses the source-generated getter delegate on <see cref="PropertyInjectionMetadata"/>
    /// when available and caches a reflection-based getter otherwise — no per-call
    /// <c>Type.GetProperty</c> lookup on the hot path.
    /// </summary>
    public IEnumerable<object?> GetPropertyValues(object instance)
    {
        if (SourceGeneratedProperties.Length > 0)
        {
            foreach (var metadata in SourceGeneratedProperties)
            {
                // Skip non-readable properties so the enumeration count matches the legacy
                // reflection behavior (old code did not yield for properties without a getter).
                var getter = metadata.GetOrCreateGetter();
                if (getter is not null)
                {
                    yield return getter(instance);
                }
            }
        }
        else if (ReflectionProperties.Length > 0)
        {
            foreach (var property in ReflectionProperties)
            {
                if (property.Getter != null) yield return property.Getter(instance);
            }
        }
    }
}
