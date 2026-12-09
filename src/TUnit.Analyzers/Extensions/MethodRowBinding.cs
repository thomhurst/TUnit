using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using TUnit.Inference;

namespace TUnit.Analyzers.Extensions;

/// <summary>
/// Whether a data source's declared row can bind to the test parameters the way both execution modes bind it, using
/// the generic unification shared with the generator and the engine (<see cref="GenericTypeUnifier"/>). A row binds
/// when one of these readings fits:
/// <list type="bullet">
/// <item>the whole row (a tuple included) binds to the first parameter, and the rest can be omitted;</item>
/// <item>the row's elements spread across the parameters: optional parameters and a plain trailing array may be
/// omitted (it receives an empty array), and a trailing collecting array or params collection takes extra values.</item>
/// </list>
/// For each reading the class and method type parameters are inferred from the values, or taken from an explicit
/// <c>[GenerateGenericTest]</c> instantiation, they must satisfy their constraints, and every value must bind to its
/// closed parameter type. TUnit0001 uses this to accept rows its older shape checks rejected (#7587, #7622, #7489).
/// Only readings those checks do not model count: an omitted or collected tail, a whole tuple beside omitted
/// parameters, or explicit types. A one-to-one reading stays with the existing checks and their explanations.
/// </summary>
internal static class MethodRowBinding
{
    internal static bool Binds(Compilation compilation, ITypeSymbol rowType, IReadOnlyList<ITypeSymbol> spreadElements,
        ImmutableArray<IParameterSymbol> parameters, ISymbol testSymbol)
    {
        var dataParameters = GetDataParameters(parameters);
        if (dataParameters.Length == 0)
        {
            return false;
        }

        var model = new RoslynTypeModel(compilation);
        var explicitSets = GetExplicitMethodTypeSets(testSymbol);

        var isTupleRow = IsTupleType(rowType);
        foreach (var reading in GetReadings(rowType, spreadElements))
        {
            // The runtime keeps a tuple row whole only for a tuple parameter, or a type parameter that is the only data
            // parameter (or that explicit types close over the tuple); otherwise it spreads the tuple's elements.
            var wholeTuple = isTupleRow && reading.Count == 1;
            if (reading.Count != dataParameters.Length
                && (!wholeTuple || IsTupleType(dataParameters[0].Type))
                && TryBind(compilation, model, reading, dataParameters, explicitTypes: null))
            {
                return true;
            }

            foreach (var explicitTypes in explicitSets)
            {
                if ((!wholeTuple || Substitute(compilation, dataParameters[0].Type, explicitTypes) is { } closedFirst && IsTupleType(closedFirst))
                    && TryBind(compilation, model, reading, dataParameters, explicitTypes))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// A method type parameter that the row infers with certainty, only through a nested position such as
    /// <c>(int, T[])</c>, and whose constraints that type breaks (#7520). Bare type parameters are checked by the
    /// existing constraint path. Uncertain inference, explicit <c>[GenerateGenericTest]</c> types and class type
    /// parameters are never reported.
    /// </summary>
    internal static (ITypeParameterSymbol TypeParameter, ITypeSymbol TypeArgument)? FindNestedConstraintViolation(
        Compilation compilation, ITypeSymbol rowType, IReadOnlyList<ITypeSymbol> spreadElements,
        ImmutableArray<IParameterSymbol> parameters, ISymbol testSymbol)
    {
        if (testSymbol is not IMethodSymbol { IsGenericMethod: true } method || GetExplicitMethodTypeSets(testSymbol).Count > 0)
        {
            return null;
        }

        var dataParameters = GetDataParameters(parameters);

        // The one-to-one reading the existing checks use, from the same readings Binds tries (#7892): a sole parameter
        // takes the whole row, otherwise the row's elements spread across the parameters.
        IReadOnlyList<ITypeSymbol>? row = null;
        foreach (var reading in GetReadings(rowType, spreadElements))
        {
            if (reading.Count == dataParameters.Length)
            {
                row = reading;
                break;
            }
        }

        if (row is not { Count: > 0 })
        {
            return null;
        }

        bool IsMethodTypeParameter(ITypeSymbol type)
            => type is ITypeParameterSymbol { DeclaringMethod: { } declaring }
               && SymbolEqualityComparer.Default.Equals(declaring.OriginalDefinition, method.OriginalDefinition);

        var model = new RoslynTypeModel(compilation);
        var bindings = new GenericTypeUnifier.Bindings<ITypeSymbol>(model.Comparer);
        for (var i = 0; i < row.Count; i++)
        {
            if (!GenericTypeUnifier.TryUnify(model, dataParameters[i].Type, row[i], bindings, IsMethodTypeParameter))
            {
                return null;
            }
        }

        if (!GenericTypeUnifier.TryResolve(model, bindings, out var resolved))
        {
            return null;
        }

        var inferred = new Dictionary<ITypeParameterSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var pair in resolved)
        {
            inferred[(ITypeParameterSymbol)pair.Key] = pair.Value;
        }

        foreach (var pair in inferred)
        {
            // Declared object or interface elements may hold anything at run time: not certain.
            if (pair.Value.SpecialType == SpecialType.System_Object || pair.Value.TypeKind is TypeKind.Interface or TypeKind.TypeParameter or TypeKind.Error)
            {
                continue;
            }

            var appearsBare = dataParameters.Any(p => SymbolEqualityComparer.Default.Equals(p.Type, pair.Key)
                || p.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments: [var underlying] }
                   && SymbolEqualityComparer.Default.Equals(underlying, pair.Key));
            if (!appearsBare && !compilation.CanSatisfyConstraints(pair.Value, pair.Key, inferred))
            {
                return (pair.Key, pair.Value);
            }
        }

        return null;
    }

    /// <summary>
    /// The ways a row's values reach the parameters, in the order both checks try them: the whole row as one value, then
    /// the row's elements spread one per parameter (when it has elements other than itself). Binds tries every reading;
    /// FindNestedConstraintViolation takes the one-to-one reading, so the two cannot read a row differently (#7892).
    /// </summary>
    private static IEnumerable<IReadOnlyList<ITypeSymbol>> GetReadings(ITypeSymbol rowType, IReadOnlyList<ITypeSymbol> spreadElements)
    {
        yield return [rowType];
        if (spreadElements.Count > 0 && !(spreadElements.Count == 1 && SymbolEqualityComparer.Default.Equals(spreadElements[0], rowType)))
        {
            yield return spreadElements;
        }
    }

    // The parameters a row binds to: the engine injects CancellationToken parameters wherever they are declared.
    private static IParameterSymbol[] GetDataParameters(ImmutableArray<IParameterSymbol> parameters)
        => parameters.Where(static p => p.Type is not INamedTypeSymbol
        {
            Name: "CancellationToken",
            ContainingNamespace: { Name: "Threading", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } }
        }).ToArray();

    /// <summary>
    /// The declared type of one row of a data source member returning <paramref name="returnType"/>: Task and ValueTask
    /// are awaited, a sequence (but not a string) yields its elements, and Func and TestDataRow wrappers are removed.
    /// </summary>
    internal static ITypeSymbol GetRowType(Compilation compilation, ITypeSymbol returnType)
    {
        var type = Unwrap(compilation, returnType, "System.Threading.Tasks.Task`1", "System.Threading.Tasks.ValueTask`1");
        if (type.SpecialType != SpecialType.System_String)
        {
            if (Unwrap(compilation, type, "System.Collections.Generic.IAsyncEnumerable`1") is var asyncRow
                && !SymbolEqualityComparer.Default.Equals(asyncRow, type))
            {
                type = asyncRow;
            }
            else if (type.IsIEnumerable(compilation, out var element))
            {
                type = element;
            }
        }

        // Outer Func, then TestDataRow, then one inner Func inside the TestDataRow only, as the runtime normalizes rows.
        type = Unwrap(compilation, type, "System.Func`1");
        var payload = Unwrap(compilation, type, "TUnit.Core.TestDataRow`1");
        return SymbolEqualityComparer.Default.Equals(payload, type) ? type : Unwrap(compilation, payload, "System.Func`1");
    }

    /// <summary>The elements of a value or reference tuple row (flattened past seven), or empty for any other row.</summary>
    internal static IReadOnlyList<ITypeSymbol> GetTupleElements(ITypeSymbol rowType)
    {
        if (rowType is INamedTypeSymbol { IsTupleType: true } valueTuple)
        {
            return valueTuple.TupleElements.Select(static e => e.Type).ToArray();
        }

        if (rowType is INamedTypeSymbol { IsGenericType: true } named
            && named.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true }
            && named.Name == "Tuple")
        {
            var elements = new List<ITypeSymbol>(named.TypeArguments);
            if (elements.Count == 8)
            {
                var rest = elements[7];
                elements.RemoveAt(7);
                elements.AddRange(GetTupleElements(rest));
            }

            return elements;
        }

        return [];
    }

    private static ITypeSymbol Unwrap(Compilation compilation, ITypeSymbol type, params string[] metadataNames)
    {
        if (type is not INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } named)
        {
            return type;
        }

        foreach (var metadataName in metadataNames)
        {
            if (SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, compilation.GetTypeByMetadataName(metadataName)))
            {
                return named.TypeArguments[0];
            }
        }

        return type;
    }

    private static bool TryBind(Compilation compilation, RoslynTypeModel model, IReadOnlyList<ITypeSymbol> row,
        IParameterSymbol[] parameters, Dictionary<ITypeParameterSymbol, ITypeSymbol>? explicitTypes)
    {
        var last = parameters[parameters.Length - 1];
        var collects = last.IsParams || last.Type is IArrayTypeSymbol { IsSZArray: true };
        var requiredCount = 0;
        for (var i = 0; i < parameters.Length; i++)
        {
            var omittable = parameters[i].IsOptional || parameters[i].HasExplicitDefaultValue || parameters[i].IsParams
                            || (i == parameters.Length - 1 && collects);
            if (!omittable)
            {
                requiredCount = i + 1;
            }
        }

        if (row.Count < requiredCount || (row.Count > parameters.Length && !collects))
        {
            return false;
        }

        // The type each value binds to: its parameter's, or the trailing collection's element type for loose values.
        var targets = new ITypeSymbol[row.Count];
        for (var i = 0; i < row.Count; i++)
        {
            if (i < parameters.Length - 1 || !collects)
            {
                targets[i] = parameters[i].Type;
                continue;
            }

            var collectionType = last.Type;
            var keepsArray = row.Count == parameters.Length && row[i] is IArrayTypeSymbol;
            targets[i] = keepsArray ? collectionType : GetCollectedElementType(collectionType) ?? collectionType;
        }

        if (explicitTypes is not null)
        {
            for (var i = 0; i < targets.Length; i++)
            {
                if (Substitute(compilation, targets[i], explicitTypes) is not { } substituted)
                {
                    return false;
                }

                targets[i] = substituted;
            }
        }

        var bindings = new GenericTypeUnifier.Bindings<ITypeSymbol>(model.Comparer);
        for (var i = 0; i < row.Count; i++)
        {
            if (!GenericTypeUnifier.TryUnify(model, targets[i], row[i], bindings))
            {
                return false;
            }
        }

        if (!GenericTypeUnifier.TryResolve(model, bindings, out var resolved))
        {
            return false;
        }

        var inferred = new Dictionary<ITypeParameterSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var pair in resolved)
        {
            if (pair.Key is ITypeParameterSymbol typeParameter)
            {
                inferred[typeParameter] = pair.Value;
            }
        }

        foreach (var pair in inferred)
        {
            if (!compilation.CanSatisfyConstraints(pair.Value, pair.Key, inferred))
            {
                return false;
            }
        }

        if (explicitTypes is not null)
        {
            foreach (var pair in explicitTypes)
            {
                if (!compilation.CanSatisfyConstraints(pair.Value, pair.Key, explicitTypes))
                {
                    return false;
                }
            }
        }

        for (var i = 0; i < row.Count; i++)
        {
            if (Substitute(compilation, targets[i], inferred) is not { } closed)
            {
                return false;
            }

            // A type parameter nothing inferred (a class type supplied independently, say) is left to the existing checks.
            if (CodeGenerationContainsTypeParameter(closed))
            {
                return false;
            }

            if (!compilation.CanBindToTestParameter(row[i], closed) && !model.HasImplicitConversion(row[i], closed))
            {
                return false;
            }
        }

        return true;
    }

    // Rows the runtime treats as tuples: value and reference tuples, nullable tuples and ITuple implementations.
    private static bool IsTupleType(ITypeSymbol type)
        => GetTupleElements(type).Count > 0
           || type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments: [var underlying] }
               && GetTupleElements(underlying).Count > 0
           || IsITuple(type) || type.AllInterfaces.Any(IsITuple);

    private static bool IsITuple(ITypeSymbol type)
        => type is INamedTypeSymbol
        {
            Name: "ITuple",
            ContainingNamespace: { Name: "CompilerServices", ContainingNamespace: { Name: "Runtime", ContainingNamespace: { Name: "System" } } }
        };

    private static ITypeSymbol? GetCollectedElementType(ITypeSymbol collectionType) => collectionType switch
    {
        IArrayTypeSymbol array => array.ElementType,
        INamedTypeSymbol { TypeArguments: [var element] } => element,
        _ => null
    };

    private static List<Dictionary<ITypeParameterSymbol, ITypeSymbol>> GetExplicitMethodTypeSets(ISymbol testSymbol)
    {
        var sets = new List<Dictionary<ITypeParameterSymbol, ITypeSymbol>>();
        if (testSymbol is not IMethodSymbol { IsGenericMethod: true } method)
        {
            return sets;
        }

        foreach (var attribute in method.GetAttributes())
        {
            if (attribute.AttributeClass?.Name != "GenerateGenericTestAttribute"
                || attribute.ConstructorArguments is not [{ Kind: TypedConstantKind.Array } types]
                || types.Values.Length != method.TypeParameters.Length)
            {
                continue;
            }

            var set = new Dictionary<ITypeParameterSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
            for (var i = 0; i < method.TypeParameters.Length; i++)
            {
                if (types.Values[i].Value is ITypeSymbol type)
                {
                    set[method.TypeParameters[i]] = type;
                }
            }

            if (set.Count == method.TypeParameters.Length)
            {
                sets.Add(set);
            }
        }

        return sets;
    }

    private static bool CodeGenerationContainsTypeParameter(ITypeSymbol type) => type switch
    {
        ITypeParameterSymbol => true,
        IArrayTypeSymbol array => CodeGenerationContainsTypeParameter(array.ElementType),
        INamedTypeSymbol named => named.TypeArguments.Any(CodeGenerationContainsTypeParameter)
                                  || (named.ContainingType is { } containing && CodeGenerationContainsTypeParameter(containing)),
        _ => false
    };

    private static ITypeSymbol? Substitute(Compilation compilation, ITypeSymbol type, Dictionary<ITypeParameterSymbol, ITypeSymbol> inferred)
    {
        switch (type)
        {
            case ITypeParameterSymbol typeParameter:
                return inferred.TryGetValue(typeParameter, out var typeArgument) ? typeArgument : type;
            case IArrayTypeSymbol array:
                return Substitute(compilation, array.ElementType, inferred) is { } elementType
                    ? compilation.CreateArrayTypeSymbol(elementType, array.Rank)
                    : null;
            case INamedTypeSymbol { IsGenericType: true } named when CodeGenerationContainsTypeParameter(named):
                if (named.ContainingType is { IsGenericType: true })
                {
                    // Nested generic types are left to the existing checks.
                    return null;
                }

                var typeArguments = new ITypeSymbol[named.TypeArguments.Length];
                for (var i = 0; i < typeArguments.Length; i++)
                {
                    if (Substitute(compilation, named.TypeArguments[i], inferred) is not { } substituted)
                    {
                        return null;
                    }

                    typeArguments[i] = substituted;
                }

                return named.OriginalDefinition.Construct(typeArguments);
            default:
                return type;
        }
    }
}
