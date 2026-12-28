using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using TUnit.Core.Enums;
using TUnit.Core.Helpers;
using TUnit.Core.PropertyInjection;
using TUnit.Core.StaticProperties;

namespace TUnit.Core;

/// <summary>
/// Handles initialization of static properties with data sources in reflection mode
/// </summary>
[RequiresUnreferencedCode("Reflection mode requires dynamic access for static property initialization")]
public static class StaticPropertyReflectionInitializer
{
    // A static property is shared by every session in the process. Keep one value until
    // all sessions that discovered it have released their claim.
    private static readonly ConditionalWeakTable<TestBuilderContext, SessionInitialization> _initializedTypes = new();

    private static readonly ConditionalWeakTable<Type, SharedInitialization> _sharedInitializations = new();

    private static readonly ConcurrentDictionary<Type, StaticPropertyMetadata[]> _runtimeInitializers = new();

    // Cache metadata by the declaring type so inherited properties share the same session lease.
    internal static IEnumerable<StaticPropertyMetadata> GetRuntimeInitializers(Type type)
    {
        if (type.ContainsGenericParameters)
        {
            yield break;
        }

        for (var current = type; current != null && current != typeof(object); current = current.BaseType)
        {
            foreach (var initializer in _runtimeInitializers.GetOrAdd(current, static declaringType =>
                declaringType.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)
                    .Where(property => property.CanWrite && GetFirstDataSourceAttribute(property) != null)
                    .Select(property => new StaticPropertyMetadata
                    {
                        DeclaringType = declaringType,
                        PropertyName = property.Name,
                        PropertyType = property.PropertyType,
                        InitializerAsync = () => InitializeStaticProperty(property, GetFirstDataSourceAttribute(property)!,
                            TestSessionContext.GlobalStaticPropertyContext)
                    }).ToArray()))
            {
                yield return initializer;
            }
        }
    }

    /// <summary>
    /// Collects the runtime initializers that <paramref name="type"/> needs, including those of fixtures declared by
    /// its injected properties. Dependencies come first, so a fixture's statics are set before it is initialized.
    /// </summary>
    internal static void CollectRuntimeInitializers(Type type, HashSet<Type> visitedTypes, Action<StaticPropertyMetadata> add)
    {
        if (type.IsInterface || type.ContainsGenericParameters || !visitedTypes.Add(type))
        {
            return;
        }

        var initializers = GetRuntimeInitializers(type).ToArray();
        foreach (var initializer in initializers)
        {
            CollectRuntimeInitializers(initializer.PropertyType, visitedTypes, add);
        }

        var plan = PropertyInjectionCache.GetOrCreatePlan(type);
        foreach (var property in plan.SourceGeneratedProperties)
        {
            CollectRuntimeInitializers(property.PropertyType, visitedTypes, add);
        }

        foreach (var injection in plan.ReflectionProperties)
        {
            CollectRuntimeInitializers(injection.Property.PropertyType, visitedTypes, add);
        }

        foreach (var initializer in initializers)
        {
            add(initializer);
        }
    }

    // Opportunistic discovery: an assembly that cannot be scanned is reported and skipped.
    internal static IEnumerable<Type> GetScannableTypes(Action<Assembly, Exception> onScanFailed)
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type[] types;
            try
            {
                if (assembly.IsDynamic || !ShouldScanAssembly(assembly))
                {
                    continue;
                }

                types = assembly.GetExportedTypes();
            }
            catch (Exception ex)
            {
                onScanFailed(assembly, ex);
                continue;
            }

            foreach (var type in types)
            {
                if (type is { IsClass: true, IsAbstract: false, ContainsGenericParameters: false })
                {
                    yield return type;
                }
            }
        }
    }

    private sealed class SessionInitialization
    {
        public readonly ConcurrentDictionary<Type, bool> Types = new();
    }

    // Encapsulates the shared value's lease: acquisition and final release use the same gate.
    // A failed initialization remains visible until the last lease is released.
    private sealed class SharedInitialization
    {
        private readonly SemaphoreSlim _gate = new(1, 1);
        private int _owners;
        private TestBuilderContext? _context;
        private Exception? _error;

        [RequiresUnreferencedCode("Data source initialization may require dynamic code generation")]
        public async Task AcquireAsync(Type type, PropertyInfo[] properties, TestBuilderContext sessionContext,
            SessionInitialization session)
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!session.Types.TryAdd(type, true))
                {
                    if (_error is { } priorError)
                    {
                        throw new InvalidOperationException($"Static property initialization failed for {type.FullName}", priorError);
                    }
                    return;
                }

                var first = _owners++ == 0;
                if (first)
                {
                    _context = new TestBuilderContext { TestMetadata = sessionContext.TestMetadata };
                    _error = null;
                }

                // Register before initialization so partial initialization also gets cleaned up.
                TestSessionContext.RegisterStaticOnDispose(sessionContext, (_, _) => ReleaseAsync());

                if (first)
                {
                    try
                    {
                        await InitializeTypeAsync(type, properties, _context!).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _error = ex;
                        throw;
                    }
                }
                else if (_error is { } error)
                {
                    throw new InvalidOperationException($"Static property initialization failed for {type.FullName}", error);
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        private async ValueTask ReleaseAsync()
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (--_owners != 0)
                {
                    return;
                }

                var context = _context!;
                var onDispose = TestSessionContext.TakeStaticOnDispose(context);
                _context = null;
                _error = null;
                var exceptions = new List<Exception>();
                foreach (var invocation in onDispose?.InvocationList ?? [])
                {
                    try
                    {
                        await invocation.InvokeAsync(context, null!).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        exceptions.Add(ex);
                    }
                }

                // The private initialization context owns DI scopes independently of OnDispose.
                // Drain even after failed initialization or a throwing callback.
                if (context.EventsIfCreated?.DetachDataRowScopes() is { } scopes)
                {
                    await scopes.CompleteAsync(exceptions).ConfigureAwait(false);
                }

                if (exceptions.Count > 0)
                {
                    throw new AggregateException("Errors occurred while disposing reflection static properties", exceptions);
                }
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    /// <summary>
    /// Initializes static properties with data sources for all loaded types
    /// </summary>
    [RequiresUnreferencedCode("Data source initialization may require dynamic code generation")]
    public static async Task InitializeAllStaticPropertiesAsync()
    {
        // Generated initializers run through StaticPropertyHandler, including in reflection mode.
        var registeredProperties = new HashSet<(Type, string)>(StaticPropertyRegistry.GetRegisteredProperties()
            .Select(property => (property.DeclaringType, property.PropertyName)));
        var assemblies = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && ShouldScanAssembly(a));

        foreach (var assembly in assemblies)
        {
            try
            {
                var types = assembly.GetExportedTypes()
                    .Where(t => t is { IsClass: true, IsAbstract: false });

                foreach (var type in types)
                {
                    await InitializeStaticPropertiesForType(type, registeredProperties);
                }
            }
            catch (Exception ex)
            {
                // Log but don't fail - some assemblies might not be accessible
                Console.WriteLine($"Warning: Failed to scan assembly {assembly.FullName} for static properties: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Initializes static properties with data sources for a specific type
    /// </summary>
    [RequiresUnreferencedCode("Data source initialization may require dynamic code generation")]
    public static Task InitializeStaticPropertiesForType(Type type)
        => InitializeStaticPropertiesForType(type, null);

    [RequiresUnreferencedCode("Data source initialization may require dynamic code generation")]
    private static async Task InitializeStaticPropertiesForType(Type type, HashSet<(Type, string)>? registeredProperties)
    {
        var context = TestSessionContext.GlobalStaticPropertyContext;
        var initializedTypes = _initializedTypes.GetValue(context, static _ => new());

        var staticProperties = type.GetProperties(BindingFlags.Public | BindingFlags.Static);
        if (registeredProperties != null)
        {
            staticProperties = staticProperties.Where(property =>
                !registeredProperties.Contains((property.DeclaringType!, property.Name))).ToArray();
        }
        if (staticProperties.Length == 0)
        {
            initializedTypes.Types.TryAdd(type, true);
            return;
        }

        var shared = _sharedInitializations.GetValue(type, static _ => new());
        await shared.AcquireAsync(type, staticProperties, context, initializedTypes).ConfigureAwait(false);
    }

    [RequiresUnreferencedCode("Data source initialization may require dynamic code generation")]
    private static async Task InitializeTypeAsync(Type type, PropertyInfo[] staticProperties, TestBuilderContext context)
    {
        foreach (var property in staticProperties)
        {
            if (!property.CanWrite)
            {
                continue;
            }

            // Single-pass lookup avoids materialising the attribute array twice
            // (once to filter, once to fetch) and skips properties with no data source.
            var dataSourceAttr = GetFirstDataSourceAttribute(property);
            if (dataSourceAttr is null)
            {
                continue;
            }

            try
            {
                await InitializeStaticProperty(property, dataSourceAttr, context);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Failed to initialize static property {type.FullName}.{property.Name}: {ex.Message}", ex);
            }
        }
    }

    private static IDataSourceAttribute? GetFirstDataSourceAttribute(PropertyInfo property)
    {
        foreach (var attribute in property.GetCustomAttributes())
        {
            if (attribute is IDataSourceAttribute dataSource)
            {
                return dataSource;
            }
        }

        return null;
    }

    [RequiresUnreferencedCode("Data source initialization may require dynamic code generation")]
    private static async Task<object?> InitializeStaticProperty(PropertyInfo property, IDataSourceAttribute dataSourceAttr, TestBuilderContext context)
    {
        // Create metadata for the data source, including the member DI must resolve.
        var propertyMetadata = ClassMetadataHelper.GetPropertyMetadata(property);
        var metadata = new DataGeneratorMetadata
        {
            TestBuilderContext = new TestBuilderContextAccessor(context),
            MembersToGenerate = [propertyMetadata],
            TestInformation = null!,
            Type = DataGeneratorType.Property,
            TestSessionId = string.Empty,
            TestClassInstance = null,
            ClassInstanceArguments = null
        };

        // Get the first value from the data source
        await foreach (var dataFactory in dataSourceAttr.GetDataRowsAsync(metadata))
        {
            var dataArray = await dataFactory();
            if (dataArray?.Length > 0)
            {
                var value = dataArray[0];

                // Resolve any async values
                value = await ResolveValue(value);

                // Apply the same conversions (implicit operators, for example) as per-test injection
                value = CastHelper.CastIfNeeded(property.PropertyType, value);

                // Set the property value
                property.SetValue(null, value);

                // Only use the first value for static properties
                return value;
            }
        }

        return null;
    }

    private static async Task<object?> ResolveValue(object? value)
    {
        if (value == null)
        {
            return null;
        }

        // If it's a Task, await it
        if (value is Task task)
        {
            await task.ConfigureAwait(false);

            var taskType = task.GetType();
            if (taskType.IsGenericType && taskType.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var resultProperty = taskType.GetProperty("Result");
                return resultProperty?.GetValue(task);
            }

            return null;
        }

        // If it's a Func<T>, invoke it
        var type = value.GetType();
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Func<>))
        {
            var result = ((Delegate)value).DynamicInvoke();

            // Recursively resolve in case it returns a Task
            return await ResolveValue(result).ConfigureAwait(false);
        }

        return value;
    }

    private static bool ShouldScanAssembly(Assembly assembly)
    {
        var name = assembly.GetName().Name;
        if (name == null)
        {
            return false;
        }

        // Skip system and framework assemblies
        if (name.StartsWith("System") || name.StartsWith("Microsoft") || name == "mscorlib" || name == "netstandard")
        {
            return false;
        }

        // Skip TUnit engine assemblies
        if (name == "TUnit.Engine" || name == "TUnit.Core")
        {
            return false;
        }

        // Only scan assemblies that reference TUnit
        return assembly.GetReferencedAssemblies().Any(a =>
            a.Name != null && (a.Name.StartsWith("TUnit") || a.Name == "TUnit"));
    }
}
