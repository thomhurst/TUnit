using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace TUnit.Core.Helpers;

/// <summary>
/// Helper methods for working with tuple types at runtime
/// </summary>
public static class TupleHelper
{

    // Process-lifetime cache: one entry per distinct parameter/source type pair.
    private static readonly ConcurrentDictionary<(Type Parameter, Type Row), bool> OpenTupleMatches = new();

    // Open tuple types cannot use IsInstanceOfType. Match their complete shape so a nested
    // row with separate columns is not mistaken for the first tuple argument.
    internal static bool MatchesOpenTuple(Type parameter, Type row) =>
        OpenTupleMatches.GetOrAdd((parameter, row), static pair => MatchesType(pair.Parameter, pair.Row, new Dictionary<Type, Type>()));

    private static bool MatchesType(Type parameter, Type row, Dictionary<Type, Type> bindings)
    {
        if (parameter.IsGenericParameter)
        {
            if (bindings.TryGetValue(parameter, out var bound)) return bound == row;
            bindings.Add(parameter, row);
            return true;
        }

        if (!parameter.ContainsGenericParameters)
        {
            // Tuple type arguments are invariant. Element assignability alone does not make
            // the constructed outer tuple assignable. Mirrors generator MatchesOpenRowType.
            return parameter == row;
        }

        if (parameter.IsArray)
        {
            return row.IsArray && parameter.GetArrayRank() == row.GetArrayRank()
                && MatchesType(parameter.GetElementType()!, row.GetElementType()!, bindings);
        }

        if (!parameter.IsGenericType || !row.IsGenericType
            || parameter.GetGenericTypeDefinition() != row.GetGenericTypeDefinition())
        {
            return false;
        }

        var parameters = parameter.GetGenericArguments();
        var arguments = row.GetGenericArguments();
        for (var i = 0; i < parameters.Length; i++)
        {
            if (!MatchesType(parameters[i], arguments[i], bindings)) return false;
        }

        return true;
    }

#if NET
    /// <summary>
    /// Checks if a type is a tuple type (ValueTuple or Tuple)
    /// </summary>
    public static bool IsTupleType(ITuple tuple)
    {
        return true;
    }
#endif

    /// <summary>
    /// Checks if a type is a tuple type (ValueTuple or Tuple)
    /// </summary>
    public static bool IsTupleType(object? obj)
    {
#if NET
        return obj is ITuple;
#else
        return obj != null && IsTupleType(obj.GetType());
#endif
    }

    /// <summary>
    /// Checks if a type is a tuple type (ValueTuple or Tuple)
    /// </summary>
    public static bool IsTupleType(Type? type)
    {
        if (type == null)
        {
            return false;
        }

#if NET
        return type.IsAssignableTo(typeof(ITuple));
#else
        return type.IsGenericType && (
            type.FullName?.StartsWith("System.ValueTuple`", StringComparison.Ordinal) == true ||
            type.FullName?.StartsWith("System.Tuple`", StringComparison.Ordinal) == true
        );
#endif
    }

#if NET
    /// <summary>
    /// Unwraps a tuple into an array of its elements
    /// </summary>
    public static object?[] UnwrapTuple(ITuple? value)
    {
        if (value == null)
        {
            return [null];
        }

        var elements = new object?[value.Length];

        for (var i = 0; i < value.Length; i++)
        {
            elements[i] = value[i];
        }

        return elements;
    }
#endif

    private static readonly ConcurrentDictionary<Type, MemberInfo[]> TupleMembers = new();

    [RequiresUnreferencedCode("Tuple fallback reads tuple fields and properties through reflection.")]
    private static void AppendTupleElements(object value, List<object?> elements)
    {
        var members = TupleMembers.GetOrAdd(value.GetType(), static type =>
        {
            var count = type.GetGenericArguments().Length;
            var isValueTuple = type.FullName!.StartsWith("System.ValueTuple`", StringComparison.Ordinal);
            var result = new MemberInfo[count];
            for (var i = 0; i < count; i++)
            {
                var name = i == 7 ? "Rest" : $"Item{i + 1}";
                result[i] = isValueTuple
                    ? type.GetField(name)!
                    : (MemberInfo)type.GetProperty(name)!;
            }

            return result;
        });

        for (var i = 0; i < members.Length; i++)
        {
            var element = members[i] is FieldInfo field
                ? field.GetValue(value)
                : ((PropertyInfo)members[i]).GetValue(value);
            if (i == 7)
            {
                // Flatten only the storage Rest; a tuple in an Item slot is one element.
                AppendTupleElements(element!, elements);
            }
            else
            {
                elements.Add(element);
            }
        }
    }

    /// <summary>
    /// Unwraps a tuple into an array of its elements
    /// </summary>
    public static object?[] UnwrapTuple(object? value)
    {
#if NET
        return UnwrapTuple(value as ITuple);
#else
        return UnwrapTupleUsingReflection(value);
#endif
    }

    // Kept callable in modern builds so tests exercise the netstandard2.0 fallback directly.
    [RequiresUnreferencedCode("Tuple fallback reads tuple fields and properties through reflection.")]
    internal static object?[] UnwrapTupleUsingReflection(object? value)
    {
        if (value == null)
        {
            return [null];
        }

        var type = value.GetType();
        if (!IsTupleType(type))
        {
            // Not a tuple, return as single-element array
            return [value];
        }

        // Even in source generation mode, we use reflection as a fallback
        // The AOT analyzer will warn about incompatibility at compile time
        var elements = new List<object?>();

        AppendTupleElements(value, elements);

        return elements.ToArray();
    }

    /// <summary>
    /// Checks if a value should be unwrapped as a tuple for method arguments
    /// </summary>
    public static bool ShouldUnwrapForMethodArguments(object? value, int expectedParameterCount)
    {
        if (value == null || expectedParameterCount <= 0)
        {
            return false;
        }

        var type = value.GetType();
        if (!IsTupleType(type))
        {
            return false;
        }

        // Only unwrap if we have multiple parameters expected
        // and the value is a single tuple (not already an array)
        return expectedParameterCount > 1 && !type.IsArray;
    }

    /// <summary>
    /// Checks if a type is an array of tuples
    /// </summary>
    public static bool IsTupleArrayType(Type type)
    {
        if (type == null || !type.IsArray)
        {
            return false;
        }

        var elementType = type.GetElementType();
        return elementType != null && IsTupleType(elementType);
    }

    /// <summary>
    /// Expands an array of tuples into individual tuple elements for data source generation
    /// For example: [(1, "a"), (2, "b")] becomes individual items that each unwrap to [1, "a"] and [2, "b"]
    /// </summary>
    [RequiresUnreferencedCode("Tuple expansion uses reflection as fallback")]
    public static IEnumerable<object?[]> ExpandTupleArray(object? value)
    {
        if (value == null)
        {
            yield break;
        }

        var type = value.GetType();
        if (!IsTupleArrayType(type))
        {
            yield break;
        }

        if (value is Array array)
        {
            foreach (var item in array)
            {
                yield return UnwrapTuple(item);
            }
        }
    }
}
