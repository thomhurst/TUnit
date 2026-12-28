using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TUnit.Analyzers.CodeFixers.Base;
using TUnit.Analyzers.CodeFixers.Base.TwoPhase;
using TUnit.Analyzers.CodeFixers.TwoPhase;
using TUnit.Analyzers.Migrators.Base;

namespace TUnit.Analyzers.CodeFixers;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(MSTestMigrationCodeFixProvider)), Shared]
public class MSTestMigrationCodeFixProvider : BaseMigrationCodeFixProvider
{
    protected override string FrameworkName => "MSTest";
    protected override string DiagnosticId => DiagnosticIds.MSTestMigration;
    protected override string CodeFixTitle => "Convert MSTest code to TUnit";

    protected override MigrationAnalyzer CreateTwoPhaseAnalyzer(SemanticModel semanticModel, Compilation compilation)
    {
        return new MSTestTwoPhaseAnalyzer(semanticModel, compilation);
    }

    protected override CompilationUnitSyntax ApplyTwoPhasePostTransformations(CompilationUnitSyntax compilationUnit)
    {
        // Handle [ExpectedException] attribute conversion - this is a syntax-only transformation
        // that converts [ExpectedException(typeof(T))] to await Assert.ThrowsAsync<T>()
        var expectedExceptionRewriter = new MSTestExpectedExceptionRewriter();
        compilationUnit = (CompilationUnitSyntax)expectedExceptionRewriter.Visit(compilationUnit);

        // Handle lifecycle method transformations - removes TestContext parameter
        var lifecycleRewriter = new MSTestLifecycleRewriter();
        compilationUnit = (CompilationUnitSyntax)lifecycleRewriter.Visit(compilationUnit);

        return compilationUnit;
    }
}

public class MSTestLifecycleRewriter : CSharpSyntaxRewriter
{
    public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax node)
    {
        // Handle ClassInitialize, ClassCleanup, TestInitialize, TestCleanup - remove TestContext parameter where applicable
        // Also check for the converted TUnit attribute names (Before/After with HookType.Class)
        var allAttributes = node.AttributeLists
            .SelectMany(al => al.Attributes)
            .ToList();

        var lifecycleAttributeNames = allAttributes
            .Select(a => MigrationHelpers.GetAttributeName(a))
            .ToList();

        var hasClassLifecycle = lifecycleAttributeNames.Any(name => name is "ClassInitialize" or "ClassCleanup");
        var hasTestLifecycle = lifecycleAttributeNames.Any(name => name is "TestInitialize" or "TestCleanup");

        // Also check for converted TUnit attributes: [Before(HookType.Class)] or [After(HookType.Class)]
        var hasTUnitClassLifecycle = allAttributes.Any(a =>
        {
            var attrName = MigrationHelpers.GetAttributeName(a);
            if (attrName is not ("Before" or "After"))
                return false;

            // Check if it has HookType.Class argument
            return a.ArgumentList?.Arguments.Any(arg =>
                arg.Expression.ToString().Contains("HookType.Class")) == true;
        });

        if (hasClassLifecycle || hasTestLifecycle || hasTUnitClassLifecycle)
        {
            // Remove TestContext parameter if present
            var parameters = node.ParameterList?.Parameters ?? default;
            if (parameters.Count == 1 && parameters[0].Type?.ToString().Contains("TestContext") == true)
            {
                node = node.WithParameterList(SyntaxFactory.ParameterList());
            }

            // Make sure method is public
            if (!node.Modifiers.Any(SyntaxKind.PublicKeyword))
            {
                node = node.AddModifiers(SyntaxFactory.Token(SyntaxKind.PublicKeyword));
            }

            // Make sure ClassInitialize/ClassCleanup are static (and converted TUnit class-level hooks)
            if ((hasClassLifecycle || hasTUnitClassLifecycle) && !node.Modifiers.Any(SyntaxKind.StaticKeyword))
            {
                node = node.AddModifiers(SyntaxFactory.Token(SyntaxKind.StaticKeyword));
            }
        }

        return base.VisitMethodDeclaration(node);
    }
}

/// <summary>
/// Handles [ExpectedException(typeof(T))] attribute conversion by:
/// 1. Removing the attribute
/// 2. Wrapping the method body in Assert.ThrowsAsync&lt;T&gt;()
/// </summary>
public class MSTestExpectedExceptionRewriter : CSharpSyntaxRewriter
{
    public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax node)
    {
        // Find [ExpectedException] attribute
        var expectedExceptionAttr = node.AttributeLists
            .SelectMany(al => al.Attributes)
            .FirstOrDefault(a => MigrationHelpers.GetAttributeName(a) == "ExpectedException");

        if (expectedExceptionAttr == null)
        {
            return base.VisitMethodDeclaration(node);
        }

        // Extract the exception type from typeof(ExceptionType)
        var exceptionType = ExtractExceptionType(expectedExceptionAttr);
        if (exceptionType == null)
        {
            // Can't extract exception type, leave as-is with a TODO comment
            return node;
        }

        // Remove the [ExpectedException] attribute
        var newAttributeLists = RemoveExpectedExceptionAttribute(node.AttributeLists);

        // Wrap the method body in Assert.ThrowsAsync<T>()
        var newBody = WrapBodyInThrowsAsync(node.Body, node.ExpressionBody, exceptionType);

        if (newBody == null)
        {
            return node.WithAttributeLists(SyntaxFactory.List(newAttributeLists));
        }

        var result = node
            .WithAttributeLists(SyntaxFactory.List(newAttributeLists))
            .WithBody(newBody)
            .WithExpressionBody(null)
            .WithSemicolonToken(default);

        // If the method isn't already async, make it async Task
        var isAlreadyAsync = result.Modifiers.Any(m => m.IsKind(SyntaxKind.AsyncKeyword));
        if (!isAlreadyAsync)
        {
            var asyncModifier = SyntaxFactory.Token(SyntaxKind.AsyncKeyword).WithTrailingTrivia(SyntaxFactory.Space);
            var newModifiers = result.Modifiers.Add(asyncModifier);
            result = result.WithModifiers(newModifiers);

            // Change void to Task
            if (result.ReturnType is PredefinedTypeSyntax predefined &&
                predefined.Keyword.IsKind(SyntaxKind.VoidKeyword))
            {
                var taskReturnType = SyntaxFactory.IdentifierName("Task")
                    .WithTrailingTrivia(result.ReturnType.GetTrailingTrivia());
                result = result.WithReturnType(taskReturnType);
            }
        }

        return result;
    }

    private static TypeSyntax? ExtractExceptionType(AttributeSyntax attribute)
    {
        if (attribute.ArgumentList == null || attribute.ArgumentList.Arguments.Count == 0)
        {
            return null;
        }

        var firstArg = attribute.ArgumentList.Arguments[0].Expression;

        // Handle typeof(ExceptionType)
        if (firstArg is TypeOfExpressionSyntax typeOfExpr)
        {
            return typeOfExpr.Type;
        }

        return null;
    }

    private static List<AttributeListSyntax> RemoveExpectedExceptionAttribute(SyntaxList<AttributeListSyntax> attributeLists)
    {
        var result = new List<AttributeListSyntax>();

        foreach (var attrList in attributeLists)
        {
            var remainingAttrs = attrList.Attributes
                .Where(a => MigrationHelpers.GetAttributeName(a) != "ExpectedException")
                .ToList();

            if (remainingAttrs.Count > 0)
            {
                result.Add(attrList.WithAttributes(SyntaxFactory.SeparatedList(remainingAttrs)));
            }
        }

        return result;
    }

    private static BlockSyntax? WrapBodyInThrowsAsync(BlockSyntax? body, ArrowExpressionClauseSyntax? expressionBody, TypeSyntax exceptionType)
    {
        StatementSyntax[] originalStatements;

        if (body != null)
        {
            originalStatements = body.Statements.ToArray();
        }
        else if (expressionBody != null)
        {
            // Convert expression body to a statement
            originalStatements = [SyntaxFactory.ExpressionStatement(expressionBody.Expression)];
        }
        else
        {
            return null;
        }

        // Check if the original statements contain any await expressions
        var hasAwait = originalStatements.Any(s => s.DescendantNodes().OfType<AwaitExpressionSyntax>().Any());

        // Create: await Assert.ThrowsAsync<T>(() => { original statements });
        // or: await Assert.ThrowsAsync<T>(async () => { original statements }); if async
        // Add extra indentation for statements inside the lambda block (4 more spaces)
        var indentedStatements = originalStatements.Select(s =>
        {
            var existingTrivia = s.GetLeadingTrivia();
            var newTrivia = existingTrivia.Add(SyntaxFactory.Whitespace("    "));
            return s.WithLeadingTrivia(newTrivia);
        }).ToArray();
        var lambdaBody = SyntaxFactory.Block(indentedStatements)
            .WithOpenBraceToken(SyntaxFactory.Token(SyntaxKind.OpenBraceToken)
                .WithLeadingTrivia(SyntaxFactory.Whitespace("        "))
                .WithTrailingTrivia(SyntaxFactory.CarriageReturnLineFeed))
            .WithCloseBraceToken(SyntaxFactory.Token(SyntaxKind.CloseBraceToken)
                .WithLeadingTrivia(SyntaxFactory.Whitespace("        ")));
        ParenthesizedLambdaExpressionSyntax lambda;

        lambda = SyntaxFactory.ParenthesizedLambdaExpression(
            SyntaxFactory.ParameterList(),
            lambdaBody
        ).WithArrowToken(SyntaxFactory.Token(SyntaxKind.EqualsGreaterThanToken)
            .WithTrailingTrivia(SyntaxFactory.CarriageReturnLineFeed));

        if (hasAwait)
        {
            // Need async lambda for await expressions
            lambda = lambda.WithAsyncKeyword(SyntaxFactory.Token(SyntaxKind.AsyncKeyword)
                .WithTrailingTrivia(SyntaxFactory.Space));
        }

        var throwsAsyncCall = SyntaxFactory.InvocationExpression(
            SyntaxFactory.MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression,
                SyntaxFactory.IdentifierName("Assert"),
                SyntaxFactory.GenericName("ThrowsAsync")
                    .WithTypeArgumentList(
                        SyntaxFactory.TypeArgumentList(
                            SyntaxFactory.SingletonSeparatedList(exceptionType.WithoutTrivia())
                        )
                    )
            ),
            SyntaxFactory.ArgumentList(
                SyntaxFactory.SingletonSeparatedList(
                    SyntaxFactory.Argument(lambda)
                )
            )
        );

        var awaitExpression = SyntaxFactory.AwaitExpression(throwsAsyncCall);

        var newStatement = SyntaxFactory.ExpressionStatement(awaitExpression)
            .WithLeadingTrivia(SyntaxFactory.TriviaList(
                SyntaxFactory.Whitespace("        ")))
            .WithTrailingTrivia(SyntaxFactory.CarriageReturnLineFeed);

        return SyntaxFactory.Block(newStatement)
            .WithOpenBraceToken(SyntaxFactory.Token(SyntaxKind.OpenBraceToken)
                .WithTrailingTrivia(SyntaxFactory.CarriageReturnLineFeed))
            .WithCloseBraceToken(SyntaxFactory.Token(SyntaxKind.CloseBraceToken)
                .WithLeadingTrivia(SyntaxFactory.Whitespace("    ")));
    }
}
