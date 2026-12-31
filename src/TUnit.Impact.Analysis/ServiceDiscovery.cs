using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TUnit.ImpactAnalysis;

// Inspect literal resource names without executing an AppHost or loading credentials.
// Inferred signals can add tests. They are never evidence for pruning.
internal static class ServiceDiscovery
{
    internal static void Discover(ImpactConfig config, ProjectInfo[] projects)
    {
        foreach (var host in projects.Where(p => p.Packages.Contains("Aspire.Hosting.AppHost")))
        {
            foreach (var file in host.Sources.Where(File.Exists))
            {
                AddHost(config, projects, file, File.ReadAllText(file));
            }
        }
    }

    internal static void AddHost(ImpactConfig config, ProjectInfo[] projects, string path, string source)
    {
        var variables = new Dictionary<string, string>();
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        // Top-level statements share a compilation unit and case sections share a switch.
        static SyntaxNode? Scope(SyntaxNode? node) =>
            node is GlobalStatementSyntax or SwitchSectionSyntax ? node.Parent : node;

        // Local functions can be declared after their calls.
        var functions = root.DescendantNodes().OfType<LocalFunctionStatementSyntax>()
            .ToLookup(f => (Scope(f.Parent), f.Identifier.ValueText));

        foreach (var statement in root.DescendantNodes().OfType<StatementSyntax>()
            .Where(s => s is LocalDeclarationStatementSyntax or ExpressionStatementSyntax))
        {
            string? current = null;
            var variable = statement.DescendantNodes().OfType<VariableDeclaratorSyntax>().FirstOrDefault();
            foreach (var invocation in statement.DescendantNodes().OfType<InvocationExpressionSyntax>().Reverse())
            {
                if (invocation.ArgumentList.Arguments.FirstOrDefault()?.Expression is not { } argument)
                {
                    continue;
                }

                var resource = invocation;
                if (invocation.Expression is IdentifierNameSyntax identifier &&
                    invocation.ArgumentList.Arguments.Count == 1 &&
                    argument is LiteralExpressionSyntax { Token.Value: string })
                {
                    var function = invocation.Ancestors()
                        .Where(scope => scope is BlockSyntax or GlobalStatementSyntax or SwitchSectionSyntax)
                        .SelectMany(scope => functions[(Scope(scope), identifier.Identifier.ValueText)])
                        .FirstOrDefault();
                    if (ForwardedProject(function) is not { } forwarded)
                    {
                        continue;
                    }

                    resource = forwarded;
                }

                if (resource.Expression is not MemberAccessExpressionSyntax access)
                {
                    continue;
                }

                var method = access.Name.Identifier.ValueText;
                if (method is "WithReference" or "WaitFor" or "WaitForCompletion")
                {
                    var receiver = access.Expression;
                    while (receiver is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax previous })
                    {
                        receiver = previous.Expression;
                    }

                    var target = current ?? variables.GetValueOrDefault(receiver.ToString());
                    if (target != null && variables.TryGetValue(argument.ToString(), out var upstream))
                    {
                        Link(target, upstream);
                    }

                    continue;
                }

                if (!method.StartsWith("Add", StringComparison.Ordinal) ||
                    argument is not LiteralExpressionSyntax { Token.Value: string name } ||
                    name.Length == 0 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')))
                {
                    continue;
                }

                if (!config.Components.TryGetValue(name, out var existing))
                {
                    config.InferredComponents.Add(name);
                    existing = new Component();
                }

                var owners = new HashSet<string>(existing.Projects, Repository.PathsComparer);
                if (method is "AddProject" or "AddDotnetProject")
                {
                    if (resource.ArgumentList.Arguments.ElementAtOrDefault(1)?.Expression is LiteralExpressionSyntax { Token.Value: string project })
                    {
                        var relative = Path.GetRelativePath(".", Path.Combine(Path.GetDirectoryName(path)!, project)).Replace('\\', '/');
                        owners.UnionWith(projects.Where(p => Repository.PathsComparer.Equals(p.Path, relative)).Select(p => p.Path));
                    }
                    else if (access.Name is GenericNameSyntax generic)
                    {
                        var type = generic.TypeArgumentList.Arguments.First().ToString().Split('.').Last();
                        owners.UnionWith(projects.Where(p => Path.GetFileNameWithoutExtension(p.Path)
                            .Replace('.', '_').Replace('-', '_') == type).Select(p => p.Path));
                    }
                }

                config.Components[name] = existing with
                {
                    Projects = owners.ToArray(),
                    Files = existing.Files.Append(path).Distinct().ToArray()
                };
                if (current != null || variables.ContainsKey(access.Expression.ToString()))
                {
                    Link(name, current ?? variables[access.Expression.ToString()]);
                }

                current = name;
            }

            if (variable != null && current != null)
            {
                variables[variable.Identifier.ValueText] = current;
            }
        }

        void Link(string target, string dependency)
        {
            var component = config.Components[target];
            config.Components[target] = component with { DependsOn = component.DependsOn.Append(dependency).Distinct().ToArray() };
        }
    }

    private static InvocationExpressionSyntax? ForwardedProject(LocalFunctionStatementSyntax? function)
    {
        if (function?.ParameterList.Parameters is not [var parameter])
        {
            return null;
        }

        var expression = function.ExpressionBody?.Expression;
        if (function.Body?.Statements is [ReturnStatementSyntax result])
        {
            expression = result.Expression;
        }

        return expression is InvocationExpressionSyntax
        {
            Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "AddDotnetProject" },
            ArgumentList.Arguments: [
                { Expression: IdentifierNameSyntax name },
                { Expression: LiteralExpressionSyntax { Token.Value: string } }, ..]
        } project && name.Identifier.ValueText == parameter.Identifier.ValueText ? project : null;
    }

    internal static void AddSignals(HashSet<string> signals, string source)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (invocation.Expression is not MemberAccessExpressionSyntax member)
            {
                continue;
            }

            var method = member.Name.Identifier.ValueText;
            if (method is not ("QueueDeclare" or "QueueDeclareAsync" or "BasicPublish" or "BasicPublishAsync" or
                "BasicConsume" or "BasicConsumeAsync" or "Subscribe" or "Produce" or "ProduceAsync" or
                "CreateSender" or "CreateReceiver" or "ReceiveEndpoint" or "AddQueue" or "AddTopic" or
                "GetDatabase" or "GetCollection" or "ToTable" or "CreateTable" or "DropTable" or "RenameTable" or
                "AddColumn" or "DropColumn" or "AlterColumn" or "MapGet" or "MapPost" or "MapPut" or "MapDelete" or
                "MapPatch" or "MapGroup" or "AddHostedService"))
            {
                continue;
            }

            if (member.Name is GenericNameSyntax generic && method == "AddHostedService")
            {
                signals.Add(generic.TypeArgumentList.Arguments[0].ToString());
            }

            foreach (var arg in invocation.ArgumentList.Arguments)
            {
                if (arg.Expression is LiteralExpressionSyntax { Token.Value: string value } && value.Length > 0 &&
                    !value.Contains("://", StringComparison.Ordinal) && !value.Contains('='))
                {
                    signals.Add(value);
                }
            }
        }
    }
}
