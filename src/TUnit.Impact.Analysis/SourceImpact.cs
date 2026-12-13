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

    internal static async Task<SourceImpact> ReadAsync(Repository repository)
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

    internal sealed record CallIndex(Dictionary<string, HashSet<string>> Calls, HashSet<string> Uncertain);

    internal CallIndex Snapshot() => new(_calls, _uncertain);

    internal void Merge(CallIndex index)
    {
        foreach (var (key, targets) in index.Calls)
        {
            Calls(key).UnionWith(targets);
        }

        _uncertain.UnionWith(index.Uncertain);
    }

    private HashSet<string> Calls(string key)
    {
        if (!_calls.TryGetValue(key, out var calls))
        {
            _calls.Add(key, calls = []);
        }

        return calls;
    }

    internal void Index(SemanticModel model, CancellationToken token = default)
    {
        var root = model.SyntaxTree.GetRoot(token);
        foreach (var member in root.DescendantNodes().Where(m => m is BaseMethodDeclarationSyntax
                     or BasePropertyDeclarationSyntax or AccessorDeclarationSyntax))
        {
            token.ThrowIfCancellationRequested();
            if (model.GetDeclaredSymbol(member, token) is not { ContainingType: { } type } symbol)
            {
                continue;
            }

            var key = Key(symbol);
            var calls = Calls(key);
            if (symbol is IMethodSymbol method)
            {
                if (method.OverriddenMethod is { } parent)
                {
                    Calls(Key(parent)).Add(key);
                }

                foreach (var contract in type.AllInterfaces)
                {
                    foreach (var candidate in contract.GetMembers(method.Name))
                    {
                        if (SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(candidate), method))
                        {
                            Calls(Key(candidate)).Add(key);
                        }
                    }
                }
            }

            foreach (var expression in member.DescendantNodes(n => n is not AttributeListSyntax).OfType<ExpressionSyntax>())
            {
                if (expression is not (InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax or
                    IdentifierNameSyntax or ElementAccessExpressionSyntax or BinaryExpressionSyntax or
                    PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax or AssignmentExpressionSyntax))
                {
                    continue;
                }

                var referenced = model.GetSymbolInfo(expression, token).Symbol;
                if (referenced is IMethodSymbol { ReducedFrom: { } extension })
                {
                    referenced = extension;
                }

                if (referenced is IMethodSymbol or IPropertySymbol)
                {
                    if (referenced.IsAbstract || referenced.IsVirtual || referenced.IsOverride ||
                        referenced.ContainingType?.TypeKind == TypeKind.Interface ||
                        referenced is IMethodSymbol { MethodKind: MethodKind.DelegateInvoke or MethodKind.LocalFunction })
                    {
                        _uncertain.Add(key);
                    }

                    if (referenced.Locations.Any(l => l.IsInSource))
                    {
                        calls.Add(Key(referenced));
                    }
                    else if (referenced is not IMethodSymbol { MethodKind: MethodKind.BuiltinOperator })
                    {
                        // External methods can invoke callbacks or dispatch through a container.
                        _uncertain.Add(key);
                    }
                }
                else if (expression is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax or ElementAccessExpressionSyntax)
                {
                    _uncertain.Add(key);
                }
            }
        }

        static string Key(ISymbol symbol) => symbol.ContainingType.OriginalDefinition.ToDisplayString() + "::" + symbol.Name;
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
