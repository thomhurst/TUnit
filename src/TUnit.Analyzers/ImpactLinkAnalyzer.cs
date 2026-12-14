using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace TUnit.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ImpactLinkAnalyzer : ConcurrentDiagnosticAnalyzer
{
    public static readonly DiagnosticDescriptor InvalidLink = new("TUnit0078", "Invalid Impact link",
        "Invalid Impact link: {0}", "Usage", DiagnosticSeverity.Warning, true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(InvalidLink);

    protected override void InitializeInternal(AnalysisContext context)
    {
        context.RegisterSyntaxNodeAction(Analyze, SyntaxKind.Attribute);
    }

    private static void Analyze(SyntaxNodeAnalysisContext context)
    {
        var attribute = (AttributeSyntax)context.Node;
        if (attribute.ArgumentList is not { Arguments.Count: > 0 } arguments ||
            context.SemanticModel.GetSymbolInfo(attribute, context.CancellationToken).Symbol is not IMethodSymbol ctor ||
            ctor.ContainingNamespace.ToDisplayString() != "TUnit.Core")
        {
            return;
        }

        var name = ctor.ContainingType.Name;
        if (name is not ("CoversAttribute" or "CoversProjectAttribute" or "CoversFilesAttribute" or
            "CoversComponentAttribute" or "CoversResourceAttribute"))
        {
            return;
        }

        var expression = arguments.Arguments[0].Expression;
        if (name == "CoversAttribute")
        {
            var memberFirst = arguments.Arguments[0].NameColon?.Name.Identifier.ValueText == "member";
            if (arguments.Arguments.Count == 2 && arguments.Arguments[memberFirst ? 1 : 0].Expression is TypeOfExpressionSyntax typeOf &&
                context.SemanticModel.GetTypeInfo(typeOf.Type, context.CancellationToken).Type is INamedTypeSymbol type &&
                context.SemanticModel.GetConstantValue(arguments.Arguments[memberFirst ? 0 : 1].Expression, context.CancellationToken).Value is string member)
            {
                for (var current = type; current != null; current = current.BaseType)
                {
                    if (current.GetMembers(member).Length != 0)
                    {
                        return;
                    }
                }

                if (type.TypeKind == TypeKind.Interface && type.AllInterfaces.Any(i => i.GetMembers(member).Length != 0))
                {
                    return;
                }

                Report(arguments.Arguments[memberFirst ? 0 : 1].Expression, "the named member does not exist on this type");
            }

            return;
        }

        if (context.SemanticModel.GetConstantValue(expression, context.CancellationToken) is { HasValue: true } constant)
        {
            if (constant.Value is not string value || string.IsNullOrWhiteSpace(value))
            {
                Report(expression, "a nonempty value is required");
            }
            else if (name is "CoversProjectAttribute" or "CoversFilesAttribute" &&
                     (value.StartsWith("/", StringComparison.Ordinal) || value.Contains('\\') ||
                      value.Contains(':') || value.Split('/').Contains("..")))
            {
                Report(expression, "use a repository-relative path with forward slashes");
            }
        }

        void Report(ExpressionSyntax node, string message) =>
            context.ReportDiagnostic(Diagnostic.Create(InvalidLink, node.GetLocation(), message));
    }
}
