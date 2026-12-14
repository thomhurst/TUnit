using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using TUnit.Core.Interfaces;
using TUnit.Core.PropertyInjection;

namespace TUnit.Core.Discovery;

internal sealed partial class ObjectGraphDiscoverer
{
    // Null InitializerName denotes the injected-property pass. The second pass has
    // different exception semantics and can encounter the same property again.
    private readonly record struct FixtureProperty(Func<object, object?> GetValue, string? InitializerName = null);

    private static readonly ConcurrentDictionary<Type, FixtureProperty[]> FixtureProperties = new();

    internal ObjectGraph DiscoverTestInstanceGraph(object instance, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var type = instance.GetType();
        var properties = FixtureProperties.GetOrAdd(type, static t => BuildFixtureProperties(t));
        var objectsByDepth = new Dictionary<int, HashSet<object>>();
        var visited = new HashSet<object>(ReferenceComparer) { instance };
        TryAddToHashSet(objectsByDepth, 0, instance);

        foreach (var property in properties)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var value = property.GetValue(instance);
                cancellationToken.ThrowIfCancellationRequested();
                if (value == null || (property.InitializerName != null && value is not IAsyncInitializer) || !visited.Add(value))
                {
                    continue;
                }

                // Recurse immediately. A batched read would change
                // the order of observable getters, failures and reference deduplication.
                TryAddToHashSet(objectsByDepth, 1, value);
                DiscoverNestedObjects(value, objectsByDepth, visited, 2, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && property.InitializerName != null)
            {
                throw InitializerPropertyFailure(type, property.InitializerName, ex);
            }
        }

        return new ObjectGraph(objectsByDepth);
    }

    // Only closed leaf types are safe to skip. An object or interface getter can
    // expose a different dependency from the value originally assigned by TUnit.
    private static bool IsInert(Type type) => type.IsPrimitive || type.IsEnum || SkipTypes.Contains(type);

    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "As in TraverseInitializerPropertiesViaReflection, only types without generated initializer metadata use the reflection fallback.")]
    private static FixtureProperty[] BuildFixtureProperties(Type type)
    {
        var properties = new List<FixtureProperty>();
        var plan = PropertyInjectionCache.GetOrCreatePlan(type);
        if (plan.SourceGeneratedProperties.Length > 0)
        {
            foreach (var metadata in plan.SourceGeneratedProperties)
            {
                if (!IsInert(metadata.PropertyType) && metadata.GetOrCreateGetter() is { } getter)
                {
                    properties.Add(new FixtureProperty(getter));
                }
            }
        }
        else
        {
            foreach (var (property, _) in plan.ReflectionProperties)
            {
                if (!IsInert(property.PropertyType))
                {
                    properties.Add(new FixtureProperty(property.GetValue));
                }
            }
        }

        if (!ShouldSkipType(type))
        {
            if (GetFlattenedInitializerProperties(type) is { } flattened)
            {
                foreach (var property in flattened)
                {
                    properties.Add(new FixtureProperty(property.GetValue, property.PropertyName));
                }
            }
            else
            {
                foreach (var property in PropertyCacheManager.GetCachedProperties(type))
                {
                    if (typeof(IAsyncInitializer).IsAssignableFrom(property.PropertyType))
                    {
                        properties.Add(new FixtureProperty(property.GetValue, property.Name));
                    }
                }
            }
        }

        return properties.ToArray();
    }
}
