using System.Collections.Generic;

namespace TUnit.Inference;

// Linked into the engine, the analyzers and every generator variant (see ITypeModel). One rule for the type arguments a
// data source's *declared* row type infers when its rows bind to a parameter list: a test method's data parameters
// (method-level [MethodDataSource] on a generic class, #7224, #7597) or a constructor's. Each adapter resolves the
// member and peels the wrappers the row reader removes (Task/ValueTask, the sequence, one Func, one TestDataRow and the
// Func inside it), and describes the result as a DeclaredRow. This class then reads that row the way the runtime does
// (DataSourceHelpers.ToObjectArrayWithTypes and TestDataRowUnwrapper.UnwrapArray) and binds it through
// ConstructorRowInference.Infer, the rule class rows use, so the generator and reflection mode agree by construction.
internal static class DeclaredRowInference
{
    /// <summary>A declared row type after the adapter has removed the wrappers the row reader removes.</summary>
    internal readonly struct DeclaredRow<TType>(TType type, bool wrapperRemoved, bool spreadsReferenceArray)
        where TType : class
    {
        /// <summary>The row's type, or the element type when <see cref="SpreadsReferenceArray"/>.</summary>
        internal TType Type { get; } = type;

        /// <summary>A TestDataRow wrapper was removed: a tuple inside it is spread once and never unwrapped again.</summary>
        internal bool WrapperRemoved { get; } = wrapperRemoved;

        /// <summary>
        /// The row is a reference array inside a TestDataRow, which UnwrapArray spreads through object[] covariance into
        /// an unknown number of values of <see cref="Type"/>.
        /// </summary>
        internal bool SpreadsReferenceArray { get; } = spreadsReferenceArray;
    }

    /// <summary>
    /// The type arguments (one per entry of <paramref name="typeParameters"/>, null when not inferred) that the declared
    /// row infers through <paramref name="parameters"/>, or null when no reading of the row fits them.
    /// </summary>
    /// <param name="isUnknown">
    /// Whether a declared value type says nothing about its run-time type: <c>object</c>, or a type naming the
    /// generic class's own type parameters, which stay open until the class is closed.
    /// </param>
    internal static TType?[]? Infer<TType>(ITypeModel<TType> model, ConstructorRowInference.Constructor<TType> parameters,
        DeclaredRow<TType> row, IReadOnlyList<TType> typeParameters, System.Func<TType, bool> isUnknown)
        where TType : class
        => Infer(model, parameters, row, typeParameters, isUnknown, requiredOnly: false);

    private static TType?[]? Infer<TType>(ITypeModel<TType> model, ConstructorRowInference.Constructor<TType> parameters,
        DeclaredRow<TType> row, IReadOnlyList<TType> typeParameters, System.Func<TType, bool> isUnknown, bool requiredOnly)
        where TType : class
    {
        TType?[]? best = null;
        foreach (var reading in Readings(model, parameters, row, isUnknown, requiredOnly))
        {
            var typeArguments = ConstructorRowInference.Infer(model, parameters, reading.Values, typeParameters, objectType: null, out var fits,
                valuesAreElements: reading.AreElements);
            if (!fits)
            {
                continue;
            }

            if (IsComplete(typeArguments))
            {
                return typeArguments;
            }

            best ??= typeArguments;
        }

        return best;
    }

    /// <summary>
    /// The constructor a declared row binds to and the class type arguments it infers through it, as
    /// <see cref="ConstructorRowInference.Select{TType}(ITypeModel{TType}, IReadOnlyList{ConstructorRowInference.Constructor{TType}}, System.Func{int, IReadOnlyList{ConstructorRowInference.Value{TType}}?}, IReadOnlyList{TType}, TType?)"/>
    /// selects for literal rows: a [TestConstructor] always wins, otherwise the first public constructor a reading of the
    /// row fits by value count. A spread reference array has no fixed count, so it takes the first public constructor
    /// for which some length unifies, preferring a complete inference.
    /// </summary>
    internal static ConstructorRowInference.Result<TType> Select<TType>(ITypeModel<TType> model,
        IReadOnlyList<ConstructorRowInference.Constructor<TType>> constructors, DeclaredRow<TType> row,
        IReadOnlyList<TType> typeParameters, System.Func<TType, bool> isUnknown)
        where TType : class
    {
        for (var i = 0; i < constructors.Count; i++)
        {
            if (constructors[i].IsPublic && constructors[i].IsTestConstructor)
            {
                var forced = Infer(model, constructors[i], row, typeParameters, isUnknown, requiredOnly: true);
                return new ConstructorRowInference.Result<TType>(i, forced ?? new TType?[typeParameters.Count], forced is not null);
            }
        }

        if (!row.SpreadsReferenceArray)
        {
            // One reading per constructor: the value count alone selects, as for literal rows.
            return ConstructorRowInference.Select(model, constructors,
                index => Single(Readings(model, constructors[index], row, isUnknown, requiredOnly: true)), typeParameters, objectType: null);
        }

        var firstFit = -1;
        TType?[]? firstFitTypes = null;
        for (var i = 0; i < constructors.Count; i++)
        {
            if (!constructors[i].IsPublic || Infer(model, constructors[i], row, typeParameters, isUnknown, requiredOnly: true) is not { } typeArguments)
            {
                continue;
            }

            if (IsComplete(typeArguments))
            {
                return new ConstructorRowInference.Result<TType>(i, typeArguments, unified: true);
            }

            if (firstFit < 0)
            {
                firstFit = i;
                firstFitTypes = typeArguments;
            }
        }

        return firstFit >= 0
            ? new ConstructorRowInference.Result<TType>(firstFit, firstFitTypes, unified: true)
            : new ConstructorRowInference.Result<TType>(-1, null, unified: false);
    }

    private static ConstructorRowInference.Value<TType>[]? Single<TType>(IEnumerable<Reading<TType>> readings)
        where TType : class
    {
        foreach (var reading in readings)
        {
            return reading.Values;
        }

        return null;
    }

    /// <summary>
    /// Whether the row reader reads the declared row differently from its declared shape: a reference array spread out of
    /// a TestDataRow, or a bare singleton tuple that exposes the TestDataRow it holds. Generic method inference reads only
    /// these through this class; its other row shapes keep their own rules (#7597, #7639).
    /// </summary>
    internal static bool IsReshapedByRowReader<TType>(ITypeModel<TType> model, DeclaredRow<TType> row)
        where TType : class
        => row.SpreadsReferenceArray
           || !row.WrapperRemoved && TryGetTupleElements(model, row.Type, out var elements) && elements.Count == 1
              && UnwrapTestDataRow(model, elements[0]) is not null;

    internal static bool IsComplete<TType>(TType?[]? typeArguments)
        where TType : class
    {
        if (typeArguments is null)
        {
            return false;
        }

        foreach (var typeArgument in typeArguments)
        {
            if (typeArgument is null)
            {
                return false;
            }
        }

        return true;
    }

    private readonly struct Reading<TType>(ConstructorRowInference.Value<TType>[] values, bool areElements)
        where TType : class
    {
        internal ConstructorRowInference.Value<TType>[] Values { get; } = values;
        internal bool AreElements { get; } = areElements;
    }

    /// <summary>
    /// The ways the row reader may read the declared row for these parameters. Only a spread reference array has more
    /// than one: its length is unknown until run time. Every length must fill the required parameters, so the
    /// shortest reading comes first and longer ones fill optional parameters and a trailing collection.
    /// <paramref name="requiredOnly"/> keeps only the shortest: a constructor's declared rows close the class for every
    /// row, so they may not infer through a value only some rows supply.
    /// </summary>
    private static IEnumerable<Reading<TType>> Readings<TType>(ITypeModel<TType> model,
        ConstructorRowInference.Constructor<TType> parameters, DeclaredRow<TType> row, System.Func<TType, bool> isUnknown, bool requiredOnly)
        where TType : class
    {
        var parameterTypes = parameters.ParameterTypes;
        if (row.SpreadsReferenceArray)
        {
            var element = Describe(model, row.Type, isUnknown);
            // A trailing array collects the values after the others, so it may receive none of them.
            var required = parameters.CollectsTrailingArguments && parameters.RequiredCount == parameterTypes.Count
                ? parameterTypes.Count - 1
                : parameters.RequiredCount;
            var fewest = required > 1 ? required : 1;
            var most = requiredOnly ? fewest : parameters.CollectsTrailingArguments ? parameterTypes.Count + 1 : parameterTypes.Count;
            for (var count = fewest; count <= most; count++)
            {
                var values = new ConstructorRowInference.Value<TType>[count];
                for (var i = 0; i < count; i++)
                {
                    values[i] = element;
                }

                yield return new Reading<TType>(values, areElements: true);
            }

            yield break;
        }

        if (TryGetTupleElements(model, row.Type, out var elements))
        {
            // ToObjectArrayWithTypes keeps a tuple whole for a first tuple parameter that is the only one, or that the
            // tuple matches; otherwise it spreads one element per parameter.
            // A bare singleton tuple that the sole tuple parameter cannot take passes the TestDataRow it holds instead.
            var unwrapsSingleton = elements.Count == 1 && !row.WrapperRemoved && UnwrapTestDataRow(model, elements[0]) is not null;
            if (parameterTypes.Count >= 1 && TryGetTupleElements(model, parameterTypes[0], out _)
                && (parameterTypes.Count == 1 && !unwrapsSingleton || FitsWhole(model, parameterTypes[0], row.Type)))
            {
                yield return new Reading<TType>([Describe(model, row.Type, isUnknown)], areElements: false);
                yield break;
            }

            // A bare singleton tuple spreads into its one element, and UnwrapArray then removes a TestDataRow it holds
            // (ValueTuple<TestDataRow<int>> and Tuple<TestDataRow<int>> rows give an int). Inside a removed wrapper the
            // element reaches the test as it is.
            if (elements.Count == 1 && !row.WrapperRemoved && UnwrapTestDataRow(model, elements[0]) is { } inner)
            {
                foreach (var reading in Readings(model, parameters, inner, isUnknown, requiredOnly))
                {
                    yield return reading;
                }

                yield break;
            }

            var spread = new ConstructorRowInference.Value<TType>[elements.Count];
            for (var i = 0; i < elements.Count; i++)
            {
                spread[i] = Describe(model, elements[i], isUnknown);
            }

            yield return new Reading<TType>(spread, areElements: false);
            yield break;
        }

        yield return new Reading<TType>([Describe(model, row.Type, isUnknown)], areElements: false);
    }

    private static ConstructorRowInference.Value<TType> Describe<TType>(ITypeModel<TType> model, TType type, System.Func<TType, bool> isUnknown)
        where TType : class
        => new(isUnknown(type) ? null : type, model.TryGetArray(type, out _, out _));

    private static bool FitsWhole<TType>(ITypeModel<TType> model, TType parameterType, TType rowType)
        where TType : class
        => GenericTypeUnifier.TryUnify(model, parameterType, rowType, new GenericTypeUnifier.Bindings<TType>(model.Comparer),
            model.IsTypeParameter, requireAssignableClosedParts: true);

    // TestDataRow<T> is recognized by name: the shared code has no reference to TUnit.Core's types.
    private static DeclaredRow<TType>? UnwrapTestDataRow<TType>(ITypeModel<TType> model, TType type)
        where TType : class
    {
        if (!model.TryGetConstructed(type, out var definition, out var arguments) || arguments.Count != 1
            || !model.IsTestDataRowDefinition(definition))
        {
            return null;
        }

        // UnwrapArray invokes one Func inside the TestDataRow (TestDataRow<Func<int>> gives an int), as the adapters peel it
        // from a top-level row.
        var data = arguments[0];
        if (model.TryGetConstructed(data, out var factory, out var factoryArguments) && factoryArguments.Count == 1
            && model.IsFuncDefinition(factory))
        {
            data = factoryArguments[0];
        }

        // UnwrapArray spreads an object?[] payload, which a reference array is through covariance.
        if (model.TryGetArray(data, out var element, out var rank) && rank == 1 && model.IsReferenceType(element))
        {
            return new DeclaredRow<TType>(element, wrapperRemoved: true, spreadsReferenceArray: true);
        }

        return new DeclaredRow<TType>(data, wrapperRemoved: true, spreadsReferenceArray: false);
    }

    /// <summary>The elements of a value or reference tuple, flattening the TRest of eight-element tuples.</summary>
    internal static bool TryGetTupleElements<TType>(ITypeModel<TType> model, TType type, out List<TType> elements)
        where TType : class
    {
        elements = [];
        var current = type;
        while (model.TryGetConstructed(current, out var definition, out var arguments) && model.IsTupleDefinition(definition))
        {
            if (arguments.Count == 8)
            {
                for (var i = 0; i < 7; i++)
                {
                    elements.Add(arguments[i]);
                }

                current = arguments[7];
                continue;
            }

            foreach (var argument in arguments)
            {
                elements.Add(argument);
            }

            return true;
        }

        return false;
    }
}
