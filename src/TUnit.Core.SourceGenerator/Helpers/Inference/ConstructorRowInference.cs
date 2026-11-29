using System.Collections.Generic;

namespace TUnit.Inference;

// Linked into the engine, the analyzers and every generator variant (see ITypeModel). One rule for which
// constructor a class data row binds to and which class type arguments it infers through that constructor,
// used for class [Arguments] rows, own-class [MethodDataSource] rows and typed class sources in both
// discovery modes (#7365, #7366, #7377).
//
// Selection: a public constructor marked [TestConstructor] always wins (a row that does not fit it is reported).
// Otherwise the first public constructor, in declaration order, whose parameters suit the row's value count: optional
// parameters may be omitted and a trailing array or params collection collects any number of trailing values. The
// choice never depends on the values' types, so every mode and both binders make it identically (#7365, #7883 review);
// constructors of the same arity therefore resolve to the first declared, as before rows chose a constructor. The
// selected constructor alone infers the class type arguments from the values.
internal static class ConstructorRowInference
{
    internal readonly struct Constructor<TType>(IReadOnlyList<TType> parameterTypes, int requiredCount,
        bool collectsTrailingArguments, bool isPublic, bool isTestConstructor, TType? trailingElementType = null)
        where TType : class
    {
        /// <summary>The element type loose trailing values bind to: a trailing array's or a params collection's.</summary>
        internal TType? TrailingElementType { get; } = trailingElementType;

        internal IReadOnlyList<TType> ParameterTypes { get; } = parameterTypes;
        internal int RequiredCount { get; } = requiredCount;
        internal bool CollectsTrailingArguments { get; } = collectsTrailingArguments;
        internal bool IsPublic { get; } = isPublic;
        internal bool IsTestConstructor { get; } = isTestConstructor;
    }

    /// <summary>A row value's type, or null for a null value. <see cref="IsArray"/> tells trailing arrays apart.</summary>
    internal readonly struct Value<TType>(TType? type, bool isArray)
        where TType : class
    {
        internal TType? Type { get; } = type;
        internal bool IsArray { get; } = isArray;
    }

    internal readonly struct Result<TType>(int constructorIndex, TType?[]? typeArguments, bool unified)
        where TType : class
    {
        /// <summary>The selected constructor, or -1 when the class has no public constructor or none fits.</summary>
        internal int ConstructorIndex { get; } = constructorIndex;

        /// <summary>One entry per class type parameter; null entries were not inferred.</summary>
        internal TType?[]? TypeArguments { get; } = typeArguments;

        /// <summary>False when the row's values contradict the selected constructor's parameter types.</summary>
        internal bool Unified { get; } = unified;

        internal bool IsComplete
        {
            get
            {
                if (TypeArguments is null)
                {
                    return false;
                }

                foreach (var typeArgument in TypeArguments)
                {
                    if (typeArgument is null)
                    {
                        return false;
                    }
                }

                return true;
            }
        }
    }

    /// <summary>
    /// The constructor a row binds to without considering its values: [TestConstructor], else the first public one.
    /// Used where no row exists yet (a class built from method-inferred types and type-free class rows).
    /// </summary>
    internal static int SelectWithoutRow<TType>(IReadOnlyList<Constructor<TType>> constructors)
        where TType : class
    {
        var firstPublic = -1;
        for (var i = 0; i < constructors.Count; i++)
        {
            if (!constructors[i].IsPublic)
            {
                continue;
            }

            if (constructors[i].IsTestConstructor)
            {
                return i;
            }

            if (firstPublic < 0)
            {
                firstPublic = i;
            }
        }

        return firstPublic;
    }

    /// <param name="objectType">
    /// The type a bare T takes when only nulls bind it. Null for declared rows, where a null entry means the
    /// element's type is unknown rather than a null value.
    /// </param>
    internal static Result<TType> Select<TType>(ITypeModel<TType> model, IReadOnlyList<Constructor<TType>> constructors,
        IReadOnlyList<Value<TType>> row, IReadOnlyList<TType> classTypeParameters, TType? objectType)
        where TType : class
        => Select(model, constructors, _ => row, classTypeParameters, objectType);

    /// <param name="rowFor">
    /// The row as the constructor at the given index reads it (a tuple fills a single tuple parameter whole but
    /// spreads across several parameters), or null when that constructor cannot read the row at all.
    /// </param>
    internal static Result<TType> Select<TType>(ITypeModel<TType> model, IReadOnlyList<Constructor<TType>> constructors,
        System.Func<int, IReadOnlyList<Value<TType>>?> rowFor, IReadOnlyList<TType> classTypeParameters, TType? objectType)
        where TType : class
    {
        var testConstructor = -1;
        for (var i = 0; i < constructors.Count; i++)
        {
            if (constructors[i].IsPublic && constructors[i].IsTestConstructor)
            {
                testConstructor = i;
                break;
            }
        }

        if (testConstructor >= 0)
        {
            if (rowFor(testConstructor) is not { } forcedRow)
            {
                return new Result<TType>(testConstructor, null, unified: false);
            }

            var forced = Infer(model, constructors[testConstructor], forcedRow, classTypeParameters, objectType, out var fits);
            return new Result<TType>(testConstructor, forced, fits);
        }

        for (var i = 0; i < constructors.Count; i++)
        {
            if (!constructors[i].IsPublic || rowFor(i) is not { } row || !FitsCount(constructors[i], row.Count))
            {
                continue;
            }

            // The value count alone selects; the values then infer the types through this constructor only.
            var typeArguments = Infer(model, constructors[i], row, classTypeParameters, objectType, out var unified);
            return new Result<TType>(i, typeArguments, unified);
        }

        return new Result<TType>(-1, null, unified: false);
    }

    internal static bool FitsCount<TType>(Constructor<TType> constructor, int valueCount)
        where TType : class
    {
        var parameterCount = constructor.ParameterTypes.Count;
        if (valueCount >= constructor.RequiredCount && valueCount <= parameterCount)
        {
            return true;
        }

        // A trailing array also accepts no values and any number of loose ones.
        return constructor.CollectsTrailingArguments && valueCount >= parameterCount - 1;
    }

    /// <summary>
    /// The class type arguments the row infers through <paramref name="constructor"/>, one per class type parameter
    /// (null when not inferred), and whether the row fits the constructor at all.
    /// </summary>
    /// <param name="valuesAreElements">
    /// The values are the elements of a spread array, so a single value reaching a trailing collection is one element of
    /// it, never the whole collection.
    /// </param>
    internal static TType?[] Infer<TType>(ITypeModel<TType> model, Constructor<TType> constructor,
        IReadOnlyList<Value<TType>> row, IReadOnlyList<TType> classTypeParameters, TType? objectType, out bool fits,
        bool valuesAreElements = false)
        where TType : class
    {
        var typeArguments = new TType?[classTypeParameters.Count];
        fits = FitsCount(constructor, row.Count);
        if (!fits)
        {
            return typeArguments;
        }

        bool IsClassTypeParameter(TType type)
        {
            foreach (var typeParameter in classTypeParameters)
            {
                if (model.Comparer.Equals(typeParameter, type))
                {
                    return true;
                }
            }

            return false;
        }

        var parameters = constructor.ParameterTypes;
        var bindings = new GenericTypeUnifier.Bindings<TType>(model.Comparer);
        List<TType>? nullOnly = null;
        for (var i = 0; i < row.Count; i++)
        {
            var parameterType = parameters[i < parameters.Count ? i : parameters.Count - 1];
            var value = row[i];

            // Loose trailing values bind to the trailing collection's elements. Several trailing values are always
            // elements, arrays included. A single value is the whole collection when it fits it (an array, a List for
            // params IEnumerable<T>, a value convertible to the array type), and otherwise one element.
            if (constructor.CollectsTrailingArguments && i >= parameters.Count - 1 && value.Type is not null
                && (constructor.TrailingElementType ?? (model.TryGetArray(parameterType, out var arrayElement, out _) ? arrayElement : null)) is { } element
                && (row.Count > parameters.Count || valuesAreElements
                    || !(value.IsArray || FitsWhole(model, value.Type, parameterType, IsClassTypeParameter))))
            {
                parameterType = element;
            }

            if (value.Type is null)
            {
                if (model.IsTypeParameter(parameterType) && IsClassTypeParameter(parameterType))
                {
                    (nullOnly ??= []).Add(parameterType);
                }

                continue;
            }

            // Parameters without class type parameters infer nothing; the binder converts their values.
            if (!GenericTypeUnifier.Mentions(model, parameterType, IsClassTypeParameter))
            {
                continue;
            }

            // Closed parts of a constructed parameter type must match too: KeyValuePair<T, string> does not take a
            // KeyValuePair<int, long> (#7883 review).
            // Tuple elements and bare closed parts take the binder's conversions ("7" for an int element), invariant type
            // arguments must match exactly.
            if (!GenericTypeUnifier.TryUnify(model, parameterType, value.Type, bindings, IsClassTypeParameter, requireAssignableClosedParts: true,
                    closedPartConvert: AnyConversion))
            {
                fits = false;
                return typeArguments;
            }
        }

        if (!GenericTypeUnifier.TryResolve(model, bindings, out var resolved))
        {
            fits = false;
            return typeArguments;
        }

        for (var j = 0; j < classTypeParameters.Count; j++)
        {
            if (resolved.TryGetValue(classTypeParameters[j], out var typeArgument))
            {
                typeArguments[j] = typeArgument;
            }
        }

        // A bare T that only nulls bind is object: [Arguments(null, null)] on C<T>(T first, T second) runs on
        // C<object>. A one-value row is not inferred, because [Arguments(null)] reads as one null argument.
        if (nullOnly is not null && row.Count > 1 && objectType is not null)
        {
            for (var j = 0; j < classTypeParameters.Count; j++)
            {
                if (typeArguments[j] is null && nullOnly.Contains(classTypeParameters[j], model.Comparer))
                {
                    typeArguments[j] = objectType;
                }
            }
        }

        return typeArguments;
    }

    // Closed parts at lower-bound positions accept any value: the binder converts them.
    private static bool AnyConversion<TType>(TType from, TType to) => true;

    // Whether a single trailing value binds to the whole collection parameter rather than as one element: an array, or
    // a value that unifies with a generic collection (IEnumerable<T> with List<int>).
    private static bool FitsWhole<TType>(ITypeModel<TType> model, TType valueType, TType collectionType, System.Func<TType, bool> isClassTypeParameter)
        where TType : class
        => model.TryGetArray(valueType, out _, out _)
           || (GenericTypeUnifier.Mentions(model, collectionType, isClassTypeParameter)
               && GenericTypeUnifier.TryUnify(model, collectionType, valueType, new GenericTypeUnifier.Bindings<TType>(model.Comparer), isClassTypeParameter));

    private static bool Contains<TType>(this List<TType> list, TType item, IEqualityComparer<TType> comparer)
    {
        foreach (var candidate in list)
        {
            if (comparer.Equals(candidate, item))
            {
                return true;
            }
        }

        return false;
    }
}
