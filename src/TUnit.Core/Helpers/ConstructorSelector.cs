using System.ComponentModel;
using TUnit.Inference;

namespace TUnit.Core.Helpers;

/// <summary>
/// Chooses the constructor a test class instance is built with when the class has several public constructors and
/// none is marked <c>[TestConstructor]</c>: the first, in declaration order, that the row's values fit. Generated
/// instance factories call <see cref="Fits"/> for each constructor in turn; reflection mode applies the same shared
/// rule (<c>ConstructorRowInference</c>), so both modes build every row with the same constructor (#7365).
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ConstructorSelector
{
    /// <summary>
    /// Whether <paramref name="args"/> fit a constructor with these closed parameter types: the value count suits
    /// the parameters (optional ones may be omitted, a trailing array or params collection collects loose trailing
    /// values) and each value converts to its parameter type. With <paramref name="exact"/>, only implicit and CLR
    /// assignment conversions count; otherwise every conversion the argument binder performs. Generated factories
    /// try every constructor exactly, then every constructor through the binder, as reflection mode selects.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static bool Fits(object?[] args, int requiredCount, bool collectsTrailingArguments, bool exact, params Type[] parameterTypes)
        => Fits(args, requiredCount, collectsTrailingArguments, exact, parameterTypes, null);

    /// <param name="inferredFromRow">
    /// Per parameter, whether its declared type mentions a class type parameter. Such a value must reach the closed
    /// parameter implicitly even in the binder pass, as the unification that inferred the class required, so the
    /// closed choice agrees with the constructor that inferred the types (#7883 review).
    /// </param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static bool Fits(object?[] args, int requiredCount, bool collectsTrailingArguments, bool exact, Type[] parameterTypes, bool[]? inferredFromRow)
    {
        var trailingElement = collectsTrailingArguments && parameterTypes.Length > 0
            ? GetTrailingElementType(parameterTypes[parameterTypes.Length - 1])
            : null;
        var constructor = new ConstructorRowInference.Constructor<Type>(parameterTypes, requiredCount,
            collectsTrailingArguments, isPublic: true, isTestConstructor: false, trailingElement);
        var row = new ConstructorRowInference.Value<Type>[args.Length];
        for (var i = 0; i < args.Length; i++)
        {
            var type = args[i] is { } value ? DescribeValue(value) : null;
            row[i] = new ConstructorRowInference.Value<Type>(type, type?.IsArray == true);
        }

        var model = ReflectionTypeModel.Instance;
        if (!exact && inferredFromRow is not null)
        {
            // By position: a value for a parameter whose declared type mentions a class type parameter must reach it
            // implicitly, as the unification that inferred the class required.
            for (var i = 0; i < args.Length && i < parameterTypes.Length && i < inferredFromRow.Length; i++)
            {
                if (inferredFromRow[i] && row[i].Type is { } valueType && !model.HasImplicitConversion(valueType, parameterTypes[i]))
                {
                    return false;
                }
            }
        }

        System.Func<Type, Type, bool> probe = exact ? model.HasImplicitConversion : model.MayConvertAtRunTime;
        ConstructorRowInference.Infer(model, constructor, row, [], typeof(object), probe, out var fits);
        return fits;
    }

    /// <summary>The type a row value binds as: a retained tuple's payload type, a Type value as Type.</summary>
    internal static Type DescribeValue(object value)
        => value is Type ? typeof(Type) : value is TupleArgument tuple ? tuple.TupleType : value.GetType();

    internal static bool IsVector(Type type)
        => type.IsArray && type.GetArrayRank() == 1 && type.Name.EndsWith("[]", StringComparison.Ordinal);

    /// <summary>
    /// The element type of a trailing array, or of a params collection an array of its element type is assignable to
    /// (IEnumerable&lt;T&gt;, IList&lt;T&gt;, IReadOnlyList&lt;T&gt;...). The argument binders pack loose values only into those;
    /// other collections (List&lt;T&gt;) take a whole value only.
    /// </summary>
    internal static Type? GetTrailingElementType(Type collectionType)
    {
        if (collectionType.IsArray)
        {
            return collectionType.GetElementType();
        }

        if (!collectionType.IsInterface || !collectionType.IsGenericType || collectionType.GetGenericArguments() is not [var element])
        {
            return null;
        }

        var definition = collectionType.GetGenericTypeDefinition();
        return definition == typeof(IEnumerable<>) || definition == typeof(ICollection<>) || definition == typeof(IList<>)
               || definition == typeof(IReadOnlyCollection<>) || definition == typeof(IReadOnlyList<>)
            ? element
            : null;
    }
}
