using System.Globalization;
using Microsoft.CodeAnalysis;
using TUnit.Core.SourceGenerator.CodeGenerators.Helpers;
using TUnit.Core.SourceGenerator.Extensions;

namespace TUnit.Core.SourceGenerator;

/// <summary>
/// Helper methods for generating C# code strings from Roslyn symbols and metadata.
/// </summary>
internal static class CodeGenerationHelpers
{
    /// <summary>
    /// Generates direct instantiation code for attributes.
    /// </summary>
    public static string GenerateAttributeInstantiation(AttributeData attr)
    {
        var typeName = attr.AttributeClass!.GloballyQualified();
        using var writer = new CodeWriter("", includeHeader: false);
        writer.SetIndentLevel(1);
        writer.Append($"new {typeName}(");

        if (attr.ConstructorArguments.Length > 0)
        {
            var argStrings = attr.ConstructorArguments.Select(arg => TypedConstantParser.GetRawTypedConstantValue(arg));
            writer.AppendJoin(", ", argStrings);
        }

        writer.Append(")");

        if (attr.NamedArguments.Length > 0)
        {
            writer.Append(" { ");
            var namedArgs = attr.NamedArguments.Select(na => $"{na.Key} = {TypedConstantParser.GetRawTypedConstantValue(na.Value)}");
            writer.AppendJoin(", ", namedArgs);
            writer.Append(" }");
        }

        return writer.ToString().Trim();
    }

    /// <summary>
    /// Determines if an attribute should be excluded from metadata.
    /// </summary>
    private static bool IsCompilerGeneratedAttribute(AttributeData attr)
    {
        var fullName = attr.AttributeClass!.GloballyQualified();
        return fullName.StartsWith("System.Runtime.CompilerServices.", StringComparison.Ordinal) ||
               fullName.StartsWith("System.Diagnostics.CodeAnalysis.", StringComparison.Ordinal);
    }

    public static bool ContainsTypeParameter(ITypeSymbol type)
    {
        if (type is ITypeParameterSymbol)
        {
            return true;
        }

        if (type is IArrayTypeSymbol arrayType)
        {
            return ContainsTypeParameter(arrayType.ElementType);
        }

        if (type is INamedTypeSymbol { IsGenericType: true } namedType)
        {
            return namedType.TypeArguments.Any(ContainsTypeParameter)
                || namedType.ContainingType is { } containingType && ContainsTypeParameter(containingType);
        }

        return false;
    }

    /// <summary>
    /// Determines if an attribute is a data source attribute.
    /// </summary>
    private static bool IsDataSourceAttribute(AttributeData attr)
    {
        if (attr.AttributeClass == null)
        {
            return false;
        }

        // Check if the attribute implements IDataSourceAttribute
        return attr.AttributeClass.AllInterfaces.Any(i => i.GloballyQualified() == "global::TUnit.Core.IDataSourceAttribute");
    }

    /// <summary>
    /// Generates all test-related attributes for the TestMetadata.AttributesByType field as a dictionary.
    /// </summary>
    public static string GenerateTestAttributes(IMethodSymbol methodSymbol)
    {
        // Include all attributes from both method and class that might be relevant for test filtering/metadata
        var allAttributes = methodSymbol.GetAttributes()
            .Concat(methodSymbol.ContainingType.GetAttributes())
            .Where(attr => !IsCompilerGeneratedAttribute(attr) && !IsDataSourceAttribute(attr))
            .ToList();

        if (allAttributes.Count == 0)
        {
            return "new global::System.Collections.Generic.Dictionary<global::System.Type, global::System.Collections.Generic.IReadOnlyList<global::System.Attribute>>().AsReadOnly()";
        }

        // Group attributes by type
        var attributesByType = allAttributes
            .GroupBy(attr => attr.AttributeClass?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) ?? "System.Attribute");

        using var writer = new CodeWriter("", includeHeader: false);

        // Generate dictionary initializer
        writer.Append("new global::System.Collections.Generic.Dictionary<global::System.Type, global::System.Collections.Generic.IReadOnlyList<global::System.Attribute>>()");
        writer.AppendLine();
        writer.AppendLine("{");
        writer.Indent();

        foreach (var group in attributesByType)
        {
            var typeString = group.Key;

            writer.Append($"[typeof({typeString})] = new global::System.Attribute[] {{ ");

            var attributeStrings = new List<string>();
            foreach (var attr in group)
            {
                attributeStrings.Add(GenerateAttributeInstantiation(attr));
            }

            writer.AppendJoin(", ", attributeStrings);
            writer.AppendLine(" },");
        }

        writer.Unindent();
        writer.Append("}.AsReadOnly()");

        return writer.ToString().Trim();
    }

    /// <summary>
    /// Generates C# code to create a TypeInfo from an ITypeSymbol.
    /// </summary>
    public static string GenerateTypeInfo(ITypeSymbol typeSymbol)
    {
        if (typeSymbol is ITypeParameterSymbol typeParameter)
        {
            // This is a generic parameter (e.g., T, TKey)
            var position = GetGenericParameterPosition(typeParameter);
            var isMethodParameter = typeParameter.DeclaringMethod != null;
            return $@"new global::TUnit.Core.GenericParameter({position.ToString(CultureInfo.InvariantCulture)}, {(isMethodParameter ? "true" : "false")}, ""{typeParameter.Name}"")";
        }

        if (typeSymbol is INamedTypeSymbol { IsGenericType: true, IsUnboundGenericType: false } namedType)
        {
            // This is a constructed generic type (e.g., List<int>, Dictionary<string, T>)
            // Check if all type arguments are concrete (no generic parameters)
            var hasGenericParameters = ContainsTypeParameter(namedType);

            if (hasGenericParameters)
            {
                // Has generic parameters - use ConstructedGeneric
                // The display format shortens an unbound Nullable<> to "T?", and typeof(T?) does not compile
                // outside T's scope, so spell the open definition out.
                var genericDefType = namedType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
                    ? "typeof(global::System.Nullable<>)"
                    : GetTypeOfExpression(namedType.ConstructUnboundGenericType());
                // Reflection flattens generic arguments from outermost to innermost type.
                var genericArgs = GetAllTypeArguments(namedType).Select(GenerateTypeInfo).ToArray();

                using var writer = new CodeWriter("", includeHeader: false);
                writer.SetIndentLevel(1);
                writer.Append($@"new global::TUnit.Core.ConstructedGeneric({genericDefType}, [{string.Join(", ", genericArgs)}])");
                return writer.ToString().Trim();
            }
            // All type arguments are concrete - this is just a concrete type
            // Fall through to regular typeof() handling
        }

        if (typeSymbol is IArrayTypeSymbol array && ContainsTypeParameter(typeSymbol))
        {
            // Preserve the recursive signature without constructing an open runtime array type: the element
            // description, the rank, and whether a rank-one array is a vector (T[]) or multidimensional (T[*]),
            // which only metadata from other assemblies can declare.
            var arrayTypeInfo = $"new global::TUnit.Core.ArrayType({GenerateTypeInfo(array.ElementType)}, {array.Rank.ToString(CultureInfo.InvariantCulture)})";
            return array is { Rank: 1, IsSZArray: false } ? arrayTypeInfo + " { IsVector = false }" : arrayTypeInfo;
        }

        // Regular concrete type (including fully closed generic types like List<int>)
        var typeOfExpression = GetTypeOfExpression(typeSymbol);
        return $@"new global::TUnit.Core.ConcreteType({typeOfExpression})";
    }

    private static IEnumerable<ITypeSymbol> GetAllTypeArguments(INamedTypeSymbol type)
    {
        if (type.ContainingType is { } containingType)
        {
            foreach (var argument in GetAllTypeArguments(containingType)) yield return argument;
        }
        foreach (var argument in type.TypeArguments) yield return argument;
    }

    /// <summary>
    /// Generates a typeof() expression for the given type symbol.
    /// </summary>
    private static string GetTypeOfExpression(ITypeSymbol typeSymbol)
    {
        // typeof(dynamic) does not compile (CS1962); dynamic is object at runtime.
        var fullyQualifiedName = typeSymbol.TypeKind == TypeKind.Dynamic
            ? "object"
            : typeSymbol.ToDisplayString(DisplayFormats.CSharpType);
        return $"typeof({fullyQualifiedName})";
    }

    private static int GetGenericParameterPosition(ITypeParameterSymbol typeParameter)
    {
        if (typeParameter.DeclaringMethod != null)
        {
            return typeParameter.DeclaringMethod.TypeParameters.IndexOf(typeParameter);
        }
        if (typeParameter.DeclaringType != null)
        {
            // CLR Type.GenericParameterPosition flattens containing type parameters outer-to-inner.
            var offset = 0;
            for (var containing = typeParameter.DeclaringType.ContainingType; containing != null; containing = containing.ContainingType)
            {
                offset += containing.TypeParameters.Length;
            }
            return offset + typeParameter.DeclaringType.TypeParameters.IndexOf(typeParameter);
        }
        return 0;
    }
}
