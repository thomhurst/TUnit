using System.Globalization;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TUnit.Analyzers.CodeFixers.Base.TwoPhase;
using TUnit.Analyzers.Migrators.Base;

namespace TUnit.Analyzers.CodeFixers.Base;

public abstract class BaseMigrationCodeFixProvider : CodeFixProvider
{
    protected abstract string FrameworkName { get; }

    /// <summary>
    /// The fixable diagnostic ID. Implementations MUST return a <see cref="DiagnosticIds"/> constant,
    /// never <c>Rules.X.Id</c> — see <see cref="DiagnosticIds"/> remarks (issue #6157).
    /// </summary>
    protected abstract string DiagnosticId { get; }

    protected abstract string CodeFixTitle { get; }
    
    protected abstract MigrationAnalyzer CreateTwoPhaseAnalyzer(SemanticModel semanticModel, Compilation compilation);

    public sealed override ImmutableArray<string> FixableDiagnosticIds =>
        ImmutableArray.Create(DiagnosticId);

    public sealed override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;
    
    public sealed override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        var diagnostic = context.Diagnostics.First();

        context.RegisterCodeFix(
            CodeAction.Create(
                title: CodeFixTitle,
                createChangedDocument: c => ConvertCodeAsync(context.Document, root, c),
                equivalenceKey: CodeFixTitle),
            diagnostic);
    }
    
    protected async Task<Document> ConvertCodeAsync(Document document, SyntaxNode? root, CancellationToken cancellationToken)
    {
        if (root is not CompilationUnitSyntax compilationUnit)
        {
            return document;
        }

        var semanticModel = await document.GetSemanticModelAsync(cancellationToken);
        if (semanticModel == null)
        {
            return document;
        }

        // Analyze the original tree while the semantic model is still valid.
        var analyzer = CreateTwoPhaseAnalyzer(semanticModel, semanticModel.Compilation);
        var (annotatedRoot, plan) = analyzer.Analyze(compilationUnit);

        // Transform the annotated tree using only syntax.
        var transformer = new MigrationTransformer(plan, FrameworkName);
        var transformedRoot = transformer.Transform(annotatedRoot);

        transformedRoot = ApplyTwoPhasePostTransformations(transformedRoot);

        // Post-transformations can introduce async code that needs additional usings.
        transformedRoot = MigrationHelpers.AddTUnitUsings(transformedRoot);

        // Final cleanup (pure syntax operations)
        transformedRoot = CleanupClassMemberLeadingTrivia(transformedRoot);
        transformedRoot = CleanupEndOfFileTrivia(transformedRoot);
        transformedRoot = NormalizeLineEndings(transformedRoot, compilationUnit);

        // Add TODO comments for any failures
        if (plan.HasFailures)
        {
            transformedRoot = AddFailureTodoComments(transformedRoot, plan);
        }

        return document.WithSyntaxRoot(transformedRoot);
    }

    /// <summary>
    /// Apply framework-specific post-transformations after the main two-phase processing.
    /// These should be pure syntax operations that don't require the semantic model.
    /// Override in derived classes to add framework-specific transformations.
    /// </summary>
    protected virtual CompilationUnitSyntax ApplyTwoPhasePostTransformations(CompilationUnitSyntax compilationUnit)
    {
        return compilationUnit;
    }

    /// <summary>
    /// Adds TODO comments for failures from the two-phase architecture's ConversionPlan.
    /// </summary>
    private static CompilationUnitSyntax AddFailureTodoComments(
        CompilationUnitSyntax root,
        ConversionPlan plan)
    {
        var failureSummary = plan.Failures
            .GroupBy(f => f.Phase)
            .Select(g => $"// TODO: TUnit migration - {g.Key}: {g.Count().ToString(CultureInfo.InvariantCulture)} item(s) could not be converted automatically")
            .ToList();

        if (failureSummary.Count == 0)
        {
            return root;
        }

        var commentTrivia = new List<SyntaxTrivia>
        {
            SyntaxFactory.Comment("// ============================================================"),
            SyntaxFactory.EndOfLine("\n"),
            SyntaxFactory.Comment("// TUnit Migration: Some items require manual attention"),
            SyntaxFactory.EndOfLine("\n")
        };

        foreach (var summary in failureSummary)
        {
            commentTrivia.Add(SyntaxFactory.Comment(summary));
            commentTrivia.Add(SyntaxFactory.EndOfLine("\n"));
        }

        commentTrivia.Add(SyntaxFactory.Comment("// ============================================================"));
        commentTrivia.Add(SyntaxFactory.EndOfLine("\n"));
        commentTrivia.Add(SyntaxFactory.EndOfLine("\n"));

        var existingTrivia = root.GetLeadingTrivia();
        return root.WithLeadingTrivia(SyntaxFactory.TriviaList(commentTrivia).AddRange(existingTrivia));
    }

    /// <summary>
    /// Removes excessive blank lines at the start of class members (after opening brace).
    /// This can occur after removing members like ITestOutputHelper fields/properties.
    /// Preserves preprocessor directives (#region, #if, #endif, etc.) and associated comments.
    /// </summary>
    protected static CompilationUnitSyntax CleanupClassMemberLeadingTrivia(CompilationUnitSyntax root)
    {
        var currentRoot = root;

        // Use a while loop to re-query after each modification.
        // This is necessary because ReplaceNode returns a new tree, and node references
        // from the original tree won't match nodes in the new tree.
        ClassDeclarationSyntax? classToFix;
        while ((classToFix = FindClassWithExcessiveLeadingTrivia(currentRoot)) != null)
        {
            var firstMember = classToFix.Members.First();
            var leadingTrivia = firstMember.GetLeadingTrivia();

            // Build the new trivia list, preserving preprocessor directives and their context
            var triviaToKeep = new List<SyntaxTrivia>();
            var consecutiveNewlines = 0;
            var lastWasPreprocessorOrComment = false;

            foreach (var trivia in leadingTrivia)
            {
                // Always preserve preprocessor directives
                if (IsPreprocessorDirective(trivia))
                {
                    triviaToKeep.Add(trivia);
                    consecutiveNewlines = 0;
                    lastWasPreprocessorOrComment = true;
                    continue;
                }

                // Always preserve comments
                if (trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) ||
                    trivia.IsKind(SyntaxKind.MultiLineCommentTrivia) ||
                    trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia) ||
                    trivia.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia))
                {
                    triviaToKeep.Add(trivia);
                    consecutiveNewlines = 0;
                    lastWasPreprocessorOrComment = true;
                    continue;
                }

                // Preserve whitespace (indentation)
                if (trivia.IsKind(SyntaxKind.WhitespaceTrivia))
                {
                    triviaToKeep.Add(trivia);
                    continue;
                }

                // Handle newlines: allow one newline after preprocessor/comment, remove excessive newlines
                if (trivia.IsKind(SyntaxKind.EndOfLineTrivia))
                {
                    consecutiveNewlines++;

                    // Keep the first newline after a preprocessor directive or comment
                    // This ensures proper formatting like:
                    //   #region Test
                    //   [Test]
                    if (lastWasPreprocessorOrComment && consecutiveNewlines == 1)
                    {
                        triviaToKeep.Add(trivia);
                    }
                    // Otherwise skip excessive newlines at the start
                    lastWasPreprocessorOrComment = false;
                    continue;
                }

                // Preserve any other trivia (structured trivia, etc.)
                triviaToKeep.Add(trivia);
                lastWasPreprocessorOrComment = false;
            }

            var newFirstMember = firstMember.WithLeadingTrivia(triviaToKeep);
            var updatedClass = classToFix.ReplaceNode(firstMember, newFirstMember);
            currentRoot = currentRoot.ReplaceNode(classToFix, updatedClass);
        }

        return currentRoot;
    }

    /// <summary>
    /// Checks if a trivia is a preprocessor directive.
    /// </summary>
    private static bool IsPreprocessorDirective(SyntaxTrivia trivia)
    {
        return trivia.IsKind(SyntaxKind.RegionDirectiveTrivia) ||
               trivia.IsKind(SyntaxKind.EndRegionDirectiveTrivia) ||
               trivia.IsKind(SyntaxKind.IfDirectiveTrivia) ||
               trivia.IsKind(SyntaxKind.ElseDirectiveTrivia) ||
               trivia.IsKind(SyntaxKind.ElifDirectiveTrivia) ||
               trivia.IsKind(SyntaxKind.EndIfDirectiveTrivia) ||
               trivia.IsKind(SyntaxKind.DefineDirectiveTrivia) ||
               trivia.IsKind(SyntaxKind.UndefDirectiveTrivia) ||
               trivia.IsKind(SyntaxKind.PragmaWarningDirectiveTrivia) ||
               trivia.IsKind(SyntaxKind.PragmaChecksumDirectiveTrivia) ||
               trivia.IsKind(SyntaxKind.NullableDirectiveTrivia);
    }

    /// <summary>
    /// Finds a class with excessive leading trivia on its first member.
    /// Returns null if no such class exists.
    /// Only considers trivia "excessive" if there are multiple consecutive newlines
    /// without preprocessor directives or comments between them.
    /// </summary>
    private static ClassDeclarationSyntax? FindClassWithExcessiveLeadingTrivia(CompilationUnitSyntax root)
    {
        return root.DescendantNodes()
            .OfType<ClassDeclarationSyntax>()
            .Where(c => c.Members.Any())
            .FirstOrDefault(c =>
            {
                var leadingTrivia = c.Members.First().GetLeadingTrivia();

                // Check for excessive newlines (more than one consecutive newline without meaningful trivia)
                var consecutiveNewlines = 0;
                foreach (var trivia in leadingTrivia)
                {
                    if (trivia.IsKind(SyntaxKind.EndOfLineTrivia))
                    {
                        consecutiveNewlines++;
                        if (consecutiveNewlines > 1)
                        {
                            return true; // Excessive newlines found
                        }
                    }
                    else if (!trivia.IsKind(SyntaxKind.WhitespaceTrivia))
                    {
                        // Non-whitespace, non-newline trivia resets the counter
                        consecutiveNewlines = 0;
                    }
                }

                return false;
            });
    }

    /// <summary>
    /// Removes trailing blank lines at end of file.
    /// Files should end immediately after the closing brace with no trailing newlines.
    /// Preserves a newline when the EndOfFileToken has leading preprocessor directives (e.g., #endif).
    /// </summary>
    protected static CompilationUnitSyntax CleanupEndOfFileTrivia(CompilationUnitSyntax compilationUnit)
    {
        var lastMember = compilationUnit.Members.LastOrDefault();
        if (lastMember != null)
        {
            var trailingTrivia = lastMember.GetTrailingTrivia();
            int newlineCount = trailingTrivia.Count(t => t.IsKind(SyntaxKind.EndOfLineTrivia));

            if (newlineCount > 0)
            {
                // Check if the EndOfFileToken has leading trivia with preprocessor directives
                // (like #endif) or other meaningful content. If so, preserve one trailing newline
                // to separate the last member from the directive.
                var endOfFileLeadingTrivia = compilationUnit.EndOfFileToken.LeadingTrivia;
                var hasContentAfterLastMember = endOfFileLeadingTrivia.Any(t =>
                    !t.IsKind(SyntaxKind.EndOfLineTrivia) &&
                    !t.IsKind(SyntaxKind.WhitespaceTrivia));

                var newTrivia = trailingTrivia
                    .Where(t => !t.IsKind(SyntaxKind.EndOfLineTrivia))
                    .ToList();

                if (hasContentAfterLastMember)
                {
                    newTrivia.Add(SyntaxFactory.EndOfLine("\n"));
                }

                var newLastMember = lastMember.WithTrailingTrivia(newTrivia);
                return compilationUnit.ReplaceNode(lastMember, newLastMember);
            }
        }

        return compilationUnit;
    }

    /// <summary>
    /// Normalizes all line endings in the compilation unit to LF (Unix format) for cross-platform consistency.
    /// This ensures code fixes produce consistent output regardless of the platform or original document's line endings,
    /// preventing test failures between Windows (CRLF) and Unix (LF) systems.
    /// </summary>
    private static CompilationUnitSyntax NormalizeLineEndings(CompilationUnitSyntax compilationUnit, SyntaxNode originalRoot)
    {
        // Always normalize to LF for cross-platform consistency
        // This matches our test infrastructure which also normalizes to LF
        const string targetEol = "\n";

        // Create a rewriter that replaces all EndOfLine trivia with the target line ending
        var rewriter = new LineEndingNormalizer(targetEol);
        return (CompilationUnitSyntax)rewriter.Visit(compilationUnit);
    }

    /// <summary>
    /// Rewrites all EndOfLine trivia to use a consistent line ending style.
    /// </summary>
    private class LineEndingNormalizer(string lineEnding) : CSharpSyntaxRewriter(visitIntoStructuredTrivia: true)
    {
        public override SyntaxTrivia VisitTrivia(SyntaxTrivia trivia)
        {
            if (trivia.IsKind(SyntaxKind.EndOfLineTrivia))
            {
                return SyntaxFactory.EndOfLine(lineEnding);
            }

            return base.VisitTrivia(trivia);
        }
    }
}
