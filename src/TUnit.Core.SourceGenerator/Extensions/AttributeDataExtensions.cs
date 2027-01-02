using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TUnit.Core.SourceGenerator.Helpers;
using TUnit.Core.SourceGenerator.CodeGenerators.Helpers;

namespace TUnit.Core.SourceGenerator.Extensions;

public static class AttributeDataExtensions
{
    /// <summary>
    /// Returns the attribute application syntax, if any, and reports whether its syntax tree belongs to
    /// <paramref name="compilation"/>.
    /// </summary>
    /// <remarks>
    /// On the command line, project references are PE references, so attributes declared in another
    /// project have no <see cref="AttributeData.ApplicationSyntaxReference"/>. In IDE workspaces
    /// (C# DevKit, Visual Studio, Rider) project references are <see cref="CompilationReference"/>s, so
    /// attributes on base types or inherited methods from another project keep a syntax reference into
    /// that project's trees. Passing such a tree to <see cref="Compilation.GetSemanticModel(SyntaxTree, bool)"/>
    /// throws "SyntaxTree is not part of the compilation" and crashes the generator. Foreign syntax is
    /// still safe to read as text (e.g. to preserve numeric literal precision), but callers must obtain
    /// any semantic information from <see cref="AttributeData.ConstructorArguments"/> and
    /// <see cref="AttributeData.NamedArguments"/> instead, exactly as they do for metadata references.
    /// </remarks>
    public static AttributeSyntax? GetApplicationSyntax(this AttributeData attributeData, Compilation compilation, out bool isInCompilation)
    {
        var syntaxReference = attributeData.ApplicationSyntaxReference;

        if (syntaxReference is null)
        {
            isInCompilation = false;
            return null;
        }

        isInCompilation = IsInCompilation(syntaxReference, compilation);
        return syntaxReference.GetSyntax() as AttributeSyntax;
    }

    /// <summary>
    /// Returns the attribute application syntax only when its syntax tree belongs to
    /// <paramref name="compilation"/>; otherwise <see langword="null"/>. See
    /// <see cref="GetApplicationSyntax(AttributeData, Compilation, out bool)"/> for why foreign syntax
    /// must not be used for semantic lookups.
    /// </summary>
    public static AttributeSyntax? GetApplicationSyntaxInCompilation(this AttributeData attributeData, Compilation compilation)
    {
        var syntaxReference = attributeData.ApplicationSyntaxReference;

        if (syntaxReference is null || !IsInCompilation(syntaxReference, compilation))
        {
            return null;
        }

        return syntaxReference.GetSyntax() as AttributeSyntax;
    }

    private static bool IsInCompilation(SyntaxReference syntaxReference, Compilation compilation)
    {
        return compilation.ContainsSyntaxTree(syntaxReference.SyntaxTree);
    }

    public static string? GetFullyQualifiedAttributeTypeName(this AttributeData? attributeData)
    {
        return attributeData?.AttributeClass?.GloballyQualifiedNonGeneric();
    }

    public static bool IsTestAttribute(this AttributeData? attributeData)
    {
        return IsTUnitCoreType(attributeData?.AttributeClass, "TestAttribute", 0);
    }

    internal static bool IsTUnitCoreType(INamedTypeSymbol? type, string name, int arity)
    {
        return type is { ContainingType: null }
            && type.Name == name
            && type.Arity == arity
            && IsTUnitCoreNamespace(type.ContainingNamespace);
    }

    internal static bool IsTUnitCoreNamespace(INamespaceSymbol? namespaceSymbol)
    {
        return namespaceSymbol is
        {
            Name: "Core",
            ContainingNamespace:
            {
                Name: "TUnit",
                ContainingNamespace:
                {
                    IsGlobalNamespace: true
                }
            }
        };
    }

    internal static bool TryGetCategory(this AttributeData attributeData, out string category)
    {
        if (attributeData.AttributeClass?.Name == "CategoryAttribute"
            && attributeData.ConstructorArguments.Length > 0
            && attributeData.ConstructorArguments[0].Value is string value)
        {
            category = value;
            return true;
        }

        category = string.Empty;
        return false;
    }

    internal static bool TryGetProperty(this AttributeData attributeData, out string property)
    {
        if (attributeData.AttributeClass?.Name == "PropertyAttribute"
            && attributeData.ConstructorArguments.Length >= 2
            && attributeData.ConstructorArguments[0].Value is string key
            && attributeData.ConstructorArguments[1].Value is string value)
        {
            property = $"{key}={value}";
            return true;
        }

        property = string.Empty;
        return false;
    }

    internal static bool TryGetRepeatCount(this AttributeData attributeData, out int count)
    {
        if (attributeData.AttributeClass is { } attributeClass
            && attributeClass.Name == "RepeatAttribute"
            && IsTUnitCoreNamespace(attributeClass.ContainingNamespace)
            && attributeData.ConstructorArguments.Length > 0
            && attributeData.ConstructorArguments[0].Value is int value)
        {
            count = value;
            return true;
        }

        count = 0;
        return false;
    }

    internal static bool TryGetDependsOnFilter(this AttributeData attributeData, out string dependency)
    {
        var attrClass = attributeData.AttributeClass;
        if (attrClass == null
            || (attrClass.Name != "DependsOnAttribute"
                && !(attrClass.IsGenericType && attrClass.ConstructedFrom?.Name == "DependsOnAttribute")))
        {
            dependency = string.Empty;
            return false;
        }

        string? className = null;
        string? methodName = null;

        // For generic DependsOnAttribute<T>, get the type argument
        if (attrClass.IsGenericType && attrClass.TypeArguments.Length > 0)
        {
            className = attrClass.TypeArguments[0].Name;
        }

        // Check constructor arguments for class type and method name
        for (var i = 0; i < attributeData.ConstructorArguments.Length; i++)
        {
            var arg = attributeData.ConstructorArguments[i];
            // Skip array arguments (like parameterTypes)
            if (arg.Kind == TypedConstantKind.Array)
            {
                continue;
            }

            if (arg.Value is INamedTypeSymbol typeSymbol)
            {
                className = typeSymbol.Name;
            }
            else if (arg.Value is string strValue)
            {
                methodName = strValue;
            }
        }

        // Format: "ClassName:MethodName", ":MethodName" for same-class, "ClassName:" for all in class
        var formatted = $"{className ?? ""}:{methodName ?? ""}";
        if (formatted == ":")
        {
            dependency = string.Empty;
            return false;
        }

        dependency = formatted;
        return true;
    }

    internal static bool IsTUnitCoreDependsOnAttribute(this AttributeData attributeData)
    {
        return attributeData.AttributeClass is { } attributeClass
            && attributeClass.Name == "DependsOnAttribute"
            && IsTUnitCoreNamespace(attributeClass.ContainingNamespace);
    }

    public static bool IsDataSourceAttribute(this AttributeData? attributeData)
    {
        return DataSourceAttributeHelper.IsDataSourceAttribute(attributeData?.AttributeClass);
    }

    public static bool IsTypedDataSourceAttribute(this AttributeData? attributeData)
    {
        if (attributeData?.AttributeClass == null)
        {
            return false;
        }

        return InterfaceHelper.ImplementsGenericInterface(attributeData.AttributeClass,
            WellKnownFullyQualifiedClassNames.ITypedDataSourceAttribute.WithGlobalPrefix + "<>");
    }

    public static ITypeSymbol? GetTypedDataSourceType(this AttributeData? attributeData)
    {
        if (attributeData?.AttributeClass == null)
        {
            return null;
        }

        var typedInterface = InterfaceHelper.GetGenericInterface(attributeData.AttributeClass,
            WellKnownFullyQualifiedClassNames.ITypedDataSourceAttribute.WithGlobalPrefix + "<>");

        return typedInterface?.TypeArguments.FirstOrDefault();
    }
}
