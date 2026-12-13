using Microsoft.Extensions.FileSystemGlobbing;

namespace TUnit.Cli;

internal sealed record ProjectInfo(string Path)
{
    public string Assembly { get; set; } = System.IO.Path.GetFileNameWithoutExtension(Path);
    public HashSet<string> Outputs { get; } = [];
    public HashSet<string> Packages { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Sources { get; } = [];
    public bool TransitivePinning { get; set; }
    public bool IsTest { get; set; }
    public HashSet<string> Inputs { get; } = new(Repository.PathsComparer);
    public HashSet<string> References { get; } = new(Repository.PathsComparer);
}

internal sealed record Component
{
    public string[] Projects { get; init; } = [];
    public string[] Files { get; init; } = [];
    public string[] DependsOn { get; init; } = [];
    public string[] Tests { get; init; } = [];
}

internal sealed record ImpactConfig
{
    public string? AspireManifest { get; init; }
    public Dictionary<string, string[]> Deployments { get; init; } = [];
    public const string FileName = "tunit.impact.json";
    public Dictionary<string, Component> Components { get; init; } = [];
}

internal sealed record Selection(string Project, bool IsTest, string Reason, string[] ExcludedComponents, bool ComponentOnly = false);

internal static class Impact
{
    public static Selection[] Analyze(ProjectInfo[] projects, ImpactConfig config, string[] changes, HashSet<string>? activeComponents = null,
        string? deletedFile = null, HashSet<string>? declaredFiles = null)
    {
        var byPath = projects.ToDictionary(p => p.Path, Repository.PathsComparer);
        var dependents = new Dictionary<string, List<string>>(Repository.PathsComparer);
        var reasons = new Dictionary<string, string>(Repository.PathsComparer);
        var pending = new Queue<string>();
        var links = new Dictionary<string, List<string>>(Repository.PathsComparer);
        var patterns = new Dictionary<string, Matcher>(StringComparer.OrdinalIgnoreCase);

        foreach (var project in projects)
        {
            foreach (var reference in project.References)
            {
                Link(reference, project.Path);
            }
        }

        foreach (var (name, component) in config.Components)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')))
            {
                throw new InvalidDataException($"Invalid component name '{name}'.");
            }

            if (component is null || (component.Projects.Length == 0 && component.Files.Length == 0 && component.DependsOn.Length == 0))
            {
                throw new InvalidDataException($"Component '{name}' needs projects, files or dependencies.");
            }

            var key = ComponentKey(name);
            foreach (var path in component.Projects)
            {
                Link(RequireProject(path).Path, key);
            }

            foreach (var dependency in component.DependsOn)
            {
                if (!config.Components.ContainsKey(dependency))
                {
                    throw new InvalidDataException($"Unknown component '{dependency}' in '{name}'.");
                }

                Link(ComponentKey(dependency), key);
            }

            foreach (var path in component.Tests)
            {
                var test = RequireProject(path);
                test.IsTest = true;
                if (!links.TryGetValue(test.Path, out var names))
                {
                    links[test.Path] = names = [];
                }

                names.Add(name);
            }

            var matcher = new Matcher(OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            foreach (var pattern in component.Files)
            {
                if (string.IsNullOrWhiteSpace(pattern) || Path.IsPathRooted(pattern) || pattern.Split('/').Contains(".."))
                {
                    throw new InvalidDataException($"Expected a repository-relative glob in '{name}'.");
                }

                matcher.AddInclude(pattern);
            }

            patterns.Add(key, matcher);
        }

        if (deletedFile != null)
        {
            return projects.Select(p => new Selection(p.Path, p.IsTest, $"Full run (deleted {deletedFile})", [])).ToArray();
        }

        foreach (var file in changes)
        {
            var matched = declaredFiles?.Contains(file) == true;
            foreach (var project in projects)
            {
                if (project.Inputs.Contains(file) || Repository.PathsComparer.Equals(project.Path, file))
                {
                    Select(project.Path, file);
                    matched = true;
                }
            }

            foreach (var (key, matcher) in patterns)
            {
                if (matcher.Match(file).HasMatches)
                {
                    Select(key, file);
                    matched = true;
                }
            }

            // A changed graph or unowned file can invalidate otherwise precise links.
            if (!matched || file == ImpactConfig.FileName || Repository.IsProject(file) ||
                Path.GetExtension(file).ToLowerInvariant() is ".props" or ".targets" ||
                Path.GetFileName(file).ToLowerInvariant() is "global.json" or "nuget.config")
            {
                return projects.Select(p => new Selection(p.Path, p.IsTest, $"Full run ({file})", [])).ToArray();
            }
        }

        while (pending.TryDequeue(out var node))
        {
            if (dependents.TryGetValue(node, out var consumers))
            {
                foreach (var consumer in consumers)
                {
                    Select(consumer, $"{reasons[node]} -> {node}");
                }
            }
        }

        foreach (var name in config.Components.Keys.Where(n => reasons.ContainsKey(ComponentKey(n))))
        {
            activeComponents?.Add(name);
        }

        var result = new List<Selection>();
        foreach (var project in projects)
        {
            // An ordinary build dependency or a change to the tests always wins over a partial selection.
            if (reasons.TryGetValue(project.Path, out var reason))
            {
                result.Add(new Selection(project.Path, project.IsTest, reason, []));
            }
            else if (links.TryGetValue(project.Path, out var names))
            {
                var active = names.Where(n => reasons.ContainsKey(ComponentKey(n))).ToArray();
                if (active.Length > 0)
                {
                    var explanation = string.Join(", ", active.Select(n => $"{reasons[ComponentKey(n)]} -> component {n}"));
                    result.Add(new Selection(project.Path, true, explanation, names.Except(active, StringComparer.OrdinalIgnoreCase).ToArray(), ComponentOnly: true));
                }
            }
        }

        return result.ToArray();

        static string ComponentKey(string name) => $"component:{name}";
        ProjectInfo RequireProject(string path) => byPath.TryGetValue(path, out var project)
            ? project : throw new InvalidDataException($"Unknown project '{path}' in {ImpactConfig.FileName}.");

        void Link(string from, string to)
        {
            if (!dependents.TryGetValue(from, out var children))
            {
                dependents[from] = children = [];
            }

            children.Add(to);
        }

        void Select(string node, string reason)
        {
            if (reasons.TryAdd(node, reason))
            {
                pending.Enqueue(node);
            }
        }
    }
}
