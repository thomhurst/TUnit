using TUnit.SourceGeneration;
using TUnit.Core.SourceGenerator.Extensions;
using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using TUnit.Assertions.SourceGenerator.Models;

namespace TUnit.Assertions.SourceGenerator.Generators;

/// <summary>
/// Source generator that creates assertion infrastructure from methods decorated with [GenerateAssertion].
/// Generates:
/// - Assertion&lt;T&gt; classes containing the assertion logic
/// - Extension methods on IAssertionSource&lt;T&gt; that construct the assertions
/// </summary>
[Generator]
public sealed class MethodAssertionGenerator : IIncrementalGenerator
{
    public static string BuildAssertion = "MethodAssertionData";
    public const string BuildAssertionGroup = "MethodAssertionGroup";

    private static readonly DiagnosticDescriptor MethodMustBeStaticRule = new DiagnosticDescriptor(
        id: GeneratorDiagnosticIds.AssertionMethodMustBeStatic,
        title: "Method must be static",
        messageFormat: "Method '{0}' decorated with [GenerateAssertion] must be static",
        category: "TUnit.Assertions.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Methods decorated with [GenerateAssertion] must be static to be used in generated assertions.");

    private static readonly DiagnosticDescriptor MethodMustHaveParametersRule = new DiagnosticDescriptor(
        id: GeneratorDiagnosticIds.AssertionMethodMustHaveParameters,
        title: "Method must have at least one parameter",
        messageFormat: "Method '{0}' decorated with [GenerateAssertion] must have at least one parameter (the value to assert)",
        category: "TUnit.Assertions.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Methods decorated with [GenerateAssertion] must have at least one parameter representing the value being asserted.");

    private static readonly DiagnosticDescriptor UnsupportedReturnTypeRule = new DiagnosticDescriptor(
        id: GeneratorDiagnosticIds.AssertionUnsupportedReturnType,
        title: "Unsupported return type",
        messageFormat: "Method '{0}' decorated with [GenerateAssertion] has unsupported return type '{1}'. Supported types are: bool, AssertionResult, AssertionResult<T>, Task<bool>, Task<AssertionResult>, Task<AssertionResult<T>>",
        category: "TUnit.Assertions.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Methods decorated with [GenerateAssertion] must return bool, AssertionResult, Task<bool>, or Task<AssertionResult>.");

    private static readonly DiagnosticDescriptor RefStructRequiresInliningRule = new DiagnosticDescriptor(
        id: GeneratorDiagnosticIds.RefStructRequiresInlining,
        title: "Ref struct parameter requires method body inlining",
        messageFormat: "Method '{0}' has ref struct parameter '{1}' of type '{2}'. Use InlineMethodBody = true and ensure the method has a single-expression or single-return-statement body",
        category: "TUnit.Assertions.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Methods with ref struct parameters (like DefaultInterpolatedStringHandler) require InlineMethodBody = true because ref structs cannot be stored as class fields. The method must have a simple body that can be inlined.");

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        // Find all methods decorated with [GenerateAssertion]
        var assertionMethodsOrDiagnostics = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                "TUnit.Assertions.Attributes.GenerateAssertionAttribute",
                predicate: static (node, _) => node is MethodDeclarationSyntax,
                transform: (ctx, ct) => GetAssertionMethodData(ctx, ct));

        // Split into methods and diagnostics
        var methods = assertionMethodsOrDiagnostics
            .Where(x => x.Data != null)
            .Select((x, _) => x.Data!)
            .WithTrackingName(BuildAssertion);

        var diagnostics = assertionMethodsOrDiagnostics
            .Where(x => x.Diagnostic != null)
            .Select((x, _) => x.Diagnostic!);

        // Report diagnostics. Each one is located in the current compilation's syntax tree so that
        // #pragma and per-file .editorconfig severities still apply; an external-file location
        // has no SourceTree to read them from. Pairing each diagnostic (not the collected array)
        // with the compilation means this output only re-runs while there are diagnostics.
        context.RegisterSourceOutput(diagnostics.Combine(context.CompilationProvider), static (context, data) =>
        {
            context.ReportDiagnostic(data.Left.ToDiagnostic(data.Right));
        });

        // Group methods by containing type so an edit to one type only re-emits that type's file.
        // The grouping itself is cheap; each group compares by value, so unchanged groups stay cached.
        var methodGroups = methods.Collect()
            .SelectMany(static (methods, _) => GroupByContainingType(methods))
            .WithTrackingName(BuildAssertionGroup);

        // Generate assertion classes and extension methods
        context.RegisterSourceOutput(methodGroups, static (context, group) =>
        {
            GenerateAssertions(context, group);
        });
    }

    private static ImmutableArray<ContainingTypeGroup> GroupByContainingType(ImmutableArray<AssertionMethodData> methods)
    {
        if (methods.IsEmpty)
        {
            return ImmutableArray<ContainingTypeGroup>.Empty;
        }

        var builder = ImmutableArray.CreateBuilder<ContainingTypeGroup>();
        foreach (var methodGroup in methods.GroupBy(m => m.Method.ContainingType?.FullContainingType))
        {
            // FullContainingType is the fully qualified name, so every method in the group comes
            // from the same type and carries identical containing-type data; any one can stand in.
            var containingType = methodGroup.First().Method.ContainingType;
            if (containingType == null)
            {
                continue;
            }

            builder.Add(new ContainingTypeGroup(containingType, methodGroup.ToImmutableEquatableArray()));
        }

        return builder.ToImmutable();
    }

    private static (AssertionMethodData? Data, DiagnosticInfo? Diagnostic) GetAssertionMethodData(
        GeneratorAttributeSyntaxContext context,
        CancellationToken cancellationToken)
    {
        if (context.TargetSymbol is not IMethodSymbol methodSymbol)
        {
            return (null, null);
        }

        var location = context.TargetNode.GetLocation();

        // Validate method is static
        if (!methodSymbol.IsStatic)
        {
            var diagnostic = DiagnosticInfo.Create(
                MethodMustBeStaticRule,
                location,
                methodSymbol.Name);
            return (null, diagnostic);
        }

        // Validate method has at least one parameter
        if (methodSymbol.Parameters.Length == 0)
        {
            var diagnostic = DiagnosticInfo.Create(
                MethodMustHaveParametersRule,
                location,
                methodSymbol.Name);
            return (null, diagnostic);
        }

        // Get return type info
        var returnTypeInfo = AnalyzeReturnType(methodSymbol.ReturnType);
        if (returnTypeInfo == null)
        {
            var diagnostic = DiagnosticInfo.Create(
                UnsupportedReturnTypeRule,
                location,
                methodSymbol.Name,
                methodSymbol.ReturnType.ToDisplayString());
            return (null, diagnostic);
        }

        // First parameter is the target type (what becomes IAssertionSource<T>)
        var targetType = methodSymbol.Parameters[0].Type;
        var additionalParameters = methodSymbol.Parameters.Skip(1).Select(p => new ParameterData()
        {
            Name = p.Name,
            Type = p.Type.ToDisplayString(),
            IsRefStruct = IsRefStruct(p.Type),
            IsParams = p.IsParams,
            IsInterpolatedStringHandler = IsInterpolatedStringHandler(p.Type),
            SimpleTypeName = GetSimpleTypeName(p.Type),
            HasExplicitDefaultValue = p.HasExplicitDefaultValue,
            DefaultValueExpression = p.HasExplicitDefaultValue ? DefaultValueFormatter.FormatDefaultValueFullyQualified(p.ExplicitDefaultValue, p.Type) : null,
        }).ToImmutableEquatableArray();

        // Extract custom expectation message and inlining preference if provided
        string? customExpectation = null;
        bool inlineMethodBody = false;
        var attribute = context.Attributes.FirstOrDefault();
        if (attribute != null)
        {
            foreach (var namedArg in attribute.NamedArguments)
            {
                if (namedArg.Key == "ExpectationMessage" && namedArg.Value.Value is string expectation)
                {
                    customExpectation = expectation;
                }
                else if (namedArg.Key == "InlineMethodBody" && namedArg.Value.Value is bool inline)
                {
                    inlineMethodBody = inline;
                }
            }
        }

        // Extract attributes that should be copied to generated code
        // Split into two categories:
        // 1. Suppression attributes (for CheckAsync method - to suppress warnings in generated code)
        // 2. Diagnostic attributes (for extension method - to warn users)
        var suppressionAttributesForCheckAsync = new List<string>();
        var diagnosticAttributesForExtensionMethod = new List<string>();

        foreach (var attr in methodSymbol.GetAttributes())
        {
            var attributeClass = attr.AttributeClass;
            if (attributeClass == null)
                continue;

            var attrNamespace = attributeClass.ContainingNamespace?.ToDisplayString();

            // Forward [Obsolete] / [EditorBrowsable] to the generated extension method so the
            // user-visible API surface carries the same deprecation/visibility decisions as the
            // source-declared method. Without this, [Obsolete] on a [GenerateAssertion] method is
            // a no-op — the source method is internal (file-scoped or hidden inside the assertion
            // class), and only the generated extension is callable by users.
            if (attributeClass.Name == "ObsoleteAttribute" && attrNamespace == "System")
            {
                diagnosticAttributesForExtensionMethod.Add(FormatObsoleteAttribute(attr));
                continue;
            }
            if (attributeClass.Name == "EditorBrowsableAttribute" && attrNamespace == "System.ComponentModel")
            {
                diagnosticAttributesForExtensionMethod.Add(FormatEditorBrowsableAttribute(attr));
                continue;
            }

            if (attrNamespace != "System.Diagnostics.CodeAnalysis")
                continue;

            // Handle UnconditionalSuppressMessage - goes to CheckAsync
            if (attributeClass.Name == "UnconditionalSuppressMessageAttribute" && attr.ConstructorArguments.Length >= 2)
            {
                var category = attr.ConstructorArguments[0].Value.ToInvariantString();
                var checkId = attr.ConstructorArguments[1].Value.ToInvariantString();

                var justification = "";
                foreach (var namedArg in attr.NamedArguments)
                {
                    if (namedArg.Key == "Justification" && namedArg.Value.Value is string j)
                    {
                        justification = $", Justification = {SymbolDisplay.FormatLiteral(j, quote: true)}";
                        break;
                    }
                }

                if (!string.IsNullOrEmpty(category) && !string.IsNullOrEmpty(checkId))
                {
                    suppressionAttributesForCheckAsync.Add($"[System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage({SymbolDisplay.FormatLiteral(category, quote: true)}, {SymbolDisplay.FormatLiteral(checkId, quote: true)}{justification})]");
                }
            }
            // Handle RequiresUnreferencedCode - goes to extension method AND add suppression to CheckAsync
            else if (attributeClass.Name == "RequiresUnreferencedCodeAttribute" && attr.ConstructorArguments.Length >= 1)
            {
                var message = attr.ConstructorArguments[0].Value.ToInvariantString();

                var urlPart = "";
                foreach (var namedArg in attr.NamedArguments)
                {
                    if (namedArg.Key == "Url" && namedArg.Value.Value is string url)
                    {
                        urlPart = $", Url = {SymbolDisplay.FormatLiteral(url, quote: true)}";
                        break;
                    }
                }

                if (!string.IsNullOrEmpty(message))
                {
                    // Add to extension method so users see the warning
                    diagnosticAttributesForExtensionMethod.Add($"[System.Diagnostics.CodeAnalysis.RequiresUnreferencedCode({SymbolDisplay.FormatLiteral(message, quote: true)}{urlPart})]");
                    // Add suppression to CheckAsync to avoid IL2046 (can't override without matching attributes)
                    suppressionAttributesForCheckAsync.Add($"[System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage(\"Trimming\", \"IL2026\", Justification = \"Caller is already warned via RequiresUnreferencedCode on extension method\")]");
                }
            }
            // Handle RequiresDynamicCode - goes to extension method AND add suppression to CheckAsync
            else if (attributeClass.Name == "RequiresDynamicCodeAttribute" && attr.ConstructorArguments.Length >= 1)
            {
                var message = attr.ConstructorArguments[0].Value.ToInvariantString();

                var urlPart = "";
                foreach (var namedArg in attr.NamedArguments)
                {
                    if (namedArg.Key == "Url" && namedArg.Value.Value is string url)
                    {
                        urlPart = $", Url = {SymbolDisplay.FormatLiteral(url, quote: true)}";
                        break;
                    }
                }

                if (!string.IsNullOrEmpty(message))
                {
                    // Add to extension method so users see the warning
                    diagnosticAttributesForExtensionMethod.Add($"[System.Diagnostics.CodeAnalysis.RequiresDynamicCode({SymbolDisplay.FormatLiteral(message, quote: true)}{urlPart})]");
                    // Add suppression to CheckAsync
                    suppressionAttributesForCheckAsync.Add($"[System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage(\"AOT\", \"IL3050\", Justification = \"Caller is already warned via RequiresDynamicCode on extension method\")]");
                }
            }
        }

        // Check if the containing type is file-scoped and extract method body if inlining is requested
        var isFileScoped = IsFileScopedClass(methodSymbol.ContainingType);
        string? methodBody = null;
        SyntaxNode? expressionNode = null;

        if (inlineMethodBody && context.TargetNode is MethodDeclarationSyntax methodSyntax)
        {
            if (methodSyntax.ExpressionBody != null)
            {
                expressionNode = methodSyntax.ExpressionBody.Expression;
                methodBody = expressionNode.ToFullString().Trim();
            }
            else if (methodSyntax.Body != null)
            {
                var statements = methodSyntax.Body.Statements;
                if (statements.Count == 1 && statements[0] is ReturnStatementSyntax returnStatement && returnStatement.Expression != null)
                {
                    expressionNode = returnStatement.Expression;
                    methodBody = expressionNode.ToFullString().Trim();
                }
            }

            // Fully qualify the expression if we have it
            if (expressionNode != null && methodBody != null)
            {
                methodBody = FullyQualifyExpression(methodBody, context.SemanticModel, expressionNode) ?? methodBody;
            }
        }

        // Validate that methods with ref struct parameters have inlined method bodies
        // Ref structs cannot be stored as class fields, so we need to inline the method body
        foreach (var param in additionalParameters)
        {
            if (param.IsRefStruct && string.IsNullOrEmpty(methodBody))
            {
                var diagnostic = DiagnosticInfo.Create(
                    RefStructRequiresInliningRule,
                    location,
                    methodSymbol.Name,
                    param.Name,
                    param.Type);
                return (null, diagnostic);
            }
        }


        ContainingTypeData? containingTypeData = null;

        if (methodSymbol.ContainingSymbol != null)
        {
            containingTypeData = new ContainingTypeData(
                methodSymbol.ContainingType.Name,
                methodSymbol.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                NamespaceHelper.GetNamespaceOrNull(methodSymbol.ContainingType.ContainingNamespace)
            );
        }

        var methodData = new MethodData()
        {
            Name = methodSymbol.Name,
            FirstParamName = methodSymbol.Parameters[0].Name,
            GenericTypeParameters = GetGenericTypeParameters(targetType, methodSymbol),
            GenericConstraints = CollectGenericConstraints(methodSymbol),
            MethodCallExpression = BuildMethodCallExpression(methodSymbol, additionalParameters),
            ContainingType = containingTypeData,
            DocumentationId = GetDocumentationId(methodSymbol, cancellationToken),
        };

        // An object target cannot go through the covariant shape: its constraint would be the
        // special class 'object', which C# rejects (CS0702), and a covariant IsTrue would bind to
        // every reference-typed receiver instead of the object-typed one it exists for (#7982).
        var isCovariantCandidate = CovarianceHelper.IsCovariantCandidate(targetType)
            && targetType.SpecialType != SpecialType.System_Object;
        var typeName = targetType.ToDisplayString();

        var targetTypeData = new TargetTypeData()
        {
            TypeName = typeName,
            SimpleTypeName = GetSimpleTypeName(targetType),
            IsNullable = targetType.IsReferenceType ||
                         targetType.NullableAnnotation == NullableAnnotation.Annotated,
            CanBeString = targetType is ITypeParameterSymbol { IsValueType: false }
                || targetType.SpecialType is SpecialType.System_String or SpecialType.System_Object,
            IsCovariantCandidate = isCovariantCandidate,
            ConstraintTypeName = isCovariantCandidate ? CovarianceHelper.GetConstraintTypeName(typeName, targetType) : typeName,
        };

        var data = new AssertionMethodData(
            methodData,
            targetTypeData,
            additionalParameters,
            returnTypeInfo.Value,
            customExpectation,
            isFileScoped,
            methodBody,
            suppressionAttributesForCheckAsync.ToImmutableEquatableArray(),
            diagnosticAttributesForExtensionMethod.ToImmutableEquatableArray()
        );

        return (data, null);
    }

    private static bool IsExtensionMethod(IMethodSymbol methodSymbol) =>
        methodSymbol.IsExtensionMethod ||
        (methodSymbol.Parameters.Length > 0 && methodSymbol.Parameters[0].IsThis);

    /// <summary>
    /// The source method's documentation ID as the XML documentation file names it, or null if it has none to share.
    /// </summary>
    private static string? GetDocumentationId(IMethodSymbol methodSymbol, CancellationToken cancellationToken)
    {
        // A package reference does not expose non-public methods, so the cref of a non-public source
        // method would not resolve and the hover would be empty; keep the placeholder. Only the method's
        // own accessibility matters: a public method in an internal, file-local or private nested type
        // still resolves from a package, as pinned by
        // XmlDocsRegressionTests.DocumentedMethodAssertion_InheritdocCrefsResolveFromPackage.
        // The check also runs first, so only public methods pay for reading their documentation.
        if (methodSymbol.DeclaredAccessibility != Accessibility.Public
            || string.IsNullOrWhiteSpace(methodSymbol.GetDocumentationCommentXml(cancellationToken: cancellationToken)))
        {
            return null;
        }

        // The member name exactly as the XML documentation file writes it, which is what an IDE looks up.
        var documentationId = methodSymbol.GetDocumentationCommentId();
        return string.IsNullOrEmpty(documentationId) ? null : documentationId;
    }

    /// <summary>
    /// Escapes the literal text of an interpolated-string body, leaving <c>{expression}</c> holes and
    /// <c>{{</c>/<c>}}</c> brace escapes as written. A hole's format clause is literal text and is escaped too.
    /// </summary>
    private static string EscapeInterpolatedText(string text)
    {
        var result = new StringBuilder(text.Length);
        var literalStart = 0;
        var i = 0;

        while (i < text.Length)
        {
            var c = text[i];
            if (c is '{' or '}' && i + 1 < text.Length && text[i + 1] == c)
            {
                // {{ or }} is already an escaped brace.
                result.Append(EscapeLiteralText(text.Substring(literalStart, i - literalStart)));
                result.Append(c, 2);
                i = literalStart = i + 2;
                continue;
            }

            if (c != '{' || !TryFindHole(text, i + 1, out var formatStart, out var holeEnd))
            {
                i++;
                continue;
            }

            result.Append(EscapeLiteralText(text.Substring(literalStart, i - literalStart)));
            result.Append(text, i, formatStart - i);
            result.Append(EscapeLiteralText(text.Substring(formatStart, holeEnd - formatStart)));
            result.Append('}');
            i = literalStart = holeEnd + 1;
        }

        result.Append(EscapeLiteralText(text.Substring(literalStart)));
        return result.ToString();
    }

    /// <summary>
    /// Finds the hole whose expression starts at <paramref name="start"/>. Roslyn parses the expression, so
    /// every literal form inside it (verbatim, interpolated, raw) ends where the compiler ends it.
    /// <paramref name="formatStart"/> is the start of the format clause (after <c>:</c>), or the closing
    /// <c>}</c> when there is none; <paramref name="holeEnd"/> is the index of that <c>}</c>.
    /// </summary>
    private static bool TryFindHole(string text, int start, out int formatStart, out int holeEnd)
    {
        formatStart = holeEnd = -1;

        var i = SkipExpression(text, start);
        if (i < 0)
        {
            return false;
        }

        if (i < text.Length && text[i] == ',')
        {
            i = SkipExpression(text, i + 1);
            if (i < 0)
            {
                return false;
            }
        }

        if (i < text.Length && text[i] == ':')
        {
            formatStart = i + 1;
            holeEnd = text.IndexOf('}', formatStart);
            return holeEnd >= 0;
        }

        if (i < text.Length && text[i] == '}')
        {
            formatStart = holeEnd = i;
            return true;
        }

        return false;
    }

    /// <summary>The index just past the expression starting at <paramref name="start"/>, or -1 if there is none.</summary>
    private static int SkipExpression(string text, int start)
    {
        var expression = SyntaxFactory.ParseExpression(text, start, consumeFullText: false);
        return expression.IsMissing ? -1 : start + expression.FullSpan.Length;
    }

    private static string EscapeLiteralText(string text)
    {
        var literal = SymbolDisplay.FormatLiteral(text, quote: true);
        return literal.Substring(1, literal.Length - 2);
    }

    private static string FormatObsoleteAttribute(AttributeData attr)
        => TUnit.SourceGen.Shared.AttributeForwardingFormatters.FormatObsolete(attr);

    private static string FormatEditorBrowsableAttribute(AttributeData attr)
        => TUnit.SourceGen.Shared.AttributeForwardingFormatters.FormatEditorBrowsable(attr);

    /// <summary>
    /// Checks if a type is file-scoped (has 'file' accessibility)
    /// File-scoped types have specific metadata that we can check.
    /// </summary>
    private static bool IsFileScopedClass(INamedTypeSymbol typeSymbol)
    {
        // In Roslyn, file-scoped types are marked with a special compiler-generated attribute
        // We can check for this by looking at the type's attributes
        // The safest approach: check if the type is internal and has no public/protected members
        // except the methods marked with [GenerateAssertion]

        // For now, we use a heuristic: if the class is not public and not a known extension class pattern,
        // we treat it as file-scoped for inlining purposes
        if (typeSymbol.DeclaredAccessibility == Accessibility.Public)
        {
            return false;
        }

        // Check if there are file-local modifiers (Roslyn 4.4+)
        // File-scoped types have IsFileLocal property set to true
        // We'll use reflection to check if this property exists and is true
        var isFileLocalProperty = typeSymbol.GetType().GetProperty("IsFileLocal");
        if (isFileLocalProperty != null)
        {
            var isFileLocal = isFileLocalProperty.GetValue(typeSymbol);
            if (isFileLocal is bool fileLocal && fileLocal)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Fully qualifies type names in an expression to make it safe for inlining across namespaces.
    /// Uses the semantic model to resolve all type references.
    /// </summary>
    private static string? FullyQualifyExpression(string expression, SemanticModel semanticModel, SyntaxNode expressionNode)
    {
        try
        {
            var rewriter = new TypeQualifyingRewriter(semanticModel);
            var rewrittenNode = rewriter.Visit(expressionNode);
            return rewrittenNode?.ToFullString().Trim();
        }
        catch
        {
            // If rewriting fails, return the original expression
            return expression;
        }
    }

    /// <summary>
    /// Syntax rewriter that fully qualifies all type references in an expression.
    /// </summary>
    private class TypeQualifyingRewriter : CSharpSyntaxRewriter
    {
        private readonly SemanticModel _semanticModel;

        public TypeQualifyingRewriter(SemanticModel semanticModel)
        {
            _semanticModel = semanticModel;
        }

        public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node)
        {
            var symbolInfo = _semanticModel.GetSymbolInfo(node);
            var symbol = symbolInfo.Symbol;

            // Fully qualify type references, static members, etc.
            if (symbol is INamedTypeSymbol typeSymbol)
            {
                var fullName = typeSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                return SyntaxFactory.ParseExpression(fullName).WithTriviaFrom(node);
            }
            else if (symbol is IFieldSymbol fieldSymbol && fieldSymbol.IsStatic)
            {
                var typeName = fieldSymbol.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                return SyntaxFactory.ParseExpression($"{typeName}.{fieldSymbol.Name}").WithTriviaFrom(node);
            }
            else if (symbol is IPropertySymbol propertySymbol && propertySymbol.IsStatic)
            {
                var typeName = propertySymbol.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                return SyntaxFactory.ParseExpression($"{typeName}.{propertySymbol.Name}").WithTriviaFrom(node);
            }

            return base.VisitIdentifierName(node);
        }

        public override SyntaxNode? VisitMemberAccessExpression(MemberAccessExpressionSyntax node)
        {
            // Check if the left side is a type reference that needs qualification
            var symbolInfo = _semanticModel.GetSymbolInfo(node.Expression);
            var symbol = symbolInfo.Symbol;

            if (symbol is INamedTypeSymbol typeSymbol)
            {
                // Fully qualify the type on the left side
                var fullName = typeSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                var newExpression = SyntaxFactory.ParseExpression(fullName);
                return node.WithExpression(newExpression);
            }

            return base.VisitMemberAccessExpression(node);
        }
    }

    private static ReturnTypeInfo? AnalyzeReturnType(ITypeSymbol returnType)
    {
        // Handle Task<T>
        if (returnType is INamedTypeSymbol namedType)
        {
            if (namedType.Name == "Task" &&
                namedType.ContainingNamespace?.ToDisplayString() == "System.Threading.Tasks")
            {
                if (namedType.TypeArguments.Length == 1)
                {
                    var innerType = namedType.TypeArguments[0];

                    // Task<bool>
                    if (innerType.SpecialType == SpecialType.System_Boolean)
                    {
                        return new ReturnTypeInfo(ReturnTypeKind.TaskBool);
                    }

                    // Task<AssertionResult> (non-generic)
                    if (innerType.Name == "AssertionResult" &&
                        innerType.ContainingNamespace?.ToDisplayString() == "TUnit.Assertions.Core" &&
                        innerType is INamedTypeSymbol { TypeArguments.Length: 0 })
                    {
                        return new ReturnTypeInfo(ReturnTypeKind.TaskAssertionResult);
                    }

                    // Task<AssertionResult<T>>
                    if (innerType is INamedTypeSymbol innerNamed &&
                        innerNamed.Name == "AssertionResult" &&
                        innerNamed.ContainingNamespace?.ToDisplayString() == "TUnit.Assertions.Core" &&
                        innerNamed.TypeArguments.Length == 1)
                    {
                        var resultType = innerNamed.TypeArguments[0].ToDisplayString();
                        return new ReturnTypeInfo(ReturnTypeKind.TaskAssertionResultOfT, resultType, innerNamed.TypeArguments[0].IsValueType);
                    }
                }
            }

            // AssertionResult<T> (generic)
            if (namedType.Name == "AssertionResult" &&
                namedType.ContainingNamespace?.ToDisplayString() == "TUnit.Assertions.Core" &&
                namedType.TypeArguments.Length == 1)
            {
                var resultType = namedType.TypeArguments[0].ToDisplayString();
                return new ReturnTypeInfo(ReturnTypeKind.AssertionResultOfT, resultType, namedType.TypeArguments[0].IsValueType);
            }

            // AssertionResult (non-generic)
            if (namedType.Name == "AssertionResult" &&
                namedType.ContainingNamespace?.ToDisplayString() == "TUnit.Assertions.Core" &&
                namedType.TypeArguments.Length == 0)
            {
                return new ReturnTypeInfo(ReturnTypeKind.AssertionResult);
            }
        }

        // bool
        if (returnType.SpecialType == SpecialType.System_Boolean)
        {
            return new ReturnTypeInfo(ReturnTypeKind.Bool);
        }

        return null;
    }

    private static void GenerateAssertions(
        SourceProductionContext context,
        ContainingTypeGroup group)
    {
        var containingType = group.ContainingType;
        var methodGroup = group.Methods;

        var sourceBuilder = new StringBuilder();
        // Always generate extension methods in TUnit.Assertions.Extensions namespace
        // so they're available via implicit usings in consuming projects
        var namespaceName = "TUnit.Assertions.Extensions";

        // Get the original namespace where the helper methods are defined
        var originalNamespace = containingType.ContainingNamespace;

        // File header
        sourceBuilder.AppendLine("// <auto-generated/>");
        sourceBuilder.AppendLine("#pragma warning disable");
        sourceBuilder.AppendLine("#nullable enable");
        sourceBuilder.AppendLine();
        sourceBuilder.AppendLine("using System;");
        sourceBuilder.AppendLine("using System.Runtime.CompilerServices;");
        sourceBuilder.AppendLine("using System.Threading.Tasks;");
        sourceBuilder.AppendLine("using TUnit.Assertions.Core;");

        // Add using for the original namespace to access helper methods
        if (!string.IsNullOrEmpty(originalNamespace) && originalNamespace != namespaceName)
        {
            sourceBuilder.AppendLine($"using {originalNamespace};");
        }

        sourceBuilder.AppendLine();

        if (!string.IsNullOrEmpty(namespaceName))
        {
            sourceBuilder.AppendLine($"namespace {namespaceName};");
            sourceBuilder.AppendLine();
        }

        // Generate assertion classes
        foreach (var methodData in methodGroup)
        {
            GenerateAssertionClass(sourceBuilder, methodData);
            sourceBuilder.AppendLine();
        }

        // Generate extension methods class
        // For file-scoped types, we can't use partial classes, so create a standalone public class
        // For non-file-scoped types, we use partial classes to combine with the source definition
        var isFileScopedType = methodGroup.Any(m => m.IsFileScoped);

        var extensionClassName = isFileScopedType
            ? $"{containingType.Name}Extensions"  // Standalone class for file-scoped types
            : containingType.Name;                 // Partial class for public types

        var partialModifier = isFileScopedType ? "" : "partial ";
        sourceBuilder.AppendLine($"public static {partialModifier}class {extensionClassName}");
        sourceBuilder.AppendLine("{");

        foreach (var methodData in methodGroup)
        {
            GenerateExtensionMethod(sourceBuilder, methodData);
            sourceBuilder.AppendLine();
        }

        sourceBuilder.AppendLine("}");

        // Add source to compilation
        var fileName = $"{containingType.Name}.GeneratedAssertions.g.cs";
        context.AddSource(fileName, sourceBuilder.ToString());
    }

    private static void GenerateAssertionClass(StringBuilder sb, AssertionMethodData data)
    {
        var className = GenerateClassName(data);
        var targetTypeName = data.TargetType.TypeName;
        var genericParams = data.Method.GenericTypeParameters;
        var genericDeclaration = genericParams.Count > 0 ? $"<{string.Join(", ", genericParams)}>" : "";
        var isNullable = data.TargetType.IsNullable;

        // Collect generic constraints from the method
        var genericConstraints = data.Method.GenericConstraints;

        // Class declaration
        sb.AppendLine($"/// <summary>");
        sb.AppendLine($"/// Generated assertion for {data.Method.Name}");
        sb.AppendLine($"/// </summary>");

        // Add suppression for generic types to avoid trimming warnings
        if (genericParams.Count > 0)
        {
            sb.AppendLine($"[System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage(\"Trimming\", \"IL2091\", Justification = \"Generic type parameter is only used for property access, not instantiation\")]");
        }

        sb.AppendLine($"public sealed class {className}{genericDeclaration} : Assertion<{targetTypeName}>");

        // Apply generic constraints if present
        if (genericConstraints.Count > 0)
        {
            foreach (var constraint in genericConstraints)
            {
                sb.AppendLine($"    {constraint}");
            }
        }

        sb.AppendLine("{");

        if (data.ReturnTypeInfo.Kind is ReturnTypeKind.Bool)
        {
            sb.AppendLine(
                "    private static readonly Task<AssertionResult> _passedTask = Task.FromResult(AssertionResult.Passed);");
            sb.AppendLine();
        }

        // Private fields for additional parameters
        // Note: Ref struct types (like DefaultInterpolatedStringHandler) are stored as string
        foreach (var param in data.AdditionalParameters)
        {
            var fieldType = param.IsRefStruct ? "string" : param.Type;
            sb.AppendLine($"    private readonly {fieldType} _{param.Name};");
        }

        // For terminal assertions (AssertionResult<T>), add field to capture the result value
        var isTerminal = data.ReturnTypeInfo.Kind is ReturnTypeKind.AssertionResultOfT or ReturnTypeKind.TaskAssertionResultOfT;
        if (isTerminal)
        {
            var resultType = data.ReturnTypeInfo.ResultTypeFullName!;
            // A value type keeps its own type: T? on a value type is Nullable<T>, which the awaiter cannot return as T.
            var nullableMarker = data.ReturnTypeInfo.ResultIsValueType ? "" : "?";
            sb.AppendLine($"    private {resultType}{nullableMarker} _result;");
        }

        if (data.AdditionalParameters.Count > 0 || isTerminal)
        {
            sb.AppendLine();
        }

        // Constructor
        // Note: Ref struct parameters are received as string (pre-converted by extension method)
        sb.Append($"    public {className}(AssertionContext<{targetTypeName}> context");
        foreach (var param in data.AdditionalParameters)
        {
            var paramType = param.IsRefStruct ? "string" : param.Type;
            sb.Append($", {paramType} {param.Name}");
        }
        sb.AppendLine(")");
        sb.AppendLine("        : base(context)");
        sb.AppendLine("    {");
        foreach (var param in data.AdditionalParameters)
        {
            sb.AppendLine($"        _{param.Name} = {param.Name};");
        }
        sb.AppendLine("    }");
        sb.AppendLine();

        // CheckAsync method - only async if we need await
        var needsAsync = data.ReturnTypeInfo.Kind is ReturnTypeKind.TaskBool or ReturnTypeKind.TaskAssertionResult or ReturnTypeKind.TaskAssertionResultOfT;
        var asyncKeyword = needsAsync ? "async " : "";

        // Add suppression attributes to CheckAsync method when method body is inlined
        if (!string.IsNullOrEmpty(data.MethodBody) && data.SuppressionAttributesForCheckAsync.Count > 0)
        {
            foreach (var suppressionAttr in data.SuppressionAttributesForCheckAsync)
            {
                sb.AppendLine($"    {suppressionAttr}");
            }
        }

        sb.AppendLine($"    protected override {asyncKeyword}Task<AssertionResult> CheckAsync(EvaluationMetadata<{targetTypeName}> metadata)");
        sb.AppendLine("    {");
        sb.AppendLine("        var value = metadata.Value;");
        sb.AppendLine("        var exception = metadata.Exception;");
        sb.AppendLine();
        sb.AppendLine("        if (exception != null)");
        sb.AppendLine("        {");
        sb.AppendLine($"            return {(needsAsync ? "" : "Task.FromResult(")}AssertionResult.Failed($\"threw {{exception.GetType().FullName}}\", exception){(needsAsync ? "" : ")")};");
        sb.AppendLine("        }");
        sb.AppendLine();

        // Null check for reference types
        if (isNullable)
        {
            sb.AppendLine("        if (value is null)");
            sb.AppendLine("        {");
            sb.AppendLine($"            return {(needsAsync ? "" : "Task.FromResult(")}AssertionResult.Failed(\"Actual value is null\"){(needsAsync ? "" : ")")};");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        // Call the user's method based on return type
        GenerateMethodCall(sb, data);

        sb.AppendLine("    }");
        sb.AppendLine();

        // GetExpectation method
        sb.AppendLine("    protected override string GetExpectation()");
        sb.AppendLine("    {");

        if (!string.IsNullOrEmpty(data.CustomExpectation))
        {
            // Use custom expectation message
            // Replace parameter placeholders like {param} with {_param} (field references)
            // "be positive" and "to be positive" both read "to be positive", as for [AssertionFrom]
            var expectation = data.CustomExpectation!.StartsWith("to ", StringComparison.Ordinal)
                ? data.CustomExpectation
                : $"to {data.CustomExpectation}";
            if (data.AdditionalParameters.Count > 0)
            {
                // Replace each parameter placeholder {paramName} with {_paramName}
                foreach (var param in data.AdditionalParameters)
                {
                    var paramName = param.Name;
                    if (!string.IsNullOrEmpty(paramName))
                    {
                        expectation = expectation.Replace($"{{{paramName}}}", $"{{_{paramName}}}");
                    }
                }
                // Use interpolated string for parameter substitution
                sb.AppendLine($"        return $\"{EscapeInterpolatedText(expectation)}\";");
            }
            else
            {
                // No parameters, just return the literal string
                sb.AppendLine($"        return {SymbolDisplay.FormatLiteral(expectation, quote: true)};");
            }
        }
        else
        {
            // Use default expectation message
            if (data.AdditionalParameters.Count > 0)
            {
                var paramList = string.Join(", ", data.AdditionalParameters.Select(p => $"{{_{p.Name}}}"));
                sb.AppendLine($"        return $\"to satisfy {data.Method.Name}({paramList})\";");
            }
            else
            {
                sb.AppendLine($"        return \"to satisfy {data.Method.Name}\";");
            }
        }

        sb.AppendLine("    }");

        // For terminal assertions, generate GetAwaiter override and helper method
        if (isTerminal)
        {
            var resultType = data.ReturnTypeInfo.ResultTypeFullName!;
            sb.AppendLine();
            sb.AppendLine("    /// <summary>");
            sb.AppendLine("    /// Adds a custom message explaining why this assertion should pass.");
            sb.AppendLine("    /// Awaiting it still returns the result value.");
            sb.AppendLine("    /// </summary>");
            sb.AppendLine($"    public new {className}{genericDeclaration} Because(string message)");
            sb.AppendLine("    {");
            sb.AppendLine("        base.Because(message);");
            sb.AppendLine("        return this;");
            sb.AppendLine("    }");
            sb.AppendLine();
            sb.AppendLine($"    public new System.Runtime.CompilerServices.TaskAwaiter<{resultType}> GetAwaiter()");
            sb.AppendLine("    {");
            sb.AppendLine("        return ExecuteAndReturnResultAsync().GetAwaiter();");
            sb.AppendLine("    }");
            sb.AppendLine();
            sb.AppendLine($"    private async Task<{resultType}> ExecuteAndReturnResultAsync()");
            sb.AppendLine("    {");
            sb.AppendLine("        await AssertAsync();");
            sb.AppendLine("        return _result!;");
            sb.AppendLine("    }");
        }

        sb.AppendLine("}");
    }

    private static void GenerateMethodCall(StringBuilder sb, AssertionMethodData data)
    {
        // If we have a method body available (with fully qualified types), inline it
        // Otherwise, fall back to calling the method (backward compatibility)
        var shouldInline = !string.IsNullOrEmpty(data.MethodBody);
        var methodCall = shouldInline
            ? BuildInlinedExpression(data)
            : data.Method.MethodCallExpression;

        switch (data.ReturnTypeInfo.Kind)
        {
            case ReturnTypeKind.Bool:
                sb.AppendLine($"        var result = {methodCall};");
                sb.AppendLine("        return result");
                sb.AppendLine("            ? _passedTask");
                sb.AppendLine($"            : Task.FromResult(AssertionResult.Failed({GetFoundMessage(data.TargetType)}));");
                break;

            case ReturnTypeKind.AssertionResult:
                sb.AppendLine($"        return Task.FromResult({methodCall});");
                break;

            case ReturnTypeKind.TaskBool:
                sb.AppendLine($"        var result = await {methodCall};");
                sb.AppendLine("        return result");
                sb.AppendLine("            ? AssertionResult.Passed");
                sb.AppendLine($"            : AssertionResult.Failed({GetFoundMessage(data.TargetType)});");
                break;

            case ReturnTypeKind.TaskAssertionResult:
                sb.AppendLine($"        return await {methodCall};");
                break;

            case ReturnTypeKind.AssertionResultOfT:
                sb.AppendLine($"        var typedResult = {methodCall};");
                sb.AppendLine("        if (typedResult.IsPassed)");
                sb.AppendLine("        {");
                sb.AppendLine("            _result = typedResult.Value;");
                sb.AppendLine("        }");
                sb.AppendLine("        return Task.FromResult(typedResult.IsPassed");
                sb.AppendLine("            ? AssertionResult.Passed");
                sb.AppendLine("            : AssertionResult.Failed(typedResult.Message));");
                break;

            case ReturnTypeKind.TaskAssertionResultOfT:
                sb.AppendLine($"        var typedResult = await {methodCall};");
                sb.AppendLine("        if (typedResult.IsPassed)");
                sb.AppendLine("        {");
                sb.AppendLine("            _result = typedResult.Value;");
                sb.AppendLine("        }");
                sb.AppendLine("        return typedResult.IsPassed");
                sb.AppendLine("            ? AssertionResult.Passed");
                sb.AppendLine("            : AssertionResult.Failed(typedResult.Message);");
                break;
        }
    }

    /// <summary>
    /// The generated expression for the failure text. A blank string, which would otherwise show as nothing, gets quotes.
    /// </summary>
    private static string GetFoundMessage(TargetTypeData targetType)
    {
        const string found = "$\"found {value}\"";
        if (!targetType.CanBeString)
        {
            return found;
        }

        // No pattern variable: an inlined method body can have one with the same name
        var foundOrBlank = $"value is string && string.IsNullOrWhiteSpace(value as string) ? $\"found \\\"{{value}}\\\"\" : {found}";
        return targetType.IsNullable ? foundOrBlank : $"value is null ? \"found null\" : {foundOrBlank}";
    }

    /// <summary>
    /// Builds an inlined expression by replacing parameter references in the method body.
    /// For example: "value == true" or "collection.Contains(value)"
    /// </summary>
    private static string BuildInlinedExpression(AssertionMethodData data)
    {
        if (string.IsNullOrEmpty(data.MethodBody))
        {
            // Fallback to method call if body is not available
            return data.Method.MethodCallExpression;
        }

        var inlinedBody = data.MethodBody;

        // Replace first parameter name with "value" (already named value in our context)
        var firstParamName = data.Method.FirstParamName;
        if (firstParamName != "value")
        {
            // Use word boundary replacement to avoid partial matches
            inlinedBody = Regex.Replace(
                inlinedBody,
                $@"\b{Regex.Escape(firstParamName)}\b",
                "value");
        }

        // Replace additional parameter names with their field references (_paramName)
        foreach (var param in data.AdditionalParameters)
        {
            var paramName = param.Name;
            inlinedBody = Regex.Replace(
                inlinedBody,
                $@"\b{Regex.Escape(paramName)}\b",
                $"_{paramName}");
        }

        // For ref struct parameters that have been converted to strings,
        // remove calls to .ToStringAndClear() and .ToString() since the value is already a string
        foreach (var param in data.AdditionalParameters)
        {
            if (param.IsRefStruct)
            {
                var fieldName = $"_{param.Name}";
                // Remove .ToStringAndClear() - the value is already a string
                inlinedBody = Regex.Replace(
                    inlinedBody,
                    $@"{Regex.Escape(fieldName)}\.ToStringAndClear\(\)",
                    fieldName);
                // Remove .ToString() - the value is already a string
                inlinedBody = Regex.Replace(
                    inlinedBody,
                    $@"{Regex.Escape(fieldName)}\.ToString\(\)",
                    fieldName);
            }
        }

        // Add null-forgiving operator for reference types if not already present
        // This is safe because we've already checked for null above
        var isNullable = data.TargetType.IsNullable;
        if (isNullable && !string.IsNullOrEmpty(inlinedBody) && !inlinedBody.StartsWith("value!", StringComparison.Ordinal))
        {
            // Replace null-conditional operators with null-forgiving + regular operators
            // value?.Member becomes value!.Member (safe because we already null-checked)
            inlinedBody = inlinedBody.Replace("value?.", "value!.");
            inlinedBody = inlinedBody.Replace("value?[", "value![");

            // Replace regular member access with null-forgiving operator
            // But only if we haven't already added it via the null-conditional replacement
            if (!inlinedBody.Contains("value!"))
            {
                inlinedBody = inlinedBody.Replace("value.", "value!.");
                inlinedBody = inlinedBody.Replace("value[", "value![");
            }

            // Handle cases like "value == something" - we need to be careful here
            if (!inlinedBody.Contains("value!"))
            {
                // If value is used directly without member access, add ! when first used
                inlinedBody = Regex.Replace(
                    inlinedBody,
                    @"\bvalue\b(?![!\.\?])",
                    "value!",
                    RegexOptions.None,
                    TimeSpan.FromSeconds(1));
            }
        }

        return inlinedBody ?? string.Empty;
    }

    private static string BuildMethodCallExpression(IMethodSymbol method, ImmutableEquatableArray<ParameterData> additionalParameters)
    {
        var containingType = method.ContainingType.ToDisplayString();
        var methodName = method.Name;

        // Build type arguments if the method is generic
        var typeArguments = "";
        if (method is { IsGenericMethod: true, TypeParameters.Length: > 0 })
        {
            var typeParams = string.Join(", ", method.TypeParameters.Select(tp => tp.Name));
            typeArguments = $"<{typeParams}>";
        }

        if (IsExtensionMethod(method))
        {
            // Extension method syntax: value!.MethodName<T1, T2>(params)
            // Use null-forgiving operator since we've already checked for null above
            var paramList = string.Join(", ", additionalParameters.Select(p => $"_{p.Name}"));
            return $"value!.{methodName}{typeArguments}({paramList})";
        }
        else
        {
            // Static method syntax: ContainingType.MethodName<T1, T2>(value, params)
            var allParams = new List<string> { "value" };
            allParams.AddRange(additionalParameters.Select(p => $"_{p.Name}"));
            var paramList = string.Join(", ", allParams);
            return $"{containingType}.{methodName}{typeArguments}({paramList})";
        }
    }

    private static void GenerateExtensionMethod(StringBuilder sb, AssertionMethodData data)
    {
        var className = GenerateClassName(data);
        var targetTypeName = data.TargetType.TypeName;
        var methodName = data.Method.Name;
        var genericParams = data.Method.GenericTypeParameters;
        // Suppress receiver-type covariance when the source method has its own type
        // parameters. With covariance, the extension prepends a TActual parameter so a
        // more-derived static receiver can bind; but the resulting two-parameter signature
        // cannot accept a call site that names the method's own type arguments explicitly
        // (e.g. `.MyMethod<int>(...)`) because C# does not allow partial type-argument
        // specification, so the call fails with CS1929. The dominant call shape supplies
        // the method's own arguments; a more-derived static receiver can upcast.
        var isCovariant = data.TargetType.IsCovariantCandidate && genericParams.Count == 0;

        // Pick a covariant type param name that doesn't collide with existing generic params
        var covariantParam = isCovariant ? CovarianceHelper.GetCovariantTypeParamName(genericParams) : null;

        // Build generic declaration - prepend covariant param for covariant assertions
        var genericDeclaration = isCovariant
            ? genericParams.Count > 0
                ? $"<{covariantParam}, {string.Join(", ", genericParams)}>"
                : $"<{covariantParam}>"
            : genericParams.Count > 0
                ? $"<{string.Join(", ", genericParams)}>"
                : "";

        // For the return type, we only need the method's own generic params (not TActual)
        var returnGenericDeclaration = genericParams.Count > 0 ? $"<{string.Join(", ", genericParams)}>" : "";

        // Collect generic constraints from the method
        var genericConstraints = data.Method.GenericConstraints;

        // XML documentation
        if (data.Method.DocumentationId is { } documentationId)
        {
            // The compiler copies a documentation ID cref without binding it, so overloads, generics
            // and file-local types need no cref syntax. The path drops <returns>, which describes the
            // source method's result, and the <param> of the receiver, which the extension renames to
            // source. A parameter name is an identifier without the verbatim @, so it needs no escaping.
            sb.AppendLine($"    /// <inheritdoc cref=\"{documentationId}\" path=\"/*[not(self::returns) and not(self::param[@name='{data.Method.FirstParamName}'])]\"/>");
        }
        else
        {
            sb.AppendLine("    /// <summary>");
            sb.AppendLine($"    /// Generated extension method for {methodName}");
            sb.AppendLine("    /// </summary>");
        }

        // Add suppression for generic types to avoid trimming warnings
        if (isCovariant || genericParams.Count > 0)
        {
            sb.AppendLine($"    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage(\"Trimming\", \"IL2091\", Justification = \"Generic type parameter is only used for property access, not instantiation\")]");
        }

        // Add diagnostic attributes (RequiresUnreferencedCode, RequiresDynamicCode) to extension method
        if (data.DiagnosticAttributesForExtensionMethod.Count > 0)
        {
            foreach (var diagnosticAttr in data.DiagnosticAttributesForExtensionMethod)
            {
                sb.AppendLine($"    {diagnosticAttr}");
            }
        }

        // Method signature
        sb.Append($"    public static {className}{returnGenericDeclaration} {methodName}{genericDeclaration}(");

        var sourceTypeName = isCovariant ? covariantParam! : targetTypeName;
        sb.Append($"this IAssertionSource<{sourceTypeName}> source");

        // Non-params source parameters first, then their CallerArgumentExpression diagnostic
        // parameters, then any params parameter last. The compiler requires params to be the
        // final entry in the list (CS0231), so the CallerArgumentExpression block must precede
        // it instead of trailing the whole signature.
        foreach (var param in data.AdditionalParameters)
        {
            if (param.IsParams)
            {
                continue;
            }
            sb.Append($", {param.Type} {param.Name}");
            if (param.HasExplicitDefaultValue)
            {
                sb.Append($" = {param.DefaultValueExpression}");
            }
        }

        foreach (var param in data.AdditionalParameters)
        {
            if (param.IsParams)
            {
                continue;
            }
            sb.Append($", [CallerArgumentExpression(nameof({param.Name}))] string? {param.Name}Expression = null");
        }

        foreach (var param in data.AdditionalParameters)
        {
            if (!param.IsParams)
            {
                continue;
            }
            sb.Append($", params {param.Type} {param.Name}");
        }

        sb.AppendLine(")");

        // Apply covariant type constraint
        if (isCovariant)
        {
            sb.AppendLine($"    where {covariantParam} : {data.TargetType.ConstraintTypeName}");
        }

        // Apply generic constraints if present
        if (genericConstraints.Count > 0)
        {
            foreach (var constraint in genericConstraints)
            {
                sb.AppendLine($"    {constraint}");
            }
        }

        sb.AppendLine("    {");

        // Build expression string
        if (data.AdditionalParameters.Count > 0)
        {
            // For params parameters, use parameter name directly (no Expression suffix since we didn't generate it)
            var exprList = string.Join(", ", data.AdditionalParameters.Select(p =>
                p.IsParams ? $"{{{p.Name}}}" : $"{{{p.Name}Expression}}"));
            sb.AppendLine($"        source.Context.ExpressionBuilder.Append($\".{methodName}({exprList})\");");
        }
        else
        {
            sb.AppendLine($"        source.Context.ExpressionBuilder.Append(\".{methodName}()\");");
        }

        // Construct and return assertion
        // Note: Ref struct parameters (like interpolated string handlers) are converted to string
        var contextExpr = isCovariant
            ? CovarianceHelper.GetCovariantContextExpr(targetTypeName)
            : "source.Context";
        sb.Append($"        return new {className}{returnGenericDeclaration}({contextExpr}");
        foreach (var param in data.AdditionalParameters)
        {
            if (param.IsRefStruct)
            {
                // Convert ref struct to string - use ToStringAndClear for interpolated string handlers
                // or ToString() for other ref structs
                var conversion = param.IsInterpolatedStringHandler
                    ? $"{param.Name}.ToStringAndClear()"
                    : $"{param.Name}.ToString()";
                sb.Append($", {conversion}");
            }
            else
            {
                sb.Append($", {param.Name}");
            }
        }
        sb.AppendLine(");");

        sb.AppendLine("    }");
    }

    private static string GenerateClassName(AssertionMethodData data)
    {
        var methodName = data.Method.Name;
        var targetTypeName =data.TargetType.SimpleTypeName;

        if (data.AdditionalParameters.Count == 0)
        {
            return $"{targetTypeName}_{methodName}_Assertion";
        }

        // Include parameter types to distinguish overloads
        var paramTypes = string.Join('_', data.AdditionalParameters.Select(p => p.SimpleTypeName));
        return $"{targetTypeName}_{methodName}_{paramTypes}_Assertion";
    }

    private static ImmutableEquatableArray<string> GetGenericTypeParameters(ITypeSymbol type, IMethodSymbol method)
    {
        // For extension methods, if the method has generic parameters, those define ALL the type parameters
        // (including any used in the target type like Lazy<T> or T[])
        if (method != null && method.IsGenericMethod)
        {
            return method.TypeParameters.Select(t => t.Name).ToImmutableEquatableArray();
        }

        // If the method is not generic, check if the type itself has unbound generic parameters
        if (type is INamedTypeSymbol namedType && namedType.IsGenericType)
        {
            return namedType.TypeArguments
                .OfType<ITypeParameterSymbol>()
                .Select(t => t.Name)
                .ToImmutableEquatableArray();
        }

        return ImmutableEquatableArray.Empty<string>();
    }

    private static string GetSimpleTypeName(ITypeSymbol type)
    {
        // Handle array types: string[] becomes StringArray
        if (type is IArrayTypeSymbol arrayType)
        {
            return $"{GetSimpleTypeName(arrayType.ElementType)}Array";
        }

        // Handle special types first
        var simpleName = type.SpecialType switch
        {
            SpecialType.System_Boolean => "Bool",
            SpecialType.System_Char => "Char",
            SpecialType.System_String => "String",
            SpecialType.System_Int32 => "Int",
            SpecialType.System_Int64 => "Long",
            SpecialType.System_Double => "Double",
            SpecialType.System_Single => "Float",
            SpecialType.System_Decimal => "Decimal",
            _ => type.Name
        };

        // Handle generic types: Lazy<T> becomes LazyT
        if (type is INamedTypeSymbol namedType && namedType.IsGenericType)
        {
            var typeParams = string.Join("", namedType.TypeArguments.Select(t =>
            {
                // For generic type parameters like T, just use the name
                if (t is ITypeParameterSymbol)
                {
                    return t.Name;
                }
                // For concrete types, get their simple name recursively
                return GetSimpleTypeName(t);
            }));
            return $"{simpleName}{typeParams}";
        }

        return simpleName;
    }

    /// <summary>
    /// Collects generic constraints from method type parameters.
    /// Returns a list of constraint strings in the format "where T : constraint1, constraint2"
    /// </summary>
    private static ImmutableEquatableArray<string> CollectGenericConstraints(IMethodSymbol method)
    {
        var constraints = new List<string>();

        if (!method.IsGenericMethod || method.TypeParameters.Length == 0)
        {
            return constraints.ToImmutableEquatableArray();
        }

        foreach (var typeParameter in method.TypeParameters)
        {
            var typeConstraints = new List<string>();

            if (typeParameter.HasReferenceTypeConstraint)
            {
                typeConstraints.Add("class");
            }
            // 'unmanaged' also sets HasValueTypeConstraint; 'struct, unmanaged' is CS0449 (#6471)
            if (typeParameter.HasValueTypeConstraint && !typeParameter.HasUnmanagedTypeConstraint)
            {
                typeConstraints.Add("struct");
            }
            if (typeParameter.HasUnmanagedTypeConstraint)
            {
                typeConstraints.Add("unmanaged");
            }
            if (typeParameter.HasNotNullConstraint)
            {
                typeConstraints.Add("notnull");
            }
            foreach (var constraintType in typeParameter.ConstraintTypes)
            {
                typeConstraints.Add(constraintType.ToDisplayString());
            }
            if (typeParameter.HasConstructorConstraint)
            {
                typeConstraints.Add("new()");
            }

            if (typeConstraints.Count > 0)
            {
                constraints.Add($"where {typeParameter.Name} : {string.Join(", ", typeConstraints)}");
            }
        }

        return constraints.ToImmutableEquatableArray();
    }

    /// <summary>
    /// Checks if a type is a ref struct (ref-like type).
    /// Ref structs cannot be stored as fields in classes.
    /// </summary>
    private static bool IsRefStruct(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol namedType)
        {
            return false;
        }

        // Use reflection to access IsRefLikeType property which may not be available in all Roslyn versions
        var isRefLikeProperty = namedType.GetType().GetProperty("IsRefLikeType");
        if (isRefLikeProperty?.GetValue(namedType) is bool isRefLike && isRefLike)
        {
            return true;
        }

        // Fallback: check for common ref struct types by name
        var typeName = namedType.ToDisplayString();
        if (typeName.StartsWith("System.Span<", StringComparison.Ordinal) ||
            typeName.StartsWith("System.ReadOnlySpan<", StringComparison.Ordinal) ||
            typeName == "System.Runtime.CompilerServices.DefaultInterpolatedStringHandler")
        {
            return true;
        }

        // Check for InterpolatedStringHandlerAttribute on the type
        return namedType.GetAttributes().Any(attr =>
            attr.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.InterpolatedStringHandlerAttribute");
    }

    /// <summary>
    /// Checks if a type is an interpolated string handler (e.g., DefaultInterpolatedStringHandler).
    /// These types need special handling as they should be converted to string.
    /// </summary>
    private static bool IsInterpolatedStringHandler(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol namedType)
        {
            return false;
        }

        // Check for DefaultInterpolatedStringHandler specifically
        var typeName = namedType.ToDisplayString();
        if (typeName == "System.Runtime.CompilerServices.DefaultInterpolatedStringHandler")
        {
            return true;
        }

        // Check for InterpolatedStringHandlerAttribute on the type
        return namedType.GetAttributes().Any(attr =>
            attr.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.InterpolatedStringHandlerAttribute");
    }

    private enum ReturnTypeKind
    {
        Bool,
        AssertionResult,
        TaskBool,
        TaskAssertionResult,
        AssertionResultOfT,
        TaskAssertionResultOfT
    }

    private readonly record struct ReturnTypeInfo(ReturnTypeKind Kind, string? ResultTypeFullName = null, bool ResultIsValueType = false);

    private record AssertionMethodData(
        MethodData Method,
        TargetTypeData TargetType,
        ImmutableEquatableArray<ParameterData> AdditionalParameters,
        ReturnTypeInfo ReturnTypeInfo,
        string? CustomExpectation,
        bool IsFileScoped,
        string? MethodBody,
        ImmutableEquatableArray<string> SuppressionAttributesForCheckAsync,
        ImmutableEquatableArray<string> DiagnosticAttributesForExtensionMethod
    );

    /// <summary>
    /// All [GenerateAssertion] methods of one containing type; emitted as a single file.
    /// </summary>
    private sealed record ContainingTypeGroup(
        ContainingTypeData ContainingType,
        ImmutableEquatableArray<AssertionMethodData> Methods
    );

     private record ContainingTypeData(
        string Name,
        string FullContainingType,
        string? ContainingNamespace
    );

    private record struct TargetTypeData(string TypeName, string SimpleTypeName, bool IsNullable, bool CanBeString, bool IsCovariantCandidate, string ConstraintTypeName);

    private record struct MethodData(
        string Name,
        ContainingTypeData? ContainingType,
        string FirstParamName,
        string MethodCallExpression,
        ImmutableEquatableArray<string> GenericConstraints,
        ImmutableEquatableArray<string> GenericTypeParameters,
        string? DocumentationId
    );

    private record struct ParameterData(
        string Name,
        string Type,
        bool IsRefStruct,
        bool IsParams,
        bool IsInterpolatedStringHandler,
        string SimpleTypeName,
        bool HasExplicitDefaultValue,
        string? DefaultValueExpression
    );
}
