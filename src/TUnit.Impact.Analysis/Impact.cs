using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.Extensions.FileSystemGlobbing;

namespace TUnit.ImpactAnalysis;

[System.Text.Json.Serialization.JsonObjectCreationHandling(System.Text.Json.Serialization.JsonObjectCreationHandling.Populate)]
internal sealed class FrameworkPackageReferences
{
    public required string Framework { get; init; }
    public HashSet<string> Packages { get; } = new(StringComparer.OrdinalIgnoreCase);
}

[System.Text.Json.Serialization.JsonObjectCreationHandling(System.Text.Json.Serialization.JsonObjectCreationHandling.Populate)]
internal sealed record ProjectInfo
{
    public string Path { get; init; } = "";
    public ProjectInfo() { }
    public ProjectInfo(string path)
    {
        Path = path;
    }
    public HashSet<string> Imports { get; } = new(Repository.PathsComparer);
    public HashSet<string> Assemblies { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Outputs { get; } = [];
    public HashSet<string> RestoreAssets { get; } = new(Repository.PathsComparer);
    // Assemblies that the project references by path, such as a HintPath.
    public HashSet<string> BinaryReferences { get; } = new(Repository.PathsComparer);
    public Dictionary<string, FrameworkPackageReferences> FrameworkPackages { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Packages { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Sources { get; } = [];
    public bool TransitivePinning { get; set; }
    public bool BuildInputOnly { get; init; }
    // The current project opt-out wins even when the merge base identified a test host.
    public bool IsTest { get => !BuildInputOnly && field; set; }
    public HashSet<string> Inputs { get; } = new(Repository.PathsComparer);
    public Dictionary<string, string> OutputFrameworks { get; } = new(Repository.PathsComparer);
    public Dictionary<string, HashSet<string>> FrameworkReferences { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> RuntimeReferences { get; } = new(Repository.PathsComparer);
    public HashSet<string> References { get; } = new(Repository.PathsComparer);
    // Inputs and references that only the merge base has. They select tests, but do not describe the current sources.
    public HashSet<string> BaselineInputs { get; } = new(Repository.PathsComparer);
    public HashSet<string> BaselineReferences { get; } = new(Repository.PathsComparer);
    // Compile items that only the merge base has, such as a deleted wildcard file: restoring it rebuilds the merge base's compilation.
    public HashSet<string> BaselineSources { get; } = new(Repository.PathsComparer);
    // References that the output does not load, such as source generators.
    public HashSet<string> BuildReferences { get; } = new(Repository.PathsComparer);
    // Compile-time-only inputs read by analyzers or source generators (AdditionalFiles, EditorConfigFiles, GlobalAnalyzerConfigFiles).
    public HashSet<string> AnalyzerInputs { get; } = new(Repository.PathsComparer);
    // The roles within AnalyzerInputs, as the evaluation listed them: analyzer configs (EditorConfigFiles, GlobalAnalyzerConfigFiles
    // and the .editorconfig files above the project) and AdditionalFiles. A file can have both. Restoring a deleted file uses these.
    public HashSet<string> AnalyzerConfigs { get; } = new(Repository.PathsComparer);
    public HashSet<string> AdditionalFiles { get; } = new(Repository.PathsComparer);
    // Inputs that can be read at run time (EmbeddedResource, Content, RepositoryInput, CopyToOutputDirectory None, custom inputItems).
    public HashSet<string> RuntimeInputs { get; } = new(Repository.PathsComparer);
    // Embedded .resx files mapped to their neutral resource base names (e.g. "Lib.Messages"). A file can have several: one per
    // target framework that names it differently, or the names of both naming conventions when the evaluation cannot tell which applies.
    public Dictionary<string, HashSet<string>> EmbeddedResources { get; } = new(Repository.PathsComparer);
    // .resx files that a project also uses as something other than an embedded resource, such as copied Content: code can read
    // them from disk, so an entry-level comparison does not describe every use.
    public HashSet<string> NonEmbeddedResx { get; } = new(Repository.PathsComparer);
    // Source files whose contents decide an evaluated value, such as the C# file that names a dependent .resx. A content edit
    // to one changes the evaluation, so the graph cache re-evaluates the project when one changes.
    public HashSet<string> NamingInputs { get; } = new(Repository.PathsComparer);
    // The SHA-256 of each naming input's bytes as evaluation read them, so the graph cache stores the digest of the text that
    // decided the name, not of a later edit.
    public Dictionary<string, string> NamingDigests { get; } = new(Repository.PathsComparer);
}

internal sealed record Component
{
    public string[] Projects { get; init; } = [];
    public string[] Files { get; init; } = [];
    public string[] FallbackFiles { get; init; } = [];
    public string[] DependsOn { get; init; } = [];
    public string[] Signals { get; init; } = [];
    public string[] Repositories { get; init; } = [];
    public string[] Tests { get; init; } = [];
    // A Compose build context at the repository root can copy any file into the image.
    // A change there activates the component, but does not count as owning the file,
    // so unowned files still force a full run and ignore globs still apply.
    internal bool BuildsFromRoot { get; init; }
}

internal sealed record ImpactConfig
{
    [System.Text.Json.Serialization.JsonPropertyName("$schema")]
    public string? Schema { get; init; }
    public int Version { get; init; } = 1;
    public int MinimumVerifiedRuns { get; init; }
    public int RetentionDays { get; init; } = 30;
    internal HashSet<string> InferredComponents { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool DiscoverServices { get; init; }
    public string[] ComposeFiles { get; init; } = [];
    public string? AspireManifest { get; init; }
    public Dictionary<string, string[]> Deployments { get; init; } = [];
    public string[] InputItems { get; init; } = [];
    // Globs for files that never affect tests, such as docs or a website. They only cover
    // files that no project input, component glob or test declaration claims.
    public string[] Ignore { get; init; } = [];
    public const string FileName = "tunit.impact.json";
    private readonly Dictionary<string, Component> _components = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, Component> Components
    {
        get => _components;
        init => _components = new(value, StringComparer.OrdinalIgnoreCase);
    }
}

// BuildOnly marks a test project to build without running tests, such as after removing tests.
internal sealed record Selection(string Project, bool IsTest, string Reason, string[] ExcludedComponents, bool ComponentOnly = false,
    bool BuildOnly = false, string[]? AffectedFrameworks = null)
{
    public string[] TargetFrameworks => AffectedFrameworks ?? ["*"];
    public string[] ActiveComponents { get; init; } = [];
    public bool RunAll => IsTest && !BuildOnly && !ComponentOnly;
}

internal static partial class Impact
{
    // Matches an attribute use such as [CoversProject(...)], [Covers<T>] or [Test, AlwaysRun], not prose
    // such as "/// Covers reconnects" or identifiers such as RecoversAsync. A false match makes a test
    // project without a cached index a candidate for every change. The argument list may start
    // on the next line, including after a trailing comment. Match the full attribute type
    // name on its own too, since a using alias can hide the name at every usage.
    // Require plausible attribute punctuation after short names to ignore property
    // initializers and reads like Assert.That(assignment.AlwaysRun). VB allows
    // a continuation underscore followed by an optional comment. The final
    // alternative handles F# attribute lists such as [<AlwaysRun; Test>].
    internal static bool DeclaresLink(string line)
    {
        var trimmed = line.AsSpan().TrimStart();
        if (trimmed.StartsWith("//") || trimmed.StartsWith("*"))
        {
            return false;
        }

        // Commas and closing brackets also follow property reads in arguments,
        // collections and indexers. Only discount a match when a complete C#
        // statement confirms the read. A partial line can continue an attribute list.
        StatementSyntax? statement = null;
        foreach (var match in LinkAttribute().EnumerateMatches(line))
        {
            if (line[match.Index + match.Length - 1] is not (',' or ']'))
            {
                return true;
            }

            statement ??= SyntaxFactory.ParseStatement(line);
            if (statement.ContainsDiagnostics ||
                statement.FindToken(match.Index).Parent is not IdentifierNameSyntax
                {
                    Parent: MemberAccessExpressionSyntax or MemberBindingExpressionSyntax
                })
            {
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex(@"\b(?:Covers(?:Project|Files|Component|Resource)?|AlwaysRun)(?:Attribute\b|\s+_\s*(?:'|$)|\s*(?:[<>(\],]|/[/*]|$))|(?:^|[<;])\s*(?:\w+\.)*AlwaysRun\s*;", RegexOptions.CultureInvariant)]
    private static partial Regex LinkAttribute();

    public static Selection[] Analyze(ProjectInfo[] projects, ImpactConfig config, string[] changes, HashSet<string>? activeComponents = null,
        IReadOnlyCollection<string>? deletedFiles = null, HashSet<string>? declaredFiles = null,
        Dictionary<string, BuildInputs.PackageEdit>? packageConsumers = null, IEnumerable<string>? upstream = null)
    {
        changes = Relevant(projects, config, changes, declaredFiles);
        var byPath = projects.ToDictionary(p => p.Path, Repository.PathsComparer);
        var dependents = new Dictionary<string, List<string>>(Repository.PathsComparer);
        var reasons = new Dictionary<string, string>(Repository.PathsComparer);
        var pending = new Queue<string>();
        var links = new Dictionary<string, List<string>>(Repository.PathsComparer);
        var patterns = new Dictionary<string, Matcher>(StringComparer.OrdinalIgnoreCase);
        var fallbacks = new List<(string Key, Matcher Matcher)>();
        var componentProjects = new HashSet<string>(Repository.PathsComparer);
        var rootContexts = new List<string>();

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

            if (component is null || (component.Projects.Length == 0 && component.Files.Length == 0 && component.FallbackFiles.Length == 0 &&
                component.DependsOn.Length == 0 &&
                component.Repositories.Length == 0 && !component.BuildsFromRoot))
            {
                throw new InvalidDataException($"Component '{name}' needs projects, files or dependencies.");
            }

            var key = ComponentKey(name);
            foreach (var path in component.Projects)
            {
                var owner = RequireProject(path).Path;
                componentProjects.Add(owner);
                Link(owner, key);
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
                if (test.BuildInputOnly)
                {
                    continue;
                }

                test.IsTest = true;
                if (!links.TryGetValue(test.Path, out var names))
                {
                    links[test.Path] = names = [];
                }

                names.Add(name);
            }

            patterns.Add(key, CreateMatcher(component.Files, name));
            if (component.FallbackFiles.Length > 0)
            {
                fallbacks.Add((key, CreateMatcher(component.FallbackFiles, name)));
            }

            if (component.BuildsFromRoot)
            {
                rootContexts.Add(key);
            }
        }

        foreach (var repository in upstream ?? [])
        {
            var owners = config.Components.Where(c => c.Value.Repositories.Contains(repository, StringComparer.OrdinalIgnoreCase)).ToArray();
            if (owners.Length == 0)
            {
                return projects.Select(p => new Selection(p.Path, p.IsTest, $"Full run (unknown upstream {repository})", [])).ToArray();
            }

            foreach (var owner in owners)
            {
                Select(ComponentKey(owner.Key), $"Upstream {repository}");
            }
        }

        // A deleted file only shows up in the merged baseline inputs of the projects that used it.
        // A component glob claims a deleted file as it claims an edited one. Any other deletion forces a full run.
        var deletedFile = deletedFiles?.FirstOrDefault(file => changes.Contains(file, Repository.PathsComparer) &&
            !projects.Any(p => p.Inputs.Contains(file)) &&
            !patterns.Values.Concat(fallbacks.Select(f => f.Matcher)).Any(matcher => matcher.Match(file).HasMatches));
        if (deletedFile != null)
        {
            return projects.Select(p => new Selection(p.Path, p.IsTest, $"Full run (deleted {deletedFile})", [])).ToArray();
        }

        foreach (var file in changes)
        {
            var consumers = packageConsumers?.GetValueOrDefault(file)?.Consumers;
            var matched = declaredFiles?.Contains(file) == true;
            var owned = false;
            var componentClaimed = false;
            foreach (var project in projects)
            {
                if (consumers?.Contains(project.Path) ?? (project.Inputs.Contains(file) || Repository.PathsComparer.Equals(project.Path, file)))
                {
                    Select(project.Path, file);
                    matched = owned = true;
                    componentClaimed |= componentProjects.Contains(project.Path);
                }
            }

            foreach (var (key, matcher) in patterns)
            {
                if (matcher.Match(file).HasMatches)
                {
                    Select(key, file);
                    componentClaimed = matched = true;
                }
            }

            // Resolve ownership independently for each file, before propagating dependencies.
            if (!componentClaimed)
            {
                foreach (var (key, matcher) in fallbacks)
                {
                    if (matcher.Match(file).HasMatches)
                    {
                        Select(key, file);
                        matched = true;
                    }
                }
            }

            foreach (var key in rootContexts)
            {
                Select(key, file);
            }

            // An unowned file can invalidate otherwise precise links. A project file or an imported
            // .props/.targets only reaches the projects that evaluate it, at the merge base or now:
            // the merged graph lists both, and their dependents follow. A build file that no
            // evaluated project lists, such as one imported under another configuration, still
            // selects everything, and so do SDK selection, feeds and the Impact configuration.
            if (!matched || AffectsBuild(file) && !owned ||
                file == ImpactConfig.FileName || Path.GetFileName(file).ToLowerInvariant() is "global.json" or "nuget.config")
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

        // A direct reason can hide a second selection via a component or a dependency.
        var packageEdit = changes.Length == 1 && declaredFiles?.Contains(changes[0]) != true
            ? packageConsumers?.GetValueOrDefault(changes[0]) : null;
        foreach (var name in config.Components.Keys.Where(n => reasons.ContainsKey(ComponentKey(n))))
        {
            packageEdit = null;
            activeComponents?.Add(name);
        }

        var result = new List<Selection>();
        foreach (var project in projects)
        {
            var names = links.GetValueOrDefault(project.Path);
            var active = names?.Where(n => reasons.ContainsKey(ComponentKey(n)))
                .Order(StringComparer.Ordinal).ToArray() ?? [];
            // An ordinary build dependency or a change to the tests always wins over a partial selection.
            if (reasons.TryGetValue(project.Path, out var reason))
            {
                var frameworks = packageEdit != null && packageEdit.Consumers.Contains(project.Path) &&
                    !project.References.Any(reasons.ContainsKey)
                    ? BuildInputs.AffectedFrameworks(project, packageEdit.Changes)
                    : null;
                result.Add(new Selection(project.Path, project.IsTest, reason, [], AffectedFrameworks: frameworks)
                {
                    ActiveComponents = active
                });
            }
            else if (names != null && active.Length > 0)
            {
                var explanation = string.Join(", ", active.Select(n => $"{reasons[ComponentKey(n)]} -> component {n}"));
                result.Add(new Selection(project.Path, true, explanation, names.Except(active, StringComparer.OrdinalIgnoreCase).ToArray(),
                    ComponentOnly: true) { ActiveComponents = active });
            }
        }

        return result.ToArray();

        static string ComponentKey(string name) => $"component:{name.ToUpperInvariant()}";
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

    /// <summary>
    /// Removes changes that match <see cref="ImpactConfig.Ignore"/> and that nothing else claims.
    /// Build configuration, project files and the Impact configuration always stay.
    /// </summary>
    public static string[] Relevant(ProjectInfo[] projects, ImpactConfig config, string[] changes, HashSet<string>? declaredFiles = null)
    {
        if (config.Ignore.Length == 0 || changes.Length == 0)
        {
            return changes;
        }

        var ignore = CreateMatcher(config.Ignore, "ignore");
        Matcher? claimed = null;
        var globs = config.Components.Values.Where(c => c is not null).SelectMany(c => c.Files.Concat(c.FallbackFiles)).ToArray();
        if (globs.Length > 0)
        {
            claimed = CreateMatcher(globs, "components");
        }

        return changes.Where(file => !ignore.Match(file).HasMatches ||
            AffectsBuild(file) ||
            declaredFiles?.Contains(file) == true ||
            claimed?.Match(file).HasMatches == true ||
            projects.Any(p => p.Inputs.Contains(file) || Repository.PathsComparer.Equals(p.Path, file))).ToArray();
    }

    private static bool AffectsBuild(string file) =>
        file == ImpactConfig.FileName || Repository.IsProject(file) ||
        Path.GetExtension(file).ToLowerInvariant() is ".props" or ".targets" ||
        Path.GetFileName(file).ToLowerInvariant() is "global.json" or "nuget.config";

    private static Matcher CreateMatcher(IEnumerable<string> patterns, string owner)
    {
        var matcher = new Matcher(OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        foreach (var pattern in patterns)
        {
            if (string.IsNullOrWhiteSpace(pattern) || Path.IsPathRooted(pattern) || pattern.Split('/').Contains(".."))
            {
                throw new InvalidDataException($"Expected a repository-relative glob in '{owner}'.");
            }

            matcher.AddInclude(pattern);
        }

        return matcher;
    }
}
