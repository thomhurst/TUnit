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
        string propertyName,
        Type propertyType)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        // Generated metadata identifies the declaration. Older registrations may name
        // a derived type or use a different property type for nullable values.
        var property = containingType.GetProperty(propertyName, flags | BindingFlags.DeclaredOnly, null, propertyType, Type.EmptyTypes, null)
            ?? containingType.GetProperty(propertyName, flags, null, propertyType, Type.EmptyTypes, null)
            ?? containingType.GetProperty(propertyName, flags);

        if (property == null)
        {
            throw new InvalidOperationException(
                $"Property '{propertyName}' not found on type '{containingType.Name}'");
        }

        return property;
    }
}
