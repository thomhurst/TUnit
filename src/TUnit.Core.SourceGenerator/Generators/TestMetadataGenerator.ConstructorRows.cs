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
        => DescribeParameters(constructor.Parameters, isPublic: constructor.DeclaredAccessibility == Accessibility.Public,
            isTestConstructor: IsTestConstructor(constructor));

    /// <summary>
    /// A test method's data parameters (without injected CancellationTokens) as the shape a row binds to, for inference
    /// through the shared row rules. Mirrors reflection's <c>ReflectionGenericTypeResolver.DescribeDataParameters</c>.
    /// </summary>
    private static ConstructorRowInference.Constructor<ITypeSymbol> DescribeDataParameters(IMethodSymbol method)
        => DescribeParameters(GetDataParameters(method), isPublic: true, isTestConstructor: false);

    private static ConstructorRowInference.Constructor<ITypeSymbol> DescribeParameters(IReadOnlyList<IParameterSymbol> parameters, bool isPublic, bool isTestConstructor)
    {
        var parameterTypes = new ITypeSymbol[parameters.Count];
        var requiredCount = 0;
        for (var i = 0; i < parameters.Count; i++)
        {
            parameterTypes[i] = parameters[i].Type;
            if (!parameters[i].IsOptional && !parameters[i].IsParams)
            {
                requiredCount = i + 1;
            }
        }

        var collectsTrailing = parameters.Count > 0 && parameters[parameters.Count - 1].CollectsTrailingArguments();
        // A trailing array's element type, or a params collection's single type argument (params IEnumerable<T>).
        // The binders pack loose values only into arrays and interfaces an array is assignable to (ConstructorSelector).
        var trailingElement = !collectsTrailing ? null
            : parameterTypes[parameters.Count - 1] switch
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
            isPublic: isPublic,
            isTestConstructor: isTestConstructor,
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
                compilation.GetSpecialType(SpecialType.System_Object));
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
            compilation.GetSpecialType(SpecialType.System_Object));
    }

    /// <summary>
    /// The constructor a class data source's rows are read against (literal values formatted for its parameters, tuple
    /// rows unpacked into them): an own-class [MethodDataSource] uses the constructor its declared row type selects, a
    /// class [Arguments] row the one its values fit, as reflection mode reads them. Otherwise the row-free choice.
    /// <paramref name="classSymbol"/> may be the closed class; constructors keep their declaration order.
    /// </summary>
    private static IMethodSymbol? GetClassSourceConstructor(INamedTypeSymbol classSymbol, AttributeData attribute, TestMethodMetadata testMethod)
        => GetClassSourceConstructor(classSymbol, attribute, testMethod.TypeSymbol, testMethod.CompilationContext);

    private static IMethodSymbol? GetClassSourceConstructor(INamedTypeSymbol classSymbol, AttributeData attribute,
        INamedTypeSymbol definition, CompilationContext compilationContext)
    {
        var compilation = compilationContext.Compilation;
        var index = -1;
        if (GetClassMemberSourceRow(definition, compilationContext, attribute) is { } row)
        {
            index = SelectOwnMemberRowConstructor(definition, row, compilation).ConstructorIndex;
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

        return GetClassMemberSourceRow(testMethod.TypeSymbol, testMethod.CompilationContext, attribute) is { } row
            ? InferClassTypesFromOwnMemberRowType(testMethod.TypeSymbol, row, testMethod.CompilationContext.Compilation)
            : null;
    }

    /// <summary>The declared row type of a class-level [MethodDataSource] on the class itself or on a typeof(Provider).</summary>
    private static DeclaredRowInference.DeclaredRow<ITypeSymbol>? GetClassMemberSourceRow(INamedTypeSymbol definition, CompilationContext compilationContext, AttributeData attribute)
    {
        if (!DataSourceAttributeHelper.IsBuiltIn(attribute.AttributeClass, "MethodDataSourceAttribute")
            || attribute.AttributeClass is not { IsGenericType: false })
        {
            return null;
        }

        var (provider, memberName) = attribute.ConstructorArguments switch
        {
            [{ Value: string name }] => ((ITypeSymbol)definition, name),
            [{ Value: INamedTypeSymbol type }, { Value: string name }] => (type, name),
            _ => (null!, null!)
        };

        var compilation = compilationContext.Compilation;
        return memberName is not null
               && ResolveMethodDataSourceMember(provider, memberName, attribute, compilation) is { } member
            ? GetDeclaredMethodDataSourceRow(member, compilationContext.MethodDataSourceRowTypes, compilation)
            : null;
    }

    private static ConstructorRowInference.Result<ITypeSymbol> SelectOwnMemberRowConstructor(INamedTypeSymbol classSymbol,
        DeclaredRowInference.DeclaredRow<ITypeSymbol> row, Compilation compilation)
        => DeclaredRowInference.Select(new RoslynTypeModel(compilation), GetRowConstructors(classSymbol).Shapes, row,
            classSymbol.TypeParameters, IsUnknownDeclaredType);

    /// <summary>
    /// A declared row column that says nothing about its run-time type: <c>object</c>, or a type naming the class's own
    /// type parameters, which stays open until the class is closed. Mirrors reflection's <c>IsUnknownDeclaredType</c>.
    /// </summary>
    private static bool IsUnknownDeclaredType(ITypeSymbol type)
        => type.SpecialType == SpecialType.System_Object || CodeGenerationHelpers.ContainsTypeParameter(type);

    /// <summary>
    /// The class type arguments the declared row type of an own-class [MethodDataSource] member infers. Mirrors
    /// reflection's <c>InferClassTypeArgumentsFromOwnMemberRowType</c>: a tuple row fills a single tuple parameter
    /// whole and otherwise spreads one element per parameter; a declared object element is unknown.
    /// </summary>
    private static ITypeSymbol[]? InferClassTypesFromOwnMemberRowType(INamedTypeSymbol classSymbol, DeclaredRowInference.DeclaredRow<ITypeSymbol> row, Compilation compilation)
    {
        var result = SelectOwnMemberRowConstructor(classSymbol, row, compilation);
        if (!result.IsComplete)
        {
            return null;
        }

        // A type generated code cannot name (a private nested row type of a base class) closes no instantiation; the
        // member then runs on the explicit or run-time types, as reflection mode applies the same rule (#7543).
        var typeArguments = result.TypeArguments!.Select(static t => t!).ToArray();
        return typeArguments.Any(t => t.SpecialType == SpecialType.System_Object || CodeGenerationHelpers.ContainsTypeParameter(t)
                                      || !IsNameableFromTestAssembly(t, compilation))
            ? null
            : typeArguments;
    }

    /// <summary>Mirrors reflection's <c>IsNameableFromTestAssembly</c>.</summary>
    private static bool IsNameableFromTestAssembly(ITypeSymbol type, Compilation compilation) => type switch
    {
        IArrayTypeSymbol array => IsNameableFromTestAssembly(array.ElementType, compilation),
        INamedTypeSymbol named => compilation.IsSymbolAccessibleWithin(named.OriginalDefinition, compilation.Assembly)
                                  && named.TypeArguments.All(argument => IsNameableFromTestAssembly(argument, compilation)),
        _ => true
    };
}
