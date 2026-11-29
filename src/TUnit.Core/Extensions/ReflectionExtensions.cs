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

    /// <summary>
    /// Returns what <c>GetCustomAttributes(inherit: true)</c> returns for <paramref name="provider"/>, in the
    /// same order, keeping only attributes whose exact type satisfies <paramref name="include"/>. The types of
    /// the other attributes are read from metadata, so their constructors never run (#7671).
    /// </summary>
    /// <remarks>
    /// The runtime still applies <see cref="AttributeUsageAttribute"/> inheritance and multiplicity, because
    /// each included type is requested from it with <c>inherit: true</c>. Metadata only supplies the candidate
    /// types and their declaration order. An excluded type that derives from an included type is still
    /// constructed by the runtime when the included type is requested.
    /// </remarks>
    [UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "Base members only supply candidate attribute types; the runtime returns the inherited instances. A missing base member only loses the candidate types declared on it alone.")]
    internal static Attribute[] GetCustomAttributesWhere(this ICustomAttributeProvider provider, Func<Type, bool> include)
    {
        var declarations = new List<Type>();
        AddDeclaredAttributeTypes(declarations, provider);
        if (provider is MemberInfo member)
        {
            foreach (var inheritedMember in GetInheritedAttributeMembers(member))
            {
                AddDeclaredAttributeTypes(declarations, inheritedMember);
            }
        }

        List<Type>? includedTypes = null;
        Dictionary<Type, Queue<Attribute>>? instancesByType = null;
        HashSet<Type>? excludedTypes = null;
        foreach (var type in declarations)
        {
            if (instancesByType?.ContainsKey(type) == true || excludedTypes?.Contains(type) == true)
            {
                continue;
            }

            if (!include(type))
            {
                (excludedTypes ??= []).Add(type);
                continue;
            }

            var instances = new Queue<Attribute>();
            foreach (var attribute in GetCustomAttributesOfType(provider, type))
            {
                // A request for a type also returns its subclasses, which are their own candidates.
                if (attribute.GetType() == type)
                {
                    instances.Enqueue(attribute);
                }
            }

            (instancesByType ??= []).Add(type, instances);
            (includedTypes ??= []).Add(type);
        }

        if (instancesByType is null)
        {
            return [];
        }

        // The runtime returns declared attributes first, then each base level's, in declaration order.
        // Replaying the declarations restores the interleaving of different types. Declarations the runtime
        // dropped (not inherited, or hidden by a single-use attribute lower down) find their queue empty.
        var result = new List<Attribute>();
        foreach (var type in declarations)
        {
            if (instancesByType.TryGetValue(type, out var instances) && instances.Count > 0)
            {
                result.Add(instances.Dequeue());
            }
        }

        foreach (var type in includedTypes!)
        {
            result.AddRange(instancesByType[type]);
        }

        return result.ToArray();
    }

    private static void AddDeclaredAttributeTypes(List<Type> types, ICustomAttributeProvider provider)
    {
        var data = provider switch
        {
            MemberInfo memberInfo => CustomAttributeData.GetCustomAttributes(memberInfo),
            Assembly assembly => CustomAttributeData.GetCustomAttributes(assembly),
            ParameterInfo parameterInfo => CustomAttributeData.GetCustomAttributes(parameterInfo),
            Module module => CustomAttributeData.GetCustomAttributes(module),
            _ => []
        };

        foreach (var attributeData in data)
        {
            types.Add(attributeData.AttributeType);
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "The .NET Framework fallback only constructs attributes already applied in metadata")]
    private static IEnumerable<Attribute> GetCustomAttributesOfType(ICustomAttributeProvider provider, Type attributeType)
    {
#if NETSTANDARD
        return GetAttributesViaCustomAttributeData(provider, attributeType, inherit: true);
#else
        return provider.GetCustomAttributes(attributeType, inherit: true).Cast<Attribute>();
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
#if NET
                    // Native AOT has no metadata tokens.
                    if (candidateDefinition.HasSameMetadataDefinitionAs(definition))
#else
                    if (candidateDefinition.Module == definition.Module && candidateDefinition.MetadataToken == definition.MetadataToken)
#endif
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
