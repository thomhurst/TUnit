using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using TUnit.Core.Enums;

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
                    await InitializeStaticPropertiesForType(type);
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
    public static async Task InitializeStaticPropertiesForType(Type type)
    {
        var context = TestSessionContext.GlobalStaticPropertyContext;
        var initializedTypes = _initializedTypes.GetValue(context, static _ => new());

        var staticProperties = type.GetProperties(BindingFlags.Public | BindingFlags.Static);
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
    private static async Task InitializeStaticProperty(PropertyInfo property, IDataSourceAttribute dataSourceAttr, TestBuilderContext context)
    {
        // Create metadata for the data source
        var metadata = new DataGeneratorMetadata
        {
            TestBuilderContext = new TestBuilderContextAccessor(context),
            MembersToGenerate = [],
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

                // Set the property value
                property.SetValue(null, value);

                // Only use the first value for static properties
                break;
            }
        }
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

    internal static bool ShouldScanAssembly(Assembly assembly)
    {
        var assemblyName = assembly.GetName();
        var name = assemblyName.Name;
        if (name == null)
        {
            return false;
        }

        if (IsFrameworkAssembly(assemblyName))
        {
            return false;
        }

        // Skip TUnit framework assemblies
        if (name is "TUnit" or "TUnit.Engine" or "TUnit.Core" or "TUnit.Assertions")
        {
            return false;
        }

        // Only scan assemblies that reference TUnit
        foreach (var reference in assembly.GetReferencedAssemblies())
        {
            if (reference.Name is { } refName
                && (refName.Equals("TUnit", StringComparison.Ordinal)
                    || refName.StartsWith("TUnit.", StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Distinguishes real framework assemblies from user libraries that share their name prefix
    /// (such as an unsigned <c>Microsoft.MyFixtures</c> or <c>SystemTests.Shared</c>).
    /// An assembly named <c>System</c>, <c>System.*</c>, or <c>Microsoft.*</c> is only treated as
    /// a framework assembly when it also carries one of Microsoft's public key tokens.
    /// </summary>
    internal static bool IsFrameworkAssembly(AssemblyName assemblyName)
    {
        var name = assemblyName.Name;
        if (name is null or "mscorlib" or "netstandard" or "testhost")
        {
            return true;
        }

        if (!HasFrameworkNamePrefix(name) || assemblyName.GetPublicKeyToken() is not { Length: 8 } tokenBytes)
        {
            return false;
        }

        ulong token = 0;
        foreach (var tokenByte in tokenBytes)
        {
            token = (token << 8) | tokenByte;
        }

        return token is 0xb77a5c561934e089 // ECMA / mscorlib / System
            or 0xb03f5f7f11d50a3a // .NET Framework / Microsoft
            or 0x31bf3856ad364e35 // Microsoft (ASP.NET / Roslyn / Azure / etc.)
            or 0xcc7b13ffcd2ddd51 // .NET Core / System.*
            or 0x7cec85d7bea7798e // System.Private.*
            or 0xadb9793829ddae60; // ASP.NET Core / Microsoft.Extensions
    }

    private static bool HasFrameworkNamePrefix(string name)
        => name.Equals("System", StringComparison.Ordinal)
            || name.StartsWith("System.", StringComparison.Ordinal)
            || name.StartsWith("Microsoft.", StringComparison.Ordinal);
}
