using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using TUnit.Core.Interfaces;

namespace TUnit.Core.Discovery;

/// <summary>
/// Registry for IAsyncInitializer property metadata generated at compile time.
/// Used for AOT-compatible nested initializer discovery.
/// </summary>
public static class InitializerPropertyRegistry
{
    private static readonly ConcurrentDictionary<Type, (InitializerPropertyInfo[]? Properties, (string Name, Type PropertyType, bool DeclaredOnly, PropertyInfo? Replacement)[]? Hidden)> Registry = new();

    /// <summary>
    /// Registers explicit getter delegates. This overload also accepts older generated code
    /// without exclusion metadata. A matching CLR property on an unregistered subtype
    /// cannot replace or suppress the supplied delegate. This overload treats all
    /// supplied delegates as explicit, regardless of <see cref="InitializerPropertyInfo.IsFallback"/>
    /// or <see cref="InitializerPropertyInfo.DeclaringType"/>.
    /// Returns a dummy value for use as a static field initializer.
    /// </summary>
    public static int Register(Type type, InitializerPropertyInfo[] properties)
    {
        Registry[type] = (properties, null);
        return 0;
    }

    /// <summary>
    /// Registers generated initializer getters and the signatures hidden by this type. Pass an
    /// empty exclusion array when no properties are hidden. A private property
    /// hides a getter only on its declaring type (<c>DeclaredOnly</c>).
    /// A readable non-public declaration can provide its own <c>Replacement</c>. A setter-only
    /// or error-obsolete replacement blocks the getter at its declaring type. A null replacement blocks
    /// it at the registered type. An empty getter list records only the exclusions.
    /// </summary>
    public static int Register(Type type, InitializerPropertyInfo[] properties, (string Name, Type PropertyType, bool DeclaredOnly, PropertyInfo? Replacement)[] hiddenProperties)
    {
        Registry[type] = (properties.Length == 0 ? null : properties, hiddenProperties);
        return 0;
    }

    internal static (InitializerPropertyInfo[]? Properties, (string Name, Type PropertyType, bool DeclaredOnly, PropertyInfo? Replacement)[]? Hidden) GetRegistration(Type type)
        => Registry.TryGetValue(type, out var registration) ? registration : default;

    /// <summary>
    /// Gets property metadata for a type, or null if not registered.
    /// </summary>
    public static InitializerPropertyInfo[]? GetProperties(Type type)
    {
        return GetRegistration(type).Properties;
    }

    /// <summary>
    /// Checks if a type has registered property metadata.
    /// </summary>
    public static bool HasRegistration(Type type)
    {
        return GetProperties(type) != null;
    }
}

/// <summary>
/// Metadata about a property that returns an IAsyncInitializer.
/// </summary>
public sealed class InitializerPropertyInfo
{
    /// <summary>
    /// The type declaring a generated getter. Static discovery uses this identity
    /// to avoid reading the same property again after injection traversal.
    /// Leave null for a delegate that does not represent a CLR property.
    /// </summary>
    public Type? DeclaringType { get; init; }

    /// <summary>
    /// The name of the property.
    /// </summary>
    public required string PropertyName { get; init; }

    /// <summary>
    /// The property type.
    /// </summary>
    public required Type PropertyType { get; init; }

    /// <summary>
    /// Defer an inherited getter until all exclusions are known. Ordinary copies fill
    /// missing names. Closed generic registrations retain their derived-first order
    /// among generated getters. Explicit registrations take precedence over copies.
    /// </summary>
    public bool IsFallback { get; init; }

    /// <summary>
    /// Delegate to get the property value from an instance.
    /// </summary>
    public required Func<object, object?> GetValue { get; init; }
}
