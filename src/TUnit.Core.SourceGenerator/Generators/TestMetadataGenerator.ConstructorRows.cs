using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using TUnit.Analyzers.Extensions;
using TUnit.Core.SourceGenerator.Extensions;
using TUnit.Core.SourceGenerator.Helpers;
using TUnit.Core.SourceGenerator.Models;
using TUnit.Core.SourceGenerator.CodeGenerators.Helpers;
using TUnit.Inference;

namespace TUnit.Core.SourceGenerator.Generators;

// The generator's adapter for the constructor-row rule shared with reflection mode (ConstructorRowInference):
// which constructor a class data row binds to, and the class type arguments it infers through it (#7365, #7366).
public sealed partial class TestMetadataGenerator
{
    private readonly struct RowConstructors(IMethodSymbol[] infos, ConstructorRowInference.Constructor<ITypeSymbol>[] shapes)
    {
        internal IMethodSymbol[] Infos { get; } = infos;
        internal ConstructorRowInference.Constructor<ITypeSymbol>[] Shapes { get; } = shapes;
    }

    /// <summary>
    /// The instance constructors in declaration order (reflection's <c>GetConstructors</c> returns the public ones in
    /// the same metadata order, a C# primary constructor included), described for row selection.
    /// </summary>
    private static RowConstructors GetRowConstructors(INamedTypeSymbol classSymbol)
    {
        var infos = classSymbol.InstanceConstructors.ToArray();
        var shapes = new ConstructorRowInference.Constructor<ITypeSymbol>[infos.Length];
        for (var i = 0; i < infos.Length; i++)
        {
            shapes[i] = DescribeConstructor(infos[i]);
        }

        return new RowConstructors(infos, shapes);
    }

    private static ConstructorRowInference.Constructor<ITypeSymbol> DescribeConstructor(IMethodSymbol constructor)
    {
        var parameters = constructor.Parameters;
        var parameterTypes = new ITypeSymbol[parameters.Length];
        var requiredCount = 0;
        for (var i = 0; i < parameters.Length; i++)
        {
            parameterTypes[i] = parameters[i].Type;
            if (!parameters[i].IsOptional && !parameters[i].IsParams)
            {
                requiredCount = i + 1;
            }
        }

        var collectsTrailing = parameters.Length > 0 && parameters[parameters.Length - 1].CollectsTrailingArguments();
        // A trailing array's element type, or a params collection's single type argument (params IEnumerable<T>).
        // The binders pack loose values only into arrays and interfaces an array is assignable to (ConstructorSelector).
        var trailingElement = !collectsTrailing ? null
            : parameterTypes[parameters.Length - 1] switch
            {
                IArrayTypeSymbol array => array.ElementType,
                INamedTypeSymbol { TypeKind: TypeKind.Interface, TypeArguments: [var element] } collection
                    when collection.OriginalDefinition.SpecialType is SpecialType.System_Collections_Generic_IEnumerable_T
                        or SpecialType.System_Collections_Generic_ICollection_T or SpecialType.System_Collections_Generic_IList_T
                        or SpecialType.System_Collections_Generic_IReadOnlyCollection_T or SpecialType.System_Collections_Generic_IReadOnlyList_T
                    => element,
                _ => null
            };

        return new ConstructorRowInference.Constructor<ITypeSymbol>(parameterTypes, requiredCount,
            collectsTrailingArguments: collectsTrailing,
            isPublic: constructor.DeclaredAccessibility == Accessibility.Public,
            isTestConstructor: IsTestConstructor(constructor),
            trailingElementType: trailingElement);
    }

    private static bool IsTestConstructor(IMethodSymbol constructor)
        => constructor.GetAttributes().Any(static a =>
            a.AttributeClass?.ToDisplayString() == WellKnownFullyQualifiedClassNames.TestConstructorAttribute.WithoutGlobalPrefix);

    /// <summary>The compile-time types of an [Arguments] row's values (null for a null value), as reflection reads their run-time types.</summary>
    private static ConstructorRowInference.Value<ITypeSymbol>[] DescribeRow(ImmutableArray<TypedConstant> values, Compilation compilation)
    {
        var row = new ConstructorRowInference.Value<ITypeSymbol>[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            var value = values[i];
            var type = value.IsNull ? null : value.Type ?? GetLiteralType(value.Value, compilation);
            row[i] = new ConstructorRowInference.Value<ITypeSymbol>(type, value.Kind == TypedConstantKind.Array || type is IArrayTypeSymbol);
        }

        return row;
    }

    private static ITypeSymbol? GetLiteralType(object? value, Compilation compilation) => value switch
    {
        int => compilation.GetSpecialType(SpecialType.System_Int32),
        string => compilation.GetSpecialType(SpecialType.System_String),
        bool => compilation.GetSpecialType(SpecialType.System_Boolean),
        double => compilation.GetSpecialType(SpecialType.System_Double),
        float => compilation.GetSpecialType(SpecialType.System_Single),
        long => compilation.GetSpecialType(SpecialType.System_Int64),
        char => compilation.GetSpecialType(SpecialType.System_Char),
        byte => compilation.GetSpecialType(SpecialType.System_Byte),
        decimal => compilation.GetSpecialType(SpecialType.System_Decimal),
        _ => null
    };

    /// <summary>
    /// The constructor a class data row binds to: [TestConstructor], else the first public one the row fits, else
    /// (no row, or none fits) the first public one. Mirrors <c>ReflectionGenericTypeResolver.FindRowConstructor</c>.
    /// </summary>
    private static IMethodSymbol? GetClassRowConstructor(INamedTypeSymbol classSymbol, IReadOnlyList<ConstructorRowInference.Value<ITypeSymbol>>? row, Compilation compilation)
    {
        var constructors = GetRowConstructors(classSymbol);
        if (row is not null)
        {
            var model = new RoslynTypeModel(compilation);
            var result = ConstructorRowInference.Select(model, constructors.Shapes, row, classSymbol.TypeParameters,
                compilation.GetSpecialType(SpecialType.System_Object), model.MayConvertAtRunTime);
            if (result.ConstructorIndex >= 0)
            {
                return constructors.Infos[result.ConstructorIndex];
            }
        }

        var index = ConstructorRowInference.SelectWithoutRow(constructors.Shapes);
        return index >= 0 ? constructors.Infos[index] : null;
    }

    /// <summary>The class row's constructor and the class type arguments it infers through it.</summary>
    private static ConstructorRowInference.Result<ITypeSymbol> SelectClassRowConstructor(INamedTypeSymbol classSymbol,
        IReadOnlyList<ConstructorRowInference.Value<ITypeSymbol>> row, Compilation compilation)
    {
        var model = new RoslynTypeModel(compilation);
        return ConstructorRowInference.Select(model, GetRowConstructors(classSymbol).Shapes, row, classSymbol.TypeParameters,
            compilation.GetSpecialType(SpecialType.System_Object), model.MayConvertAtRunTime);
    }

    /// <summary>
    /// The constructor a class data source's rows are read against (literal values formatted for its parameters, tuple
    /// rows unpacked into them): an own-class [MethodDataSource] uses the constructor its declared row type selects, a
    /// class [Arguments] row the one its values fit, as reflection mode reads them. Otherwise the row-free choice.
    /// <paramref name="classSymbol"/> may be the closed class; constructors keep their declaration order.
    /// </summary>
    private static IMethodSymbol? GetClassSourceConstructor(INamedTypeSymbol classSymbol, AttributeData attribute, TestMethodMetadata testMethod)
    {
        var compilation = testMethod.CompilationContext.Compilation;
        var definition = testMethod.TypeSymbol;
        var index = -1;
        if (GetClassMemberSourceRowType(testMethod, attribute) is { } rowType)
        {
            index = SelectOwnMemberRowConstructor(definition, rowType, compilation).ConstructorIndex;
        }
        else if (attribute.AttributeClass?.Name == "ArgumentsAttribute" && attribute.AttributeClass is { IsGenericType: false }
                 && HasArgumentsArray(attribute) && !IsNullArgumentsArray(attribute))
        {
            index = SelectClassRowConstructor(definition, DescribeRow(attribute.ConstructorArguments[0].Values, compilation), compilation).ConstructorIndex;
        }

        if (index >= 0 && index < classSymbol.InstanceConstructors.Length)
        {
            return classSymbol.InstanceConstructors[index];
        }

        return GetClassRowConstructor(classSymbol);
    }

    /// <summary>
    /// The class types a class-level [MethodDataSource] member's declared rows infer through the constructor they fit
    /// (see <see cref="InferClassTypesFromOwnMemberRowType"/>): a member of the class itself, or of a provider named with
    /// <c>typeof</c>. Null for any other source, or when the rows infer no complete set of class types (#7333, #7369).
    /// </summary>
    private static ITypeSymbol[]? InferClassTypesFromOwnMemberSource(TestMethodMetadata testMethod, AttributeData attribute)
    {
        if (!DataSourceAttributeHelper.IsBuiltIn(attribute.AttributeClass, "MethodDataSourceAttribute")
            || attribute.AttributeClass is not { IsGenericType: false })
        {
            return null;
        }

        return GetClassMemberSourceRowType(testMethod, attribute) is { } rowType
            ? InferClassTypesFromOwnMemberRowType(testMethod.TypeSymbol, rowType, testMethod.CompilationContext.Compilation)
            : null;
    }

    /// <summary>The declared row type of a class-level [MethodDataSource] on the class itself or on a typeof(Provider).</summary>
    private static ITypeSymbol? GetClassMemberSourceRowType(TestMethodMetadata testMethod, AttributeData attribute)
    {
        if (!DataSourceAttributeHelper.IsBuiltIn(attribute.AttributeClass, "MethodDataSourceAttribute")
            || attribute.AttributeClass is not { IsGenericType: false })
        {
            return null;
        }

        var (provider, memberName) = attribute.ConstructorArguments switch
        {
            [{ Value: string name }] => ((ITypeSymbol)testMethod.TypeSymbol, name),
            [{ Value: INamedTypeSymbol type }, { Value: string name }] => (type, name),
            _ => (null!, null!)
        };

        var compilation = testMethod.CompilationContext.Compilation;
        return memberName is not null
               && ResolveMethodDataSourceMember(provider, memberName, attribute, compilation) is { } member
            ? GetMethodDataSourceRowType(member, testMethod.CompilationContext.MethodDataSourceRowTypes, compilation)
            : null;
    }

    /// <summary>
    /// The constructor every class row of <paramref name="entry"/> selects at generation time ([Arguments] rows and
    /// class-level member sources), on the closed class, or null when a row is only known at run time or the rows
    /// select different constructors. The factory then calls it directly instead of choosing again from the closed
    /// parameter types, so instance creation uses the constructor that inferred the types (#7883 review).
    /// </summary>
    private static IMethodSymbol? GetCompileTimeSelectedConstructor(TestMethodMetadata testMethod, IReadOnlyList<ConcreteInstantiation> entries, INamedTypeSymbol constructedType)
    {
        // One factory serves every entry of the concrete class, so all of their rows must select the same constructor.
        IMethodSymbol? shared = null;
        foreach (var entry in entries)
        {
            if (GetCompileTimeSelectedConstructor(testMethod, entry, constructedType) is not { } selected
                || (shared is not null && !SymbolEqualityComparer.Default.Equals(shared, selected)))
            {
                return null;
            }

            shared = selected;
        }

        return shared;
    }

    private static IMethodSymbol? GetCompileTimeSelectedConstructor(TestMethodMetadata testMethod, ConcreteInstantiation entry, INamedTypeSymbol constructedType)
    {
        if (InstanceFactoryGenerator.GetRowDispatchConstructors(constructedType) is null || !entry.HasClassRows)
        {
            return null;
        }

        // Any class data source whose rows are only known at run time may reach this instantiation, so it keeps the
        // run-time choice.
        foreach (var attribute in testMethod.TypeSymbol.GetAttributesIncludingBaseTypes())
        {
            if (DataSourceAttributeHelper.IsDataSourceAttribute(attribute.AttributeClass)
                && !(attribute.AttributeClass?.Name == "ArgumentsAttribute" && attribute.AttributeClass is { IsGenericType: false })
                && GetClassMemberSourceRowType(testMethod, attribute) is null)
            {
                return null;
            }
        }

        var rows = new List<AttributeData>();
        if (entry.SpecificIsClassRow && entry.SpecificArgumentsAttribute is { } specific)
        {
            rows.Add(specific);
        }

        rows.AddRange(entry.AdditionalClassArgumentsAttributes ?? []);
        IMethodSymbol? selected = null;
        foreach (var row in rows)
        {
            var isArguments = row.AttributeClass?.Name == "ArgumentsAttribute" && row.AttributeClass is { IsGenericType: false }
                && HasArgumentsArray(row) && !IsNullArgumentsArray(row);
            var memberRowType = isArguments ? null : GetClassMemberSourceRowType(testMethod, row);
            if (!isArguments && memberRowType is null)
            {
                return null;
            }

            // A value whose run-time type is unknown at generation time (a null literal, or a declared object, interface,
            // abstract or open column) may pick a different constructor at run time, so the run-time choice stays.
            if (isArguments
                    ? row.ConstructorArguments[0].Values.Any(static value => value.IsNull)
                    : (GetTupleElementTypes(memberRowType!) ?? [memberRowType!]).Any(static element =>
                        element.SpecialType == SpecialType.System_Object || element.TypeKind == TypeKind.Interface || element.IsAbstract
                        || CodeGenerationHelpers.ContainsTypeParameter(element)))
            {
                return null;
            }

            var constructor = GetClassSourceConstructor(constructedType, row, testMethod);
            if (constructor is null || (selected is not null && !SymbolEqualityComparer.Default.Equals(selected, constructor)))
            {
                return null;
            }

            selected = constructor;
        }

        return selected;
    }

    private static ConstructorRowInference.Result<ITypeSymbol> SelectOwnMemberRowConstructor(INamedTypeSymbol classSymbol, ITypeSymbol rowType, Compilation compilation)
    {
        var constructors = GetRowConstructors(classSymbol);
        var spreadElements = GetTupleElementTypes(rowType);
        var model = new RoslynTypeModel(compilation);
        return ConstructorRowInference.Select(model, constructors.Shapes, index =>
        {
            var parameterTypes = constructors.Shapes[index].ParameterTypes;
            ITypeSymbol[] elements = parameterTypes.Count == 1 && GetTupleElementTypes(parameterTypes[0]) != null
                ? [rowType]
                : spreadElements ?? [rowType];
            var row = new ConstructorRowInference.Value<ITypeSymbol>[elements.Length];
            for (var i = 0; i < elements.Length; i++)
            {
                // A column declared with the class's own type parameters is open until the class is closed.
                var known = elements[i].SpecialType != SpecialType.System_Object && !CodeGenerationHelpers.ContainsTypeParameter(elements[i]);
                row[i] = new ConstructorRowInference.Value<ITypeSymbol>(known ? elements[i] : null, elements[i] is IArrayTypeSymbol);
            }

            return row;
        }, classSymbol.TypeParameters, objectType: null,
            mayConvert: (from, to) => from.TypeKind == TypeKind.Interface || from.IsAbstract || model.MayConvertAtRunTime(from, to));
    }

    /// <summary>
    /// The class type arguments the declared row type of an own-class [MethodDataSource] member infers. Mirrors
    /// reflection's <c>InferClassTypeArgumentsFromOwnMemberRowType</c>: a tuple row fills a single tuple parameter
    /// whole and otherwise spreads one element per parameter; a declared object element is unknown.
    /// </summary>
    private static ITypeSymbol[]? InferClassTypesFromOwnMemberRowType(INamedTypeSymbol classSymbol, ITypeSymbol rowType, Compilation compilation)
    {
        var result = SelectOwnMemberRowConstructor(classSymbol, rowType, compilation);
        if (!result.IsComplete)
        {
            return null;
        }

        var typeArguments = result.TypeArguments!.Select(static t => t!).ToArray();
        return typeArguments.Any(static t => t.SpecialType == SpecialType.System_Object || CodeGenerationHelpers.ContainsTypeParameter(t))
            ? null
            : typeArguments;
    }
}
