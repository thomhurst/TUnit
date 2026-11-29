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
        ConstructorRowInference.Infer(model, constructor, row, [], typeof(object),
            exact ? model.HasImplicitConversion : model.MayConvertAtRunTime, out var fits);
        return fits;
    }

    /// <summary>The type a row value binds as: a retained tuple's payload type, a Type value as Type.</summary>
    internal static Type DescribeValue(object value)
        => value is Type ? typeof(Type) : value is TupleArgument tuple ? tuple.TupleType : value.GetType();

    internal static bool IsVector(Type type)
        => type.IsArray && type.GetArrayRank() == 1 && type.Name.EndsWith("[]", StringComparison.Ordinal);

    /// <summary>The element type of a trailing array or single-argument params collection (IEnumerable&lt;T&gt;, List&lt;T&gt;...).</summary>
    internal static Type? GetTrailingElementType(Type collectionType)
        => collectionType.IsArray ? collectionType.GetElementType()
            : collectionType.IsGenericType && collectionType.GetGenericArguments() is [var element] ? element
            : null;

    /// <summary>The failure for a class row that fits none of the class's public constructors.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static string NoFittingConstructorMessage(Type type, object?[] args)
    {
        var values = new string[args.Length];
        for (var i = 0; i < args.Length; i++)
        {
            values[i] = args[i]?.GetType().Name ?? "null";
        }

        return $"The class data row ({string.Join(", ", values)}) fits no public constructor of {type.Name}. "
               + "Mark the intended constructor with [TestConstructor] or change the row to match one.";
    }
}
