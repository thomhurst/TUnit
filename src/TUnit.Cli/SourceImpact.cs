using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TUnit.Cli;

// Use a symbol only for a body edit. Signatures, directives, added/deleted methods,
// ambiguous bindings and unsupported languages retain the enclosing project selection.
internal sealed class SourceImpact
{
    public HashSet<string> Changed { get; } = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _calls = [];
    private readonly HashSet<string> _uncertain = [];
    public bool Precise { get; private set; }

    internal static async Task<SourceImpact> ReadAsync(Repository repository, ProjectInfo[] projects, bool semantic)
    {
        var impact = new SourceImpact();
        if (repository.Changes.Length == 0 || repository.Changes.Any(f => !f.EndsWith(".cs", StringComparison.Ordinal) || !File.Exists(f)))
        {
            return impact;
        }

        foreach (var file in repository.Changes)
        {
            string original;
            try
            {
                original = await Repository.GitAsync(repository.Root, "show", $"{repository.MergeBase}:{file}");
            }
            catch (InvalidOperationException)
            {
                return impact;
            }

            if (!impact.Compare(original, await File.ReadAllTextAsync(file)))
            {
                return new SourceImpact();
            }
        }

        impact.Precise = impact.Changed.Count > 0;
        if (semantic && impact.Precise)
        {
            var files = projects.SelectMany(p => p.Sources).Distinct(Repository.PathsComparer)
                .Where(p => p.EndsWith(".cs", StringComparison.Ordinal) && File.Exists(p));
            var trees = files.Select(p => CSharpSyntaxTree.ParseText(File.ReadAllText(p), path: p));
            var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path));
            var compilation = CSharpCompilation.Create("Impact", trees, references);
            foreach (var tree in compilation.SyntaxTrees)
            {
                impact.Index(compilation.GetSemanticModel(tree));
            }
        }

        return impact;
    }

    internal bool Compare(string before, string after)
    {
        var oldRoot = CSharpSyntaxTree.ParseText(before).GetRoot();
        var root = CSharpSyntaxTree.ParseText(after).GetRoot();
        if (root.DescendantNodes().OfType<TypeDeclarationSyntax>().Any(type => type.TypeParameterList != null) ||
            root.ContainsDiagnostics || oldRoot.ContainsDiagnostics || UnsupportedDirectives(root) || UnsupportedDirectives(oldRoot))
        {
            return false;
        }

        var oldMethods = oldRoot.DescendantNodes().OfType<MethodDeclarationSyntax>().ToArray();
        var methods = root.DescendantNodes().OfType<MethodDeclarationSyntax>().ToArray();
        static bool UnsupportedDirectives(SyntaxNode node) => node.ContainsDirectives &&
            node.DescendantTrivia().Any(trivia => trivia.IsDirective &&
                !trivia.IsKind(SyntaxKind.PragmaWarningDirectiveTrivia) && !trivia.IsKind(SyntaxKind.NullableDirectiveTrivia));

        static SyntaxNode WithoutBodies(SyntaxNode node, MethodDeclarationSyntax[] declarations) =>
            node.ReplaceNodes(declarations, static (_, method) =>
                method.WithBody(null).WithExpressionBody(null).WithSemicolonToken(default));

        if (oldMethods.Length != methods.Length ||
            !SyntaxFactory.AreEquivalent(WithoutBodies(oldRoot, oldMethods), WithoutBodies(root, methods)))
        {
            return false;
        }

        for (var i = 0; i < methods.Length; i++)
        {
            if (!SyntaxFactory.AreEquivalent(oldMethods[i], methods[i]))
            {
                var method = methods[i];
                var containers = method.Ancestors().Reverse().Select(n => n switch
                {
                    BaseNamespaceDeclarationSyntax ns => ns.Name.ToString(),
                    TypeDeclarationSyntax type => type.Identifier.ValueText,
                    _ => null
                }).Where(n => n != null);
                Changed.Add(string.Join(".", containers) + "::" + method.Identifier.ValueText);
            }
        }

        return true;
    }

    internal void Index(SemanticModel model)
    {
        foreach (var method in model.SyntaxTree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>())
        {
            if (model.GetDeclaredSymbol(method) is not { } symbol)
            {
                continue;
            }

            var key = Key(symbol);
            if (!_calls.TryGetValue(key, out var calls))
            {
                _calls[key] = calls = [];
            }

            foreach (var invocation in method.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol target ||
                    target.IsAbstract || target.IsVirtual || target.IsOverride || target.ContainingType.TypeKind == TypeKind.Interface)
                {
                    _uncertain.Add(key);
                }
                else if (target.Locations.Any(l => l.IsInSource))
                {
                    calls.Add(Key(target));
                }
            }
        }

        static string Key(IMethodSymbol symbol) => symbol.ContainingType.ToDisplayString() + "::" + symbol.Name;
    }

    public bool? ReachesChange(string method)
    {
        if (_calls.Count == 0)
        {
            return null;
        }

        var seen = new HashSet<string>();
        var pending = new Stack<string>();
        pending.Push(method);
        var unknown = false;
        while (pending.TryPop(out var current))
        {
            if (!seen.Add(current))
            {
                continue;
            }

            if (Changed.Contains(current))
            {
                return true;
            }

            if (!_calls.TryGetValue(current, out var calls) ||
                (calls.Count == 0 && current == method) || _uncertain.Contains(current))
            {
                unknown = true;
            }

            if (calls != null)
            {
                foreach (var call in calls)
                {
                    pending.Push(call);
                }
            }
        }

        return unknown ? null : false;
    }
}
