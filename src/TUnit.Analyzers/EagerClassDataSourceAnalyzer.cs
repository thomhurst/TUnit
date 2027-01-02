using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace TUnit.Analyzers;

/// <summary>
/// Reports <c>Eager = true</c> where it does nothing: on a class data source that shares none of its instances.
/// The generic attributes share no structs, because every test gets a copy.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class EagerClassDataSourceAnalyzer : ConcurrentDiagnosticAnalyzer
{
    // SharedType.None is the default, and the first member of the enum.
    private const int SharedTypeNone = 0;

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(Rules.EagerWithoutSharing);

    protected override void InitializeInternal(AnalysisContext context)
    {
        context.RegisterSyntaxNodeAction(Analyze, SyntaxKind.Attribute);
    }

    private static void Analyze(SyntaxNodeAnalysisContext context)
    {
        var attribute = (AttributeSyntax) context.Node;

        // Cheap syntax check first: few attributes set Eager.
        if (attribute.ArgumentList?.Arguments.FirstOrDefault(x => x.NameEquals?.Name.Identifier.ValueText == "Eager") is not { } eager ||
            context.SemanticModel.GetConstantValue(eager.Expression, context.CancellationToken).Value is not true ||
            context.SemanticModel.GetSymbolInfo(attribute, context.CancellationToken).Symbol is not IMethodSymbol constructor ||
            constructor.ContainingType.Name != "ClassDataSourceAttribute" ||
            constructor.ContainingNamespace.ToDisplayString() != "TUnit.Core")
        {
            return;
        }

        var shared = attribute.ArgumentList.Arguments.FirstOrDefault(x => x.NameEquals?.Name.Identifier.ValueText == "Shared");

        if (shared is not null && !SharesNothing(shared.Expression, constructor.ContainingType.TypeArguments, context))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(Rules.EagerWithoutSharing, eager.GetLocation()));
    }

    private static bool SharesNothing(ExpressionSyntax expression, ImmutableArray<ITypeSymbol> types, SyntaxNodeAnalysisContext context)
    {
        var elements = expression switch
        {
            CollectionExpressionSyntax collection => collection.Elements.Select(x => (x as ExpressionElementSyntax)?.Expression),
            ArrayCreationExpressionSyntax { Initializer: { } initializer } => initializer.Expressions,
            ImplicitArrayCreationExpressionSyntax array => array.Initializer.Expressions,
            _ => [expression]
        };

        // Anything this cannot evaluate might share, so it is not reported.
        return elements.Select((x, i) => IsCopied(i) || (x is not null &&
            context.SemanticModel.GetConstantValue(x, context.CancellationToken).Value is SharedTypeNone)).All(x => x);

        bool IsCopied(int index) => index < types.Length && types[index].IsValueType;
    }
}
