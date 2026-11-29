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
    /// the parameters (optional ones may be omitted, a trailing array collects loose trailing values) and each value
    /// may convert to its parameter type through the argument binder.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static bool Fits(object?[] args, int requiredCount, bool collectsTrailingArguments, params Type[] parameterTypes)
    {
        var constructor = new ConstructorRowInference.Constructor<Type>(parameterTypes, requiredCount,
            collectsTrailingArguments, isPublic: true, isTestConstructor: false);
        var row = new ConstructorRowInference.Value<Type>[args.Length];
        for (var i = 0; i < args.Length; i++)
        {
            var type = args[i]?.GetType();
            row[i] = new ConstructorRowInference.Value<Type>(type, type?.IsArray == true);
        }

        ConstructorRowInference.Infer(ReflectionTypeModel.Instance, constructor, row, [], typeof(object),
            ReflectionTypeModel.Instance.MayConvertAtRunTime, out var fits);
        return fits;
    }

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
