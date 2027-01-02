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
                    if (processedProperties.Add(metadata.PropertyName))
                    {
                        allProperties.Add(metadata);
                    }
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

    /// <summary>
    /// Creates an injection plan for reflection mode.
    /// </summary>
    [RequiresUnreferencedCode("Reflection mode requires runtime property discovery")]
    public static PropertyInjectionPlan BuildReflectionPlan(Type type)
    {
        var propertyDataSourcePairs = new List<ReflectedInjection>();
        var processedProperties = new HashSet<string>();

        // Walk up the inheritance chain to find all properties with data source attributes
        WalkInheritanceChain(type, currentType =>
        {
            var properties = currentType.GetProperties(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(p => p.CanWrite || p.SetMethod?.IsPublic == false);  // Include init-only properties

            foreach (var property in properties)
            {
                // Skip if a derived class already supplies a data source for this name
                if (processedProperties.Contains(property.Name))
                {
                    continue;
                }

                if (CreateReflectedInjection(property) is { } injection)
                {
                    processedProperties.Add(property.Name);
                    propertyDataSourcePairs.Add(injection);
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
    }

    /// <summary>
    /// Creates the injection of one property, or null when it has no data source.
    /// </summary>
    internal static ReflectedInjection? CreateReflectedInjection(PropertyInfo property)
    {
        // Reflection does not return a base property's attributes for its override. As in source-generated
        // mode, an override or hiding property without its own data source leaves the annotated one in place.
        foreach (var attr in property.GetCustomAttributes(inherit: true))
        {
            // Only one data source per property
            if (attr is IDataSourceAttribute dataSourceAttr)
                return new(property, PropertyInjectionMetadata.FindReadableDeclaration(property), CreateFactory(property, dataSourceAttr));
        }

        return null;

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

    internal Type? StaticDeclaringType => (Property.GetMethod ?? Property.SetMethod)?.IsStatic == true ? Property.DeclaringType : null;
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
