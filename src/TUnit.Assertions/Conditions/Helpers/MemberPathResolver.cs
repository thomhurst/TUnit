using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;

namespace TUnit.Assertions.Conditions.Helpers;

/// <summary>
/// Resolves a member selector expression to the dotted member path used by structural
/// equivalency comparison, for example <c>x => x.Order.Customer.CreatedAt</c> to
/// "Order.Customer.CreatedAt".
/// </summary>
internal static class MemberPathResolver
{
    /// <summary>
    /// Resolves the dotted path of the property and field chain that the selector reads.
    /// Conversions the compiler inserts around the chain (boxing a value type, lifting to a
    /// nullable) are unwrapped, so they never reach the path.
    /// </summary>
    /// <param name="selector">The member selector, rooted at its own lambda parameter.</param>
    /// <param name="paramName">The name of the caller's parameter, for the thrown exception.</param>
    /// <exception cref="ArgumentException">
    /// The selector is not a chain of property or field accesses rooted at its parameter, or the
    /// member it reads is not one the comparison reads under that path.
    /// </exception>
    [RequiresUnreferencedCode("Reads interface maps to validate a member selected through an interface cast.")]
    public static string Resolve<TValue, TMember>(Expression<Func<TValue, TMember>> selector, string paramName)
    {
        if (selector == null)
        {
            throw new ArgumentNullException(paramName);
        }

        var parts = new List<string>();
        string? rejection = null;

        // The outermost conversion, if any, is the one the compiler inserted to reach TMember.
        // A user-defined one is unwrapped here as well: it converts the value the selector has
        // already read, so it does not change which member was read.
        var body = UnwrapResultConversion(selector.Body);

        while (true)
        {
            // x => x.Numbers.Length on an array compiles to an ArrayLength node, not a member
            // read of Array.Length. The comparison reads a member named "Length" when the other
            // side is not an array - the same way it reads a list's Count - so the hop is the
            // path the string overload spells, and arrays are collections, which are accepted.
            if (body is UnaryExpression { NodeType: ExpressionType.ArrayLength } arrayLength)
            {
                // The casts in front of the array are unwrapped like any other, so the receiver
                // is validated the way GetRejection validates the receiver of a member read.
                rejection = GetArrayLengthRejection(selector, arrayLength.Operand) ?? rejection;
                parts.Insert(0, "Length");
                body = UnwrapChainConversion(arrayLength.Operand);
                continue;
            }

            if (body is not MemberExpression memberExpression)
            {
                break;
            }

            if (IsNullableMember(memberExpression.Member))
            {
                // The comparison never sees Nullable<T> itself: a boxed one arrives as a plain T,
                // which it treats as a value and does not descend into. So no path it tests can
                // end in ".Value", and accepting one would silently ignore nothing. Reading
                // through .Value selects the member the nullable is held in, which is the path
                // the comparison does test, so take it as a transparent hop. HasValue is a
                // different question about that member, not a member of the compared graph, and
                // no path corresponds to it.
                if (memberExpression.Member.Name == "HasValue")
                {
                    throw new ArgumentException(
                        $"The member selector '{selector}' reads Nullable<T>.HasValue, which is not a member " +
                        "that equivalency comparison can exclude. Select the nullable member itself, " +
                        "for example x => x.Order.DeletedAt.",
                        paramName);
                }

                body = UnwrapChainConversion(memberExpression.Expression);
                continue;
            }

            // Null for a static member: the loop ends and the parameter check below rejects it.
            var source = UnwrapChainConversion(memberExpression.Expression);

            // Not thrown yet: until the chain is known to start at the parameter, the advice could
            // recommend a method call or a captured variable. The loop walks towards the parameter,
            // so the reason that is kept is the one closest to it, whose receiver is a member the
            // comparison does test.
            if (source is not null)
            {
                rejection = GetRejection(selector, memberExpression) ?? rejection;
            }

            parts.Insert(0, memberExpression.Member.Name);
            body = source;
        }

        // The chain has to start at the lambda's parameter. Anything else - a captured variable,
        // a method call, an indexer, a literal - is not a path the comparison could walk.
        if (parts.Count == 0 || body is not ParameterExpression)
        {
            throw new ArgumentException(
                $"The member selector '{selector}' is not a chain of property or field accesses. " +
                "Only member access is supported, for example x => x.Order.Customer.CreatedAt. " +
                "Pass the path to IgnoringMember(string) when it cannot be written that way.",
                paramName);
        }

        if (rejection is not null)
        {
            throw new ArgumentException(rejection, paramName);
        }

        return string.Join(".", parts);
    }

    /// <summary>
    /// Why the comparison does not read the member under its name, or null when it does or when the
    /// static types cannot tell. The path is only a name, so accepting a selector for any other
    /// member would exclude nothing, or exclude a different member that shares the name.
    /// </summary>
    [RequiresUnreferencedCode("Reads the members and interface maps of the type the member is read from.")]
    private static string? GetRejection(LambdaExpression selector, MemberExpression memberExpression)
    {
        var receiver = memberExpression.Expression!;
        var member = memberExpression.Member;
        var prefix = $"The member selector '{selector}' reads '{member.Name}'";

        // Members of a collection are not rejected: two collections are walked by index, but a
        // collection compared with an object that is not one is compared by its members, and which
        // of the two happens depends on the expected value.
        if (IsComparedAsSingleValue(receiver))
        {
            return $"{prefix} from '{receiver}', which equivalency comparison compares as a single value, " +
                   $"so no member path exists beneath it. Select '{receiver}' itself to ignore it.";
        }

        var isInterfaceMember = member.DeclaringType is { IsInterface: true };

        // An interface member is judged by the public member that implements it instead.
        if (!isInterfaceMember && !IsReadByComparison(member))
        {
            return $"{prefix}, which is not a public field or a property with a public getter. Equivalency " +
                   "comparison only reads public members, so there is nothing to exclude.";
        }

        // With only interfaces to go by, the class that decides which member is read is unknown.
        if (GetMostDerivedClass(receiver) is not { } type)
        {
            return null;
        }

        var comparedMember = GetComparedMember(type, member.Name);

        if (!isInterfaceMember)
        {
            if (comparedMember is null || !IsSameMember(comparedMember, member))
            {
                return $"{prefix} as declared by '{member.DeclaringType?.Name}', but '{type.Name}' hides that member and " +
                       "equivalency comparison only reads the most derived one. Select the member without the cast to " +
                       "ignore that one.";
            }

            // Partial equivalency resolves a name property-first (ReflectionHelper.GetMemberInfo),
            // so for a field that hides an inherited property it reads the property, while the
            // full walk reads the field. The path is only a name: the exclusion would also
            // suppress a difference in the property the selector never read.
            if (ReadsAnInheritedPropertyInstead(type, member))
            {
                return $"{prefix}, a field, but '{type.Name}' also inherits a property of that name, and part of " +
                       "the comparison reads that property for the name. The path is only a name, so the exclusion " +
                       "would also suppress the property the selector never read. Rename one of the two, or pass " +
                       "the path to IgnoringMember(string) to exclude the name knowingly.";
            }

            // A member hidden with a different type stays listed beside the one that hides it, and
            // the comparison skips every listed member whose path is excluded - including the
            // hidden declaration the selector never read.
            return HasHiddenNamesake(type, member) ? HiddenNamesakeRejection(prefix, type) : null;
        }

        // A type that does not implement the interface itself leaves it to a derived type.
        if (member is not PropertyInfo property || !property.DeclaringType!.IsAssignableFrom(type))
        {
            return null;
        }

        // A member read through a cast to an interface binds to the interface member. When the type
        // implements it with the public member the comparison reads, the cast is transparent. When it
        // implements it explicitly, the comparison never visits it - and if an unrelated public member
        // shares the name, the path would silently exclude that one instead.
        if (comparedMember is not null && IsImplementedBy(type, property, comparedMember))
        {
            return HasHiddenNamesake(type, comparedMember) ? HiddenNamesakeRejection(prefix, type) : null;
        }

        return $"{prefix} through an interface that '{type.Name}' implements explicitly, or with a member that is " +
               "hidden. Equivalency comparison only reads the public members of the type itself, so no path " +
               "corresponds to that implementation. Select the public member directly, or pass the path to " +
               "IgnoringMember(string).";
    }

    /// <summary>
    /// Why the comparison has no "Length" path beneath the array the selector reads the length of,
    /// or null when it may. ((int[])(object)x.Name).Length casts a string to an array: the
    /// comparison compares the string whole, so no path beneath it is ever tested.
    /// </summary>
    private static string? GetArrayLengthRejection(LambdaExpression selector, Expression array)
    {
        var prefix = $"The member selector '{selector}' reads the length of '{array}'";

        if (IsComparedAsSingleValue(array))
        {
            return $"{prefix}, which equivalency comparison compares as a single value, so no member path " +
                   $"exists beneath it. Select '{UnwrapChainConversion(array)}' itself to ignore it.";
        }

        // Every type the value is seen as on the way must be one the array can be; otherwise the
        // cast describes a value the comparison never meets as an array.
        if (GetStaticTypes(array).FirstOrDefault(type => !CanBeArrayOf(type, array.Type)) is { } nonArray)
        {
            return $"{prefix}, but the value is a '{nonArray.Name}', which is never an array of " +
                   $"'{array.Type.GetElementType()!.Name}', so equivalency comparison has no length to read beneath " +
                   $"it. Select '{UnwrapChainConversion(array)}' itself to ignore it.";
        }

        return null;
    }

    /// <summary>
    /// Whether a value seen as <paramref name="type"/> can be an array of <paramref name="arrayType"/>
    /// at runtime. Arrays of references are covariant: ((object[])x.Strings).Length reads the length
    /// of a string[], and an IList&lt;string&gt; can be that same string[].
    /// </summary>
    private static bool CanBeArrayOf(Type type, Type arrayType)
    {
        if (type.IsAssignableFrom(arrayType) || arrayType.IsAssignableFrom(type))
        {
            return true;
        }

        var element = arrayType.GetElementType()!;

        if (type.IsArray)
        {
            return type.GetArrayRank() == arrayType.GetArrayRank()
                   && CanBeSameReference(type.GetElementType()!, element);
        }

        return type is { IsInterface: true, IsGenericType: true }
               && IsGenericArrayInterface(type.GetGenericTypeDefinition())
               && CanBeSameReference(type.GetGenericArguments()[0], element);
    }

    /// <summary>
    /// Whether one object can be both a <paramref name="first"/> and a <paramref name="second"/>, as
    /// the elements of one covariant array can. A class that is not sealed may have a subclass that
    /// implements any interface.
    /// </summary>
    private static bool CanBeSameReference(Type first, Type second)
        => !first.IsValueType
           && !second.IsValueType
           && (first.IsAssignableFrom(second)
               || second.IsAssignableFrom(first)
               || (first.IsInterface && !second.IsSealed)
               || (second.IsInterface && !first.IsSealed));

    private static bool IsGenericArrayInterface(Type definition)
        => definition == typeof(IEnumerable<>)
           || definition == typeof(ICollection<>)
           || definition == typeof(IList<>)
           || definition == typeof(IReadOnlyCollection<>)
           || definition == typeof(IReadOnlyList<>);

    private static string HiddenNamesakeRejection(string prefix, Type type)
        => $"{prefix}, but '{type.Name}' also exposes a hidden member of that name declared with a different " +
           "type, and equivalency comparison compares both under the same path. The path is only a name, so the " +
           "exclusion would also suppress the hidden member the selector never read. Rename one of the two, or " +
           "pass the path to IgnoringMember(string) to exclude the name knowingly.";

    /// <summary>
    /// Whether the comparison compares the value whole, as it does primitive and well-known types.
    /// </summary>
    private static bool IsComparedAsSingleValue(Expression receiver)
        => GetStaticTypes(receiver).Any(TypeHelper.IsPrimitiveOrWellKnownType);

    /// <summary>
    /// Whether the member passes the filter of <see cref="ReflectionHelper.GetMembersToCompare"/>.
    /// </summary>
    private static bool IsReadByComparison(MemberInfo member) => member switch
    {
        PropertyInfo property => property.GetMethod is { IsPublic: true },
        FieldInfo field => field.IsPublic,
        _ => false
    };

    // The conversions inside the chain leave the object unchanged, so every type it is seen as on the
    // way describes the value the comparison meets: ((string)x.Boxed).Length reads a member of a string.
    private static IEnumerable<Type> GetStaticTypes(Expression receiver)
    {
        yield return receiver.Type;

        while (IsTransparentConversion(receiver))
        {
            receiver = ((UnaryExpression) receiver).Operand;
            yield return receiver.Type;
        }
    }

    /// <summary>
    /// The most derived class or struct the receiver is known to be. The comparison walks the runtime
    /// type, and a downcast says more about that than the declared type of the member it is applied to.
    /// </summary>
    private static Type? GetMostDerivedClass(Expression receiver)
    {
        Type? mostDerived = null;

        foreach (var type in GetStaticTypes(receiver))
        {
            if (!type.IsInterface && (mostDerived is null || mostDerived.IsAssignableFrom(type)))
            {
                mostDerived = type;
            }
        }

        return mostDerived;
    }

    /// <summary>
    /// The member the comparison reads for the name: the most derived declaration when one hides another.
    /// </summary>
    [RequiresUnreferencedCode("Reads the members of the type the member is read from.")]
    private static MemberInfo? GetComparedMember(Type type, string name)
    {
        MemberInfo? compared = null;

        foreach (var member in ReflectionHelper.GetMembersToCompare(type))
        {
            if (member.Name == name
                && (compared is null || member.DeclaringType!.IsSubclassOf(compared.DeclaringType!)))
            {
                compared = member;
            }
        }

        return compared;
    }

    /// <summary>
    /// Whether the by-name lookup that partial equivalency uses resolves the selected member's name
    /// to a different declaration than the selected one.
    /// </summary>
    [RequiresUnreferencedCode("Reads the members of the type the member is read from.")]
    private static bool ReadsAnInheritedPropertyInstead(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicFields)]
        Type type,
        MemberInfo selected)
    {
        MemberInfo? byName;

        try
        {
            byName = ReflectionHelper.GetMemberInfo(type, selected.Name);
        }
        catch (AmbiguousMatchException)
        {
            // Several properties share the name: a member hidden with a different type, or an
            // override with a more specific type. The exclusion check runs before this lookup, so
            // the comparison does not throw for an excluded path; HasHiddenNamesake tells the two apart.
            return false;
        }

        return byName is not null && !IsSameMember(byName, selected);
    }

    /// <summary>
    /// Whether the members the comparison lists for the type include another declaration of the
    /// selected member's name that is not the selected member or one it overrides or is overridden by.
    /// </summary>
    [RequiresUnreferencedCode("Reads the members of the type the member is read from.")]
    private static bool HasHiddenNamesake(Type type, MemberInfo selected)
    {
        foreach (var member in ReflectionHelper.GetMembersToCompare(type))
        {
            if (member.Name == selected.Name
                && !IsSameMember(member, selected)
                && !IsSameMember(selected, member))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether reading either member gives the same value: they are one declaration, or the compared
    /// one overrides the selected one.
    /// </summary>
    [RequiresUnreferencedCode("Reads the base declarations of an overridden property.")]
    private static bool IsSameMember(MemberInfo compared, MemberInfo selected)
        => (compared, selected) switch
        {
            (FieldInfo, FieldInfo) => IsSameDeclaration(compared, selected),
            (PropertyInfo { GetMethod: { } comparedGetter }, PropertyInfo { GetMethod: { } selectedGetter })
                => IsSameOrOverride(comparedGetter, selectedGetter),
            _ => false
        };

    [RequiresUnreferencedCode("Reads the base declarations of an overridden property.")]
    private static bool IsSameOrOverride(MethodInfo compared, MethodInfo selected)
    {
        var selectedRoot = selected.GetBaseDefinition();
        MethodInfo? current = compared;

        while (current is not null)
        {
            var root = current.GetBaseDefinition();
            if (IsSameDeclaration(root, selectedRoot))
            {
                return true;
            }

            // An override with a more specific return type is a new slot to reflection, marked with
            // this attribute, so its base definition stops there. Continue from what it overrides.
            current = root.GetCustomAttributesData().Any(static attribute => attribute.AttributeType.FullName
                    == "System.Runtime.CompilerServices.PreserveBaseOverridesAttribute")
                ? FindDeclaredMethod(root.DeclaringType?.BaseType, root.Name)
                : null;
        }

        return false;
    }

    [RequiresUnreferencedCode("Reads the methods of the base types.")]
    private static MethodInfo? FindDeclaredMethod(Type? type, string name)
    {
        for (; type is not null; type = type.BaseType)
        {
            var method = type.GetMethod(
                name,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly,
                binder: null,
                Type.EmptyTypes,
                modifiers: null);

            if (method is not null)
            {
                return method;
            }
        }

        return null;
    }

    // Not Equals: reflection distinguishes the same member seen through a base and a derived type.
    private static bool IsSameDeclaration(MemberInfo left, MemberInfo right)
        => left.DeclaringType == right.DeclaringType
#if NET
           && left.HasSameMetadataDefinitionAs(right);
#else
           && left.MetadataToken == right.MetadataToken
           && left.Module == right.Module;
#endif

    /// <summary>
    /// Whether the type implements the interface property with the member the comparison reads.
    /// </summary>
    [RequiresUnreferencedCode("Reads the interface maps of the type.")]
    private static bool IsImplementedBy(Type type, PropertyInfo interfaceProperty, MemberInfo comparedMember)
    {
        if (comparedMember is not PropertyInfo { GetMethod: { } comparedGetter })
        {
            return false;
        }

        var requested = interfaceProperty.DeclaringType!;

        if (TryGetImplementation(type, requested, interfaceProperty.Name, out var implementation))
        {
            return implementation is not null && IsSameOrOverride(comparedGetter, implementation);
        }

        // A type that implements IContent<string> converts to IContent<object> through variance without
        // declaring it, and a runtime may have a map for the declared interface only. When several
        // qualify, which one the cast binds to is not known here, so all of them have to agree.
        foreach (var declared in type.GetInterfaces())
        {
            if (declared != requested
                && declared.IsGenericType
                && requested.IsGenericType
                && declared.GetGenericTypeDefinition() == requested.GetGenericTypeDefinition()
                && requested.IsAssignableFrom(declared)
                && TryGetImplementation(type, declared, interfaceProperty.Name, out implementation)
                && (implementation is null || !IsSameOrOverride(comparedGetter, implementation)))
            {
                return false;
            }
        }

        // Without any map nothing is known about the implementation, but the comparison does read a
        // public member of this name, so accept it rather than reject a selector that may be valid.
        return true;
    }

    /// <summary>
    /// Finds the method that implements the getter of the interface property. Returns false when the
    /// runtime cannot produce the interface map, as for the generic collection interfaces of an array.
    /// </summary>
    [RequiresUnreferencedCode("Reads the interface map of the type.")]
    private static bool TryGetImplementation(Type type, Type interfaceType, string propertyName, out MethodInfo? implementation)
    {
        implementation = null;

        InterfaceMapping map;
        try
        {
            map = type.GetInterfaceMap(interfaceType);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return false;
        }

        var getter = interfaceType.GetProperty(
            propertyName,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetMethod;

        for (var i = 0; getter is not null && i < map.InterfaceMethods.Length; i++)
        {
            if (IsSameDeclaration(map.InterfaceMethods[i], getter))
            {
                implementation = map.TargetMethods[i];
                break;
            }
        }

        return true;
    }

    private static bool IsNullableMember(MemberInfo member)
    {
        var declaringType = member.DeclaringType;

        return declaringType is { IsGenericType: true }
               && declaringType.GetGenericTypeDefinition() == typeof(Nullable<>);
    }

    private static Expression? UnwrapResultConversion(Expression? expression)
    {
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs } conversion)
        {
            expression = conversion.Operand;
        }

        return expression;
    }

    // Inside the chain only a conversion of the reference itself is transparent: a cast to a base
    // type or an interface, written as a cast or with "as", or an unboxing, all of which leave the
    // object the next member is read from unchanged. A user-defined conversion (Method is not null)
    // produces a different object, so the members read through it belong to that object and not to anything the comparison
    // walks from the asserted value. Leaving it in place makes the parameter check below reject
    // the selector instead of returning a path against the wrong object.
    private static Expression? UnwrapChainConversion(Expression? expression)
    {
        while (IsTransparentConversion(expression))
        {
            expression = ((UnaryExpression) expression).Operand;
        }

        return expression;
    }

    private static bool IsTransparentConversion([NotNullWhen(true)] Expression? expression)
        => expression is UnaryExpression
        {
            NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs,
            Method: null
        };
}
