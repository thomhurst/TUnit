using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TUnit.Core.SourceGenerator.CodeGenerators.Helpers;
using TUnit.Core.SourceGenerator.CodeGenerators.Formatting;
using TUnit.Core.SourceGenerator.Extensions;

namespace TUnit.Core.SourceGenerator.CodeGenerators.Writers;

public class AttributeWriter(Compilation compilation)
{
    private const string TUnitRootNamespace = "TUnit";

    // Attribute constructors are C# expressions; reflection names must retain raw identifiers.
    private static readonly SymbolDisplayFormat AttributeTypeFormat =
        DisplayFormats.FullyQualifiedGenericWithGlobalPrefix.WithMiscellaneousOptions(
            DisplayFormats.FullyQualifiedGenericWithGlobalPrefix.MiscellaneousOptions |
            SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);
    private readonly TypedConstantFormatter _typedConstantFormatter = new(compilation);

    private readonly ConcurrentDictionary<AttributeData, string> _attributeObjectInitializerCache = new();
    private readonly ConcurrentDictionary<INamedTypeSymbol, string> _argumentFreeAttributeInitializerCache = new(SymbolEqualityComparer.Default);
    private readonly ConcurrentDictionary<INamedTypeSymbol, bool> _tunitRelatedCache = new(SymbolEqualityComparer.Default);

    // Compilation.GetSemanticModel builds a fresh model (with empty binder caches) on every call.
    // This writer is per-compilation, so share one model per tree across all attribute arguments.
    private readonly ConcurrentDictionary<SyntaxTree, SemanticModel> _semanticModelCache = new();

    /// <summary>
    /// Gets a semantic model for a syntax tree owned by this writer's compilation, reusing one model per tree.
    /// </summary>
    public SemanticModel GetSemanticModel(SyntaxTree syntaxTree)
    {
        if (_semanticModelCache.TryGetValue(syntaxTree, out var semanticModel))
        {
            return semanticModel;
        }

        return _semanticModelCache.GetOrAdd(syntaxTree, tree => compilation.GetSemanticModel(tree));
    }

    /// <summary>
    /// Seeds the semantic-model cache with a model already produced for this compilation, such as the one
    /// <c>ForAttributeWithMetadataName</c> built to find the attributed syntax.
    /// </summary>
    public void RegisterSemanticModel(SemanticModel semanticModel)
    {
        if (ReferenceEquals(semanticModel.Compilation, compilation))
        {
            _semanticModelCache.TryAdd(semanticModel.SyntaxTree, semanticModel);
        }
    }

    internal static bool IsPlainLiteralExpression(ExpressionSyntax expression)
    {
        if (expression is LiteralExpressionSyntax literal)
        {
            return IsPlainLiteralKind(literal.Kind());
        }

        return expression is PrefixUnaryExpressionSyntax unary
            && (unary.IsKind(SyntaxKind.UnaryMinusExpression) || unary.IsKind(SyntaxKind.UnaryPlusExpression))
            && unary.Operand is LiteralExpressionSyntax;
    }

    private static bool IsPlainLiteralKind(SyntaxKind kind) =>
        kind == SyntaxKind.NumericLiteralExpression
        || kind == SyntaxKind.StringLiteralExpression
        || kind == SyntaxKind.CharacterLiteralExpression
        || kind == SyntaxKind.TrueLiteralExpression
        || kind == SyntaxKind.FalseLiteralExpression
        || kind == SyntaxKind.NullLiteralExpression
        || kind == SyntaxKind.DefaultLiteralExpression;

    /// <summary>Whether this attribute is retained in generated test metadata.</summary>
    public bool CanWriteAttribute(AttributeData attributeData) =>
        attributeData.AttributeClass is { } attributeClass
        && IsTUnitRelatedAttribute(attributeClass)
        && !attributeData.ConstructorArguments.Any(arg =>
            arg is { Kind: TypedConstantKind.Type, Value: ITypeSymbol typeSymbol }
            && typeSymbol.IsCompilerGeneratedType());

    public void WriteAttributes(ICodeWriter sourceCodeWriter,
        IEnumerable<AttributeData> attributeDatas)
    {
        var first = true;

        // Filter out attributes that we can write
        foreach (var attributeData in attributeDatas)
        {
            if (!CanWriteAttribute(attributeData))
            {
                continue;
            }

            if (!first)
            {
                sourceCodeWriter.AppendLine(",");
            }

            WriteAttribute(sourceCodeWriter, attributeData);
            first = false;
        }
    }

    public void WriteAttribute(ICodeWriter sourceCodeWriter, AttributeData attributeData)
    {
        if (_attributeObjectInitializerCache.TryGetValue(attributeData, out var cached))
        {
            sourceCodeWriter.Append(cached);
            return;
        }

        if (TryGetParameterlessAttributeInitializer(attributeData, out var parameterlessInitializer))
        {
            sourceCodeWriter.Append(parameterlessInitializer);
            return;
        }

        var syntax = attributeData.GetApplicationSyntaxInCompilation(compilation);
        sourceCodeWriter.Append(GetAttributeObjectInitializer(attributeData, syntax));
    }

    public string GetAttributeObjectInitializer(AttributeData attributeData)
    {
        if (_attributeObjectInitializerCache.TryGetValue(attributeData, out var cached))
        {
            return cached;
        }

        if (TryGetParameterlessAttributeInitializer(attributeData, out var parameterlessInitializer))
        {
            return parameterlessInitializer;
        }

        return GetAttributeObjectInitializer(attributeData, attributeData.GetApplicationSyntaxInCompilation(compilation));
    }

    private bool TryGetParameterlessAttributeInitializer(AttributeData attributeData, out string initializer)
    {
        if (attributeData.AttributeConstructor is { Parameters.IsEmpty: true }
            && attributeData.ConstructorArguments.IsEmpty
            && attributeData.NamedArguments.IsEmpty
            && attributeData.AttributeClass is { } attributeClass)
        {
            if (!_argumentFreeAttributeInitializerCache.TryGetValue(attributeClass, out var cached))
            {
                var sourceCodeWriter = new CodeWriter("", includeHeader: false);
                WriteAttributeWithoutSyntax(sourceCodeWriter, attributeData);
                cached = sourceCodeWriter.ToString();
                _argumentFreeAttributeInitializerCache.TryAdd(attributeClass, cached);
            }

            initializer = cached!;
            _attributeObjectInitializerCache.TryAdd(attributeData, initializer);
            return true;
        }

        initializer = string.Empty;
        return false;
    }

    private string GetAttributeObjectInitializer(AttributeData attributeData, AttributeSyntax? syntax)
    {
        if (_attributeObjectInitializerCache.TryGetValue(attributeData, out var cached))
        {
            return cached;
        }

        if (syntax is null)
        {
            var sourceCodeWriter = new CodeWriter("", includeHeader: false);
            WriteAttributeWithoutSyntax(sourceCodeWriter, attributeData);
            var initializer = sourceCodeWriter.ToString();
            _attributeObjectInitializerCache.TryAdd(attributeData, initializer);
            return initializer;
        }

        // Argument-free applications such as [Test] have the same initializer at every
        // application site. Cache by type so large suites only format it once.
        if (attributeData.AttributeClass is { } attributeClass &&
            syntax.ArgumentList is null or { Arguments.Count: 0 })
        {
            if (!_argumentFreeAttributeInitializerCache.TryGetValue(attributeClass, out var cachedArgumentFree))
            {
                cachedArgumentFree = GetAttributeObjectInitializerInner(attributeData, syntax);
                _argumentFreeAttributeInitializerCache.TryAdd(attributeClass, cachedArgumentFree);
            }

            _attributeObjectInitializerCache.TryAdd(attributeData, cachedArgumentFree);
            return cachedArgumentFree;
        }

        var initializerFromSyntax = GetAttributeObjectInitializerInner(attributeData, syntax);
        _attributeObjectInitializerCache.TryAdd(attributeData, initializerFromSyntax);
        return initializerFromSyntax;
    }

    private string GetAttributeObjectInitializerInner(AttributeData attributeData, AttributeSyntax syntax)
    {
        var sourceCodeWriter = new CodeWriter("", includeHeader: false);

        var arguments = syntax.ArgumentList?.Arguments ?? [];

        var attributeName = attributeData.AttributeClass!.ToDisplayString(AttributeTypeFormat);
        FullyQualifiedWithGlobalPrefixRewriter? rewriter = null;

        sourceCodeWriter.Append($"new {attributeName}(");

        var firstConstructorArgument = true;
        foreach (var argument in arguments)
        {
            if (argument.NameEquals != null)
            {
                continue;
            }

            if (!firstConstructorArgument)
            {
                sourceCodeWriter.Append(", ");
            }

            sourceCodeWriter.Append(FormatConstructorArgument(argument, syntax, ref rewriter));
            firstConstructorArgument = false;
        }

        sourceCodeWriter.Append(")");

        // Only add object initializer if we have regular properties to set
        // Don't include data source properties - they'll be handled by property injection
        var hasProperties = false;
        foreach (var argument in arguments)
        {
            if (argument.NameEquals == null)
            {
                continue;
            }

            if (!hasProperties)
            {
                sourceCodeWriter.AppendLine();
                sourceCodeWriter.Append("{");
                hasProperties = true;
            }

            sourceCodeWriter.Append($"{FormatProperty(argument, syntax, ref rewriter)},");
        }

        if (!hasProperties)
        {
            return sourceCodeWriter.ToString();
        }

        sourceCodeWriter.Append("}");

        return sourceCodeWriter.ToString();
    }

    private string FormatConstructorArgument(
        AttributeArgumentSyntax attributeArgumentSyntax,
        AttributeSyntax attributeSyntax,
        ref FullyQualifiedWithGlobalPrefixRewriter? rewriter)
    {
        var expression = attributeArgumentSyntax.Expression;
        if (IsPlainLiteralExpression(expression))
        {
            return attributeArgumentSyntax.NameColon is not null
                ? $"{attributeArgumentSyntax.NameColon!.Name}: {expression.ToFullString()}"
                : attributeArgumentSyntax.ToFullString();
        }

        rewriter ??= new FullyQualifiedWithGlobalPrefixRewriter(GetSemanticModel(attributeSyntax.SyntaxTree));
        if (attributeArgumentSyntax.NameColon is not null)
        {
            return $"{attributeArgumentSyntax.NameColon!.Name}: {expression.Accept(rewriter)!.ToFullString()}";
        }

        return attributeArgumentSyntax.Accept(rewriter)!.ToFullString();
    }

    private string FormatProperty(
        AttributeArgumentSyntax attributeArgumentSyntax,
        AttributeSyntax attributeSyntax,
        ref FullyQualifiedWithGlobalPrefixRewriter? rewriter)
    {
        var expression = attributeArgumentSyntax.Expression;
        string formattedExpression;
        if (IsPlainLiteralExpression(expression))
        {
            formattedExpression = expression.ToFullString();
        }
        else
        {
            rewriter ??= new FullyQualifiedWithGlobalPrefixRewriter(GetSemanticModel(attributeSyntax.SyntaxTree));
            formattedExpression = expression.Accept(rewriter)!.ToFullString();
        }

        return $"{attributeArgumentSyntax.NameEquals!.Name} = {formattedExpression}";
    }

    public void WriteAttributeWithoutSyntax(ICodeWriter sourceCodeWriter, AttributeData attributeData)
    {
        var attributeName = attributeData.AttributeClass!.ToDisplayString(AttributeTypeFormat);

        // Skip if any constructor arguments contain compiler-generated types
        if (attributeData.ConstructorArguments.Any(arg =>
            arg is { Kind: TypedConstantKind.Type, Value: ITypeSymbol typeSymbol } &&
            typeSymbol.IsCompilerGeneratedType()))
        {
            return;
        }

        var constructorArgs = attributeData.ConstructorArguments.Select(arg => _typedConstantFormatter.FormatForCode(arg));
        var formattedConstructorArgs = string.Join(", ", constructorArgs);

        var namedArgs = attributeData.NamedArguments.Select(arg => $"{arg.Key} = {_typedConstantFormatter.FormatForCode(arg.Value)}");
        var formattedNamedArgs = string.Join(", ", namedArgs);

        sourceCodeWriter.Append($"new {attributeName}({formattedConstructorArgs})");

        // Check if we need to add properties (named arguments only, not data source properties)
        var hasNamedArgs = !string.IsNullOrEmpty(formattedNamedArgs);

        if (!hasNamedArgs)
        {
            return;
        }

        sourceCodeWriter.AppendLine();
        sourceCodeWriter.Append("{");

        if (hasNamedArgs)
        {
            sourceCodeWriter.Append($"{formattedNamedArgs}");
        }

        sourceCodeWriter.Append("}");
    }


    private bool IsTUnitRelatedAttribute(INamedTypeSymbol attributeClass)
    {
        if (_tunitRelatedCache.TryGetValue(attributeClass, out var cached))
        {
            return cached;
        }

        var result = attributeClass.GetSelfAndBaseTypes().Any(IsInTUnitNamespace)
                     || attributeClass.AllInterfaces.Any(IsInTUnitNamespace);

        _tunitRelatedCache[attributeClass] = result;
        return result;
    }

    private static bool IsInTUnitNamespace(INamedTypeSymbol type)
    {
        var ns = type.ContainingNamespace;
        INamespaceSymbol? outermost = null;

        while (ns is { IsGlobalNamespace: false })
        {
            outermost = ns;
            ns = ns.ContainingNamespace;
        }

        return outermost?.Name == TUnitRootNamespace;
    }

}
