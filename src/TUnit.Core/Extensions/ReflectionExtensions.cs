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
    /// included types are requested from it with <c>inherit: true</c>. Metadata only supplies the candidate
    /// types and their declaration order. Each attribute is constructed once, whatever the declaration order: a
    /// request for a type also returns its subclasses, so only included types with no included base type are
    /// requested, and included subclasses take their instances from that request. An excluded type that derives from an
    /// included type is still constructed by the runtime when the included type is requested, then dropped.
    /// On <c>netstandard2.0</c> the metadata fallback walks the declarations itself and constructs only
    /// included types.
    /// </remarks>
    [UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "Base members only supply candidate attribute types; the runtime returns the inherited instances. A missing base member only loses the candidate types declared on it alone.")]
    internal static Attribute[] GetCustomAttributesWhere(this ICustomAttributeProvider provider, Func<Type, bool> include)
    {
#if NETSTANDARD
        // The fallback constructs each declaration in place, so a skipped (throwing) declaration cannot
        // shift a later instance of the same type into its position.
        return GetAttributesViaCustomAttributeData(provider, include, inherit: true);
#else
        var declarations = new List<Type>();
        AddDeclaredAttributeTypes(declarations, provider);
        if (provider is MemberInfo member)
        {
            foreach (var inheritedMember in GetInheritedAttributeMembers(member))
            {
                AddDeclaredAttributeTypes(declarations, inheritedMember);
            }
        }

        // Decide inclusion from metadata first, so the request order below does not depend on declaration order.
        List<Type>? includedTypes = null;
        Dictionary<Type, Queue<Attribute>>? instancesByType = null;
        HashSet<Type>? excludedTypes = null;
        foreach (var type in declarations)
        {
            if (instancesByType?.ContainsKey(type) == true || excludedTypes?.Contains(type) == true)
            {
                continue;
            }

            if (include(type))
            {
                (instancesByType ??= []).Add(type, new Queue<Attribute>());
                (includedTypes ??= []).Add(type);
            }
            else
            {
                (excludedTypes ??= []).Add(type);
            }
        }

        if (instancesByType is null || includedTypes is null)
        {
            return [];
        }

        // A request for a type also returns its subclasses, so request only the included types with no included
        // base type. Every included subclass then comes back with its base request and is never requested (or
        // constructed) again. The runtime applies each concrete type's own usage rules, so these are exactly the
        // instances a request for the subclass would return. No instance can match two requests: single
        // inheritance would put both requested types on one chain, and only the broader one is requested.
        var requestTypes = new List<Type>(includedTypes.Count);
        foreach (var type in includedTypes)
        {
            if (!HasIncludedBaseType(type, instancesByType))
            {
                requestTypes.Add(type);
            }
        }

        foreach (var type in requestTypes)
        {
            foreach (var attribute in provider.GetCustomAttributes(type, inherit: true).Cast<Attribute>())
            {
                var attributeType = attribute.GetType();
                if (!instancesByType.TryGetValue(attributeType, out var instances))
                {
                    // A subclass with no declaration seen in metadata (for example, one declared on a base member
                    // that could not be resolved).
                    if (excludedTypes?.Contains(attributeType) == true)
                    {
                        continue;
                    }

                    if (!include(attributeType))
                    {
                        (excludedTypes ??= []).Add(attributeType);
                        continue;
                    }

                    instances = new Queue<Attribute>();
                    instancesByType.Add(attributeType, instances);
                    includedTypes.Add(attributeType);
                }

                instances.Enqueue(attribute);
            }
        }

        // The runtime returns declared attributes first, then each base level's, in declaration order.
        // Replaying the declarations restores the interleaving of different types. Declarations the runtime
        // dropped (not inherited, or hidden by a single-use attribute lower down) always follow the kept
        // declarations of their type, so they find their queue empty.
        var result = new List<Attribute>();
        foreach (var type in declarations)
        {
            if (instancesByType.TryGetValue(type, out var instances) && instances.Count > 0)
            {
                result.Add(instances.Dequeue());
            }
        }

        foreach (var type in includedTypes)
        {
            result.AddRange(instancesByType[type]);
        }

        return result.ToArray();
#endif
    }

#if !NETSTANDARD
    private static bool HasIncludedBaseType(Type type, Dictionary<Type, Queue<Attribute>> includedTypes)
    {
        for (var baseType = type.BaseType; baseType is not null; baseType = baseType.BaseType)
        {
            if (includedTypes.ContainsKey(baseType))
            {
                return true;
            }
        }

        return false;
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
#endif

    [RequiresUnreferencedCode("Attribute instantiation uses reflection for .NET Framework compatibility")]
    private static Attribute[] GetAttributesViaCustomAttributeData(ICustomAttributeProvider provider, Type attributeType, bool inherit)
    {
        return GetAttributesViaCustomAttributeData(provider,
            attributeType == typeof(Attribute)
                ? static _ => true
                : inherit
                    ? type => type.IsAssignableTo(attributeType)
                    : type => type == attributeType,
            inherit);
    }

    /// <summary>
    /// The metadata fallback for <c>netstandard2.0</c>: constructs the declarations whose exact type satisfies
    /// <paramref name="include"/>, in the order of <c>GetCustomAttributes(inherit)</c>, skipping any whose
    /// constructor throws. Other declarations are never constructed.
    /// </summary>
    [RequiresUnreferencedCode("Attribute instantiation uses reflection for .NET Framework compatibility")]
    private static Attribute[] GetAttributesViaCustomAttributeData(ICustomAttributeProvider provider, Func<Type, bool> include, bool inherit)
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

        var filteredList = customAttributeDataList.Where(x => include(x.AttributeType));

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
                    if (!include(concreteType))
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

        // Invoke the constructor recorded in metadata. Resolving it again from the argument values (as
        // Activator.CreateInstance does) can pick a different overload, such as (string) for a value
        // declared through an (object) parameter. A params argument is already a single array argument.
        var attribute = attributeData.Constructor.Invoke(constructorArgs) as Attribute;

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
