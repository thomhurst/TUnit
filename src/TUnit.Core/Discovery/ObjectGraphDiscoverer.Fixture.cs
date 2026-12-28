using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using TUnit.Core.Interfaces;
using TUnit.Core.PropertyInjection;

namespace TUnit.Core.Discovery;

internal sealed partial class ObjectGraphDiscoverer
{
    // Null InitializerName denotes the injected-property pass. The second pass has
    // different exception semantics and can encounter the same property again.
    private readonly record struct FixtureProperty(Func<object, object?> GetValue, bool IsStatic, string? InitializerName = null);

    private static readonly ConcurrentDictionary<Type, FixtureProperty[]> FixtureProperties = new();

    internal async ValueTask VisitTestInstanceGraphAsync(object instance, TestContext context,
        ITestInstancePropertyExecutor? executor, Func<ObjectGraph, CancellationToken, Task> visit, CancellationToken cancellationToken)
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
                var value = executor == null || property.IsStatic
                    ? property.GetValue(instance)
                    : await ReadPropertyAsync(executor, context, property.GetValue, instance, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (value == null || (property.InitializerName != null && value is not IAsyncInitializer) || !visited.Add(value))
                {
                    continue;
                }

                // Recurse immediately, outside the executor. A batched read would change
                // the order of observable getters, failures and reference deduplication.
                TryAddToHashSet(objectsByDepth, 1, value);
                DiscoverNestedObjects(value, objectsByDepth, visited, 2, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && property.InitializerName != null)
            {
                throw InitializerPropertyFailure(type, property.InitializerName, ex);
            }
        }

        // Run the visitor before returning so ordinary getters and child initializers share
        // the same execution context. Changes stay local to nested initialization.
        await visit(new ObjectGraph(objectsByDepth), cancellationToken).ConfigureAwait(false);
    }

    private static ValueTask<object?> ReadPropertyAsync(ITestInstancePropertyExecutor executor, TestContext context,
        Func<object, object?> getter, object instance, CancellationToken cancellationToken)
    {
        return executor.GetTestInstanceProperty(context, () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return getter(instance);
        }, context.SessionCancellationToken);
    }

    // Only closed leaf types are safe to skip. An object or interface getter can
    // expose a different dependency from the value originally assigned by TUnit.
    private static bool IsInert(Type type)
    {
        // Generated metadata already unwraps nullable value types.
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type.IsPrimitive || type.IsEnum || SkipTypes.Contains(type);
    }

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
                    const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                    var isStatic = metadata.ContainingType.GetProperty(metadata.PropertyName, flags) != null;
                    properties.Add(new FixtureProperty(getter, isStatic));
                }
            }
        }
        else
        {
            foreach (var injection in plan.ReflectionProperties)
            {
                // A null getter means that the value cannot be read or must not be.
                if (!IsInert(injection.Property.PropertyType) && injection.Getter is { } getter)
                {
                    properties.Add(new FixtureProperty(getter, injection.Property.GetMethod?.IsStatic == true));
                }
            }
        }

        if (!ShouldSkipType(type))
        {
            var initializers = GetFlattenedInitializerProperties(type);
            if (initializers.Generated is { } generated)
            {
                foreach (var property in generated)
                {
                    properties.Add(new FixtureProperty(property.GetValue, false, property.PropertyName));
                }
            }
            else
            {
                foreach (var property in initializers.Reflected!)
                {
                    properties.Add(new FixtureProperty(instance => ReadReflectedGetter(property, instance), false, property.Name));
                }
            }
        }

        return properties.ToArray();
    }
}
