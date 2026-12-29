using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace TUnit.Core.PropertyInjection;

/// <summary>
/// Helper class for property-related operations.
/// Consolidates property reflection logic in one place.
/// </summary>
internal static class PropertyHelper
{
    /// <summary>
    /// Gets PropertyInfo in an AOT-safe manner.
    /// Searches for both public and non-public properties to support internal properties.
    /// </summary>
    public static PropertyInfo GetPropertyInfo(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties)]
        Type containingType,
        string propertyName)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        // Prefer the type's own declaration. Native AOT finds a setter-only override and its base property
        // ambiguous, as does every runtime when a property hides one of a different type.
        var property = containingType.GetProperty(propertyName, flags | BindingFlags.DeclaredOnly)
            ?? containingType.GetProperty(propertyName, flags | BindingFlags.FlattenHierarchy);

        if (property == null)
        {
            throw new InvalidOperationException(
                $"Property '{propertyName}' not found on type '{containingType.Name}'");
        }

        return property;
    }
}
