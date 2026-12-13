using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace TUnit.Core.Extensions;

public static class MetadataExtensions
{
    public static Type DeclaringType(this MethodMetadata method) => method.Class.Type;

    public static string MethodName(this MethodMetadata method) => method.Name;

    public static string DisplayName(this MethodMetadata method) => method.Name;

    public static bool IsGenericMethodDefinition(this MethodMetadata method) => method.GenericTypeCount > 0;

    public static MethodInfo GetReflectionInfo(this MethodMetadata method)
    {
        return method.ReflectionInfo ?? GetMethodFromType(method.Type, method.Name, method.Parameters, method.GenericTypeCount);
    }

    public static IEnumerable<Attribute> GetCustomAttributes(this MethodMetadata method)
    {
        return
        [
            ..method.GetReflectionInfo().GetCustomAttributesSafe(),
            ..method.Type.GetCustomAttributesSafe(),
            ..method.Type.Assembly.GetCustomAttributesSafe()
        ];
    }

    /// <summary>
    /// Gets the <paramref name="occurrence"/>-th attribute, counting from zero, whose type (or generic type
    /// definition) has the full name <paramref name="attributeTypeName"/>, in the order of
    /// <see cref="GetCustomAttributes(MethodMetadata)"/>. Attributes of other types are not constructed.
    /// </summary>
    /// <remarks>
    /// Used by generated code to read filter attributes it cannot name, without running the constructors of
    /// unrelated attributes such as data sources (#7671). It is not meant to be used directly.
    /// </remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Attribute? GetCustomAttribute(this MethodMetadata method, string attributeTypeName, int occurrence)
    {
        bool Include(Type type) => (type.IsGenericType ? type.GetGenericTypeDefinition() : type).FullName == attributeTypeName;

        foreach (var attributes in new[]
                 {
                     method.GetReflectionInfo().GetCustomAttributesWhere(Include),
                     method.Type.GetCustomAttributesWhere(Include),
                     method.Type.Assembly.GetCustomAttributesWhere(Include)
                 })
        {
            if (occurrence < attributes.Length)
            {
                return attributes[occurrence];
            }

            occurrence -= attributes.Length;
        }

        return null;
    }

    /// <summary>
    /// The method, class and assembly attributes of a test, in that order, as
    /// <see cref="GetCustomAttributes(MethodMetadata)"/> returns them, without data-source attributes.
    /// Data-source attributes are never constructed, so a throwing data-source constructor cannot fail the
    /// caller (#7671).
    /// </summary>
    internal static Attribute[] GetCustomAttributesExceptDataSources(MethodInfo method, Type type)
    {
        return
        [
            ..method.GetCustomAttributesWhere(IsNotDataSource),
            ..type.GetCustomAttributesWhere(IsNotDataSource),
            ..type.Assembly.GetCustomAttributesWhere(IsNotDataSource)
        ];
    }

    private static readonly Func<Type, bool> IsNotDataSource = static type => !typeof(IDataSourceAttribute).IsAssignableFrom(type);

    /// <summary>
    /// Gets a method from the specified type with proper AOT attribution
    /// </summary>
    private static MethodInfo GetMethodFromType(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods)] Type type,
        string name,
        ParameterMetadata[] parameters,
        int genericTypeCount)
    {
        // Optimize: Avoid LINQ Select in hot path - use manual parameter comparison
        var methods = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy);

        MethodInfo? soleCandidate = null;
        var candidateCount = 0;
        foreach (var method in methods)
        {
            if (method.Name != name || (method.IsGenericMethod ? method.GetGenericArguments().Length : 0) != genericTypeCount)
                continue;

            var methodParams = method.GetParameters();
            if (methodParams.Length != parameters.Length)
                continue;

            soleCandidate = method;
            candidateCount++;
            bool parametersMatch = true;
            for (int i = 0; i < parameters.Length; i++)
            {
                if (!(method.ContainsGenericParameters
                    ? MatchesTypeInfo(methodParams[i].ParameterType, parameters[i].TypeInfo)
                    : methodParams[i].ParameterType == parameters[i].Type))
                {
                    parametersMatch = false;
                    break;
                }
            }

            if (parametersMatch)
                return method;
        }

        // Older metadata can erase shapes such as T[] to object. Preserve its unambiguous
        // lookup without allowing a name-only fallback to select the wrong overload.
        if (candidateCount == 1)
        {
            return soleCandidate!;
        }

        throw new InvalidOperationException($"Method '{name}' with {genericTypeCount} generic parameter(s) and {parameters.Length} parameter(s) not found in type '{type.FullName}'.");
    }

    private static bool MatchesTypeInfo(Type type, TypeInfo typeInfo)
    {
        switch (typeInfo)
        {
            case ConcreteType concrete:
                return type == concrete.Type;
            case GenericParameter generic:
                return type.IsGenericParameter && type.GenericParameterPosition == generic.Position
                    && (type.DeclaringMethod is not null) == generic.IsMethodParameter;
            case ArrayType array:
                return type.IsArray && type.GetArrayRank() == array.Rank && TypeInfoDescriber.IsVector(type) == array.IsVector
                    && MatchesTypeInfo(type.GetElementType()!, array.ElementType);
            case ConstructedGeneric constructed:
                if (!type.IsGenericType || type.GetGenericTypeDefinition() != constructed.GenericDefinition)
                {
                    return false;
                }
                var arguments = type.GetGenericArguments();
                if (arguments.Length != constructed.TypeArguments.Length)
                {
                    return false;
                }
                for (var i = 0; i < arguments.Length; i++)
                {
                    if (!MatchesTypeInfo(arguments[i], constructed.TypeArguments[i]))
                    {
                        return false;
                    }
                }
                return true;
            default:
                return false;
        }
    }
}
