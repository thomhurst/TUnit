using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace TUnit.Core.Extensions;

public static class ReflectionExtensions
{
    internal static string GetFormattedName(this Type type)
    {
        if (!type.IsGenericType)
        {
            return type.Name;
        }

        var genericArguments = string.Join(',', type.GetGenericArguments().Select(GetFormattedName));

        var backtickIndex = type.Name.IndexOf("`", StringComparison.Ordinal);
        if (backtickIndex == -1)
        {
            return $"{type.Name}<{genericArguments}>";
        }

        return $"{type.Name[..backtickIndex]}<{genericArguments}>";
    }

    internal static bool HasExactAttribute<T>(this MemberInfo member)
    {
        return HasAttribute<T>(member, false);
    }

    /// <summary>
    /// Checks if an ICustomAttributeProvider has an attribute of the specified type (exact match, no inheritance).
    /// </summary>
    /// <typeparam name="T">The type of attribute to check for</typeparam>
    /// <param name="provider">The attribute provider</param>
    /// <returns>True if the attribute is present, false otherwise</returns>
    internal static bool HasExactAttribute<T>(this ICustomAttributeProvider provider)
    {
        return HasAttribute<T>(provider, false);
    }

    internal static bool HasAttribute<T>(this MemberInfo member, bool inherit = true)
    {
        return ((ICustomAttributeProvider) member).HasAttribute<T>(inherit);
    }

    /// <summary>
    /// Checks if an ICustomAttributeProvider has an attribute of the specified type.
    /// </summary>
    /// <typeparam name="T">The type of attribute to check for</typeparam>
    /// <param name="provider">The attribute provider</param>
    /// <param name="inherit">Whether to search the inheritance chain</param>
    /// <returns>True if the attribute is present, false otherwise</returns>
    internal static bool HasAttribute<T>(this ICustomAttributeProvider provider, bool inherit = true)
    {
        try
        {
            if (typeof(T).IsAssignableTo(typeof(Attribute)) && provider is MemberInfo member)
            {
                return member.IsDefined(typeof(T), inherit);
            }

            foreach (var x in provider.GetCustomAttributes(inherit))
            {
                if (x is T)
                {
                    return true;
                }
            }
            return false;
        }
        catch (NotSupportedException ex) when (ex.Message.Contains("Generic types are not valid"))
        {
            // Fall back to safe method for .NET Framework
            foreach (var x in provider.GetCustomAttributesSafe(inherit))
            {
                if (x is T)
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// Gets custom attributes from an ICustomAttributeProvider, handling generic attributes on .NET Framework.
    /// </summary>
    /// <param name="provider">The attribute provider (MemberInfo, Assembly, ParameterInfo, etc.)</param>
    /// <param name="inherit">Whether to search the inheritance chain</param>
    /// <returns>An array of attributes</returns>
    /// <remarks>
    /// Works around the limitation in .NET Framework where GetCustomAttributes
    /// throws NotSupportedException for generic attributes.
    /// </remarks>
    public static Attribute[] GetCustomAttributesSafe(this ICustomAttributeProvider provider, bool inherit = true)
    {
#if NETSTANDARD
        return GetAttributesViaCustomAttributeData(provider, typeof(Attribute), inherit);
#else
        return provider.GetCustomAttributes(inherit).Cast<Attribute>().ToArray();
#endif
    }

    /// <summary>
    /// Gets custom attributes of a specific type from an ICustomAttributeProvider, handling generic attributes on .NET Framework.
    /// </summary>
    /// <typeparam name="T">The type of attribute to get</typeparam>
    /// <param name="provider">The attribute provider (MemberInfo, Assembly, ParameterInfo, etc.)</param>
    /// <param name="inherit">Whether to search the inheritance chain</param>
    /// <returns>An array of attributes of the specified type</returns>
    public static T[] GetCustomAttributesSafe<T>(this ICustomAttributeProvider provider, bool inherit = true) where T : Attribute
    {
#if NETSTANDARD
        return GetAttributesViaCustomAttributeData(provider, typeof(T), inherit)
                .OfType<T>()
                .ToArray();
#else
        var attrs = provider.GetCustomAttributes(typeof(T), inherit);
        if (attrs is T[] typed)
        {
            return typed;
        }
        return Array.ConvertAll(attrs, static a => (T)a);
#endif
    }

    [RequiresUnreferencedCode("Attribute instantiation uses reflection for .NET Framework compatibility")]
    private static Attribute[] GetAttributesViaCustomAttributeData(ICustomAttributeProvider provider, Type attributeType, bool inherit)
    {
        var attributes = new List<Attribute>();

        IList<CustomAttributeData> customAttributeDataList;

        if (provider is MemberInfo memberInfo)
        {
            customAttributeDataList = CustomAttributeData.GetCustomAttributes(memberInfo);
        }
        else if (provider is Assembly assembly)
        {
            customAttributeDataList = CustomAttributeData.GetCustomAttributes(assembly);
        }
        else if (provider is ParameterInfo parameterInfo)
        {
            customAttributeDataList = CustomAttributeData.GetCustomAttributes(parameterInfo);
        }
        else if (provider is Module module)
        {
            customAttributeDataList = CustomAttributeData.GetCustomAttributes(module);
        }
        else
        {
            return [];
        }

        var filteredList = customAttributeDataList
            .Where(x => attributeType == typeof(Attribute) || (inherit
                ? x.AttributeType.IsAssignableTo(attributeType)
                : x.AttributeType == attributeType));

        foreach (var attributeData in filteredList)
        {
            try
            {
                var attribute = CreateAttributeInstance(attributeData);

                if (attribute != null)
                {
                    attributes.Add(attribute);
                }
            }
            catch
            {
            }
        }

        if (inherit && provider is MemberInfo member)
        {
            var seen = new HashSet<Type>(attributes.Select(attribute => attribute.GetType()));
            foreach (var baseMember in GetInheritedAttributeMembers(member))
            {
                // Inspect usage on the concrete attribute type, as Type.GetCustomAttributes does.
                // A base attribute class's usage does not supply the runtime defaults.
                var declaredTypes = new HashSet<Type>();
                foreach (var data in CustomAttributeData.GetCustomAttributes(baseMember))
                {
                    var concreteType = data.AttributeType;
                    if (!attributeType.IsAssignableFrom(concreteType))
                    {
                        continue;
                    }

                    var usage = CustomAttributeData.GetCustomAttributes(concreteType)
                        .FirstOrDefault(attribute => attribute.AttributeType == typeof(AttributeUsageAttribute));
                    var inherited = true;
                    var allowMultiple = false;
                    if (usage != null)
                    {
                        foreach (var argument in usage.NamedArguments)
                        {
                            if (argument.MemberName == nameof(AttributeUsageAttribute.Inherited)) inherited = (bool)argument.TypedValue.Value!;
                            if (argument.MemberName == nameof(AttributeUsageAttribute.AllowMultiple)) allowMultiple = (bool)argument.TypedValue.Value!;
                        }
                    }

                    if (inherited && (allowMultiple || !seen.Contains(concreteType)))
                    {
                        try
                        {
                            if (CreateAttributeInstance(data) is { } attribute)
                            {
                                attributes.Add(attribute);
                            }
                        }
                        catch
                        {
                            // Preserve the fallback's handling of attributes that cannot be instantiated.
                        }
                    }
                    declaredTypes.Add(concreteType);
                }
                seen.UnionWith(declaredTypes);
            }
        }

        return attributes.ToArray();
    }

    [RequiresUnreferencedCode("Base method attribute discovery uses reflection for .NET Framework compatibility")]
    private static IEnumerable<MemberInfo> GetInheritedAttributeMembers(MemberInfo member)
    {
        if (member is Type type)
        {
            for (var baseType = type.BaseType; baseType != null && baseType != typeof(object); baseType = baseType.BaseType)
            {
                yield return baseType;
            }
        }
        else if (member is MethodInfo { IsVirtual: true } method)
        {
            var definition = method.GetBaseDefinition();
            if (definition == method)
            {
                yield break;
            }

            for (var baseType = method.DeclaringType?.BaseType; baseType != null; baseType = baseType.BaseType)
            {
                foreach (var candidate in baseType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    // Slot identity also works for constructed generic bases and excludes overloads/new slots.
                    var candidateDefinition = candidate.GetBaseDefinition();
                    if (candidateDefinition.Module == definition.Module && candidateDefinition.MetadataToken == definition.MetadataToken)
                    {
                        yield return candidate;
                        break;
                    }
                }
            }
        }
    }

    [RequiresUnreferencedCode("Attribute instantiation uses reflection for .NET Framework compatibility")]
    private static Attribute? CreateAttributeInstance(CustomAttributeData attributeData)
    {
        var attributeType = attributeData.AttributeType;

        if (attributeType.IsGenericTypeDefinition)
        {
            return null;
        }

        var constructorArgs = attributeData.ConstructorArguments
            .Select(arg => ExtractArgumentValue(arg))
            .ToArray();

        Attribute? attribute;

        if (constructorArgs.Length == 0)
        {
            attribute = Activator.CreateInstance(attributeType) as Attribute;
        }
        else
        {
            // Check if constructor expects params array
            var constructor = attributeType.GetConstructors()
                .FirstOrDefault(c => c.GetParameters().Length == constructorArgs.Length);

            if (constructor != null && constructor.GetParameters().Length == 1)
            {
                var param = constructor.GetParameters()[0];
                if (param.GetCustomAttribute(typeof(ParamArrayAttribute)) != null && constructorArgs[0] is object[] array)
                {
                    // Expand params array
                    attribute = Activator.CreateInstance(attributeType, array) as Attribute;
                }
                else
                {
                    attribute = Activator.CreateInstance(attributeType, constructorArgs) as Attribute;
                }
            }
            else
            {
                attribute = Activator.CreateInstance(attributeType, constructorArgs) as Attribute;
            }
        }

        if (attribute == null)
        {
            return null;
        }

        foreach (var namedArg in attributeData.NamedArguments ?? [])
        {
            if (namedArg.MemberInfo is PropertyInfo property)
            {
                property.SetValue(attribute, ExtractArgumentValue(namedArg.TypedValue));
            }
            else if (namedArg.MemberInfo is FieldInfo field)
            {
                field.SetValue(attribute, ExtractArgumentValue(namedArg.TypedValue));
            }
        }

        return attribute;
    }

    [RequiresUnreferencedCode("Runtime type property access for attribute argument extraction")]
    private static object? ExtractArgumentValue(CustomAttributeTypedArgument arg)
    {
        var value = arg.Value;

        // Array arguments arrive as ReadOnlyCollection<CustomAttributeTypedArgument>; each
        // element carries its own type, which matters for object[] (params) arguments.
        if (value is IReadOnlyList<CustomAttributeTypedArgument> elements)
        {
            var elementType = arg.ArgumentType.GetElementType() ?? typeof(object);
            var array = elementType == typeof(object)
                ? new object?[elements.Count]
                : CreateArgumentArray(elementType, elements.Count);
            for (var i = 0; i < elements.Count; i++)
            {
                array.SetValue(ExtractArgumentValue(elements[i]), i);
            }
            return array;
        }

        // Enum values are stored as their underlying integer; restore the declared enum type.
        if (value != null && arg.ArgumentType.IsEnum)
        {
            return Enum.ToObject(arg.ArgumentType, value);
        }

        return value;
    }

    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Attribute argument arrays have primitive, string, Type or enum elements, as the ECMA-335 attribute blob format requires; this fallback runs only on the netstandard2.0 build.")]
    private static Array CreateArgumentArray(Type elementType, int length) => Array.CreateInstance(elementType, length);
}
