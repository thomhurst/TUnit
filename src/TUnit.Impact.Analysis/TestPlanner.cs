using Microsoft.Extensions.FileSystemGlobbing;
using TUnit.Engine.ImpactData;

namespace TUnit.ImpactAnalysis;

internal sealed class TestPlanner(ProjectInfo[] projects, ImpactConfig config, Selection[] build,
    HashSet<string> active, string[] changes, SourceImpact source, bool coverage, bool pruneSemantic = false, HashSet<string>? contractSignals = null, bool semantic = true)
{
    private readonly Dictionary<string, Selection> _affected = build.ToDictionary(p => p.Project, Repository.PathsComparer);
    private readonly Dictionary<string, ProjectInfo> _projects = projects.ToDictionary(p => p.Path, Repository.PathsComparer);
    private readonly bool _full = build.Any(p => p.Reason.StartsWith("Full run (", StringComparison.Ordinal));
    private readonly Dictionary<string, bool> _globs = [];
    private readonly HashSet<string> _signals = active.SelectMany(name =>
        config.Components.TryGetValue(name, out var component) ? component.Signals : Array.Empty<string>())
        .Concat(active).Concat(contractSignals ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, bool> _unresolved = new(Repository.PathsComparer);

    // With --reachable: what each test method can run, judged once for all its argument sets.
    private readonly Dictionary<(string Project, string Method), (string? Hit, string? Unknown)> _reached = [];
    private readonly Dictionary<string, string[]> _assemblies = new(Repository.PathsComparer);
    private readonly Dictionary<string, bool> _canFollow = new(Repository.PathsComparer);
    private readonly ChangeScope _scope = new(projects, changes, source);
    // Without an analyzed change, such as in a full run, any type can have changed.
    private readonly bool _typesUnknown = source.MayRebind ||
        source.Changed.Count == 0 && source.Touched.Types.Count == 0 && source.Touched.Members.Count == 0 &&
        source.Touched.MembersChanged.Count == 0 && source.Touched.Resources.Count == 0 &&
        !source.HasAnalyzerInputChanges && !source.HasResxChanges &&
        changes.All(f => !source.IsOpaque(f)) ||
        new ChangeScope(projects, changes, source).TypesUnknown;

    private (string? Hit, string? Unknown) Follow(ProjectInfo project, ImpactTest test)
    {
        if (!_assemblies.TryGetValue(project.Path, out var assemblies))
        {
            _assemblies[project.Path] = assemblies = _scope.Closure(project).Select(path => _projects.GetValueOrDefault(path))
                .OfType<ProjectInfo>().SelectMany(p => p.Assemblies).ToArray();
        }

        var key = (project.Path, MethodKey(test));
        if (!_reached.TryGetValue(key, out var result))
        {
            _reached[key] = result = source.Reach!.Follow(test.Class.Replace('+', '.'), test.Method, assemblies, source.Changed, source.Touched, project.Assemblies);
        }

        return result;
    }

    private bool CanFollow(ProjectInfo project)
    {
        if (!_canFollow.TryGetValue(project.Path, out var result))
        {
            _canFollow[project.Path] = result = pruneSemantic && !Unresolved(project) && !_scope.Opaque(project) && source.CanFollow(_scope.Relevant(project));
        }

        return result;
    }

    private bool Precise(ProjectInfo project) => source.Precise && !_scope.Opaque(project);

    // Analysis is incomplete when the project or any of its transitive references failed to load or compile.
    private bool Unresolved(ProjectInfo project)
    {
        if (source.Unresolved.Count == 0)
        {
            return false;
        }

        if (!_unresolved.TryGetValue(project.Path, out var result))
        {
            _unresolved[project.Path] = result = _scope.Closure(project).Any(path => source.Unresolved.Contains(Path.GetFullPath(path)));
        }

        return result;
    }

    /// <param name="recordedHooks">Whether a complete recording shows that no hook shared by several tests ran the change.</param>
    internal bool SetupMayReachChange(ProjectInfo project, bool confined, bool recordedHooks = false) => Unresolved(project) || _scope.Opaque(project) ||
        source.SetupMayReachChange(project, confined, _projects, recordedHooks);

    internal bool CoversChanges(string[] instrumented, ProjectInfo? project = null)
    {
        IReadOnlyCollection<string> relevant = project == null ? changes : _scope.Relevant(project);
        return relevant.Count > 0 && relevant.All(file =>
        {
            var owners = projects.Where(p => p.Sources.Contains(file)).ToArray();
            return owners.Length > 0 && owners.All(p => instrumented.Contains(p.Path, Repository.PathsComparer));
        });
    }

    // Edits, additions and removals confined to this project's C# files. Inputs include deleted
    // files from the merge base, which the current compile items no longer list.
    internal bool OnlyTestSourcesChanged(ProjectInfo project) =>
        pruneSemantic && Precise(project) && _scope.Relevant(project) is { Count: > 0 } relevant &&
        relevant.All(file => file.EndsWith(".cs", StringComparison.Ordinal) && project.Inputs.Contains(file));

    internal bool ChangesInputs(ProjectInfo project) => changes.Any(project.Inputs.Contains);

    internal bool Observes(IEnumerable<string> members) => members.Any(source.Observes);

    internal bool MayLeaveProcess(ProjectInfo project) => _scope.Closure(project)
        .Select(path => _projects.GetValueOrDefault(path)).OfType<ProjectInfo>().Append(project).Any(source.MayLeaveProcess);

    private static string MethodKey(ImpactTest test) => test.Class.Replace('+', '.') + "::" + test.Method;

    internal string? Reason(ProjectInfo project, ImpactTest test, Dictionary<string, string[]> history,
        bool canPrune = false, bool testEdits = false, bool sharedSetup = false, bool recordedIdle = false)
    {
        if (test.Links.ContainsKey("Always"))
        {
            return "AlwaysRun";
        }

        var follow = !_full && !testEdits && CanFollow(project);
        if (_full || !testEdits && !follow && _affected.ContainsKey(project.Path) && changes.Any(project.Inputs.Contains))
        {
            return "Project input or build graph changed" + (Why(project) is { } changed ? $" ({changed})" : "");
        }

        if (changes.Length == 0 && active.Count == 0)
        {
            return null;
        }

        // A new call target can be absent from a valid baseline recording.
        string? unresolved = null;
        var reached = follow ? Follow(project, test) : default;
        if (reached.Hit != null)
        {
            return reached.Hit.StartsWith(Reachability.AssemblyAttributes, StringComparison.Ordinal) ? $"Can run changed assembly attributes of {reached.Hit[Reachability.AssemblyAttributes.Length..]}"
                : reached.Hit.Contains("::", StringComparison.Ordinal) ? $"Can run changed {reached.Hit}" : $"Can use changed type {reached.Hit}";
        }

        var reaches = !follow && (semantic || coverage) ? source.ReachesChange(MethodKey(test), out unresolved) : null;
        if (reaches == true)
        {
            return "Call path to changed method";
        }

        var hits = history.GetValueOrDefault(test.Id) ?? [];
        foreach (var key in hits)
        {
            if (source.Observes(key) || key.StartsWith("service:", StringComparison.Ordinal) && _signals.Contains(key[8..]))
            {
                return $"Observed {key}";
            }
        }

        foreach (var (kind, values) in test.Links)
        {
            foreach (var value in values)
            {
                var match = kind switch
                {
                    "Project" => _affected.ContainsKey(value) || !_projects.ContainsKey(value),
                    "Files" => MatchesFiles(value),
                    "Type" => Unresolved(project) || MatchesType(value.Replace('+', '.')),
                    "Component" or "Resource" => active.Contains(value) || config.InferredComponents.Contains(value) ||
                        !config.Components.ContainsKey(value),
                    _ => true
                };
                if (match)
                {
                    return $"{kind} {value}";
                }
            }
        }

        var isAffected = _affected.TryGetValue(project.Path, out var selected);
        if (isAffected && selected!.ActiveComponents.Length > 0 && test.Links.Count == 0 &&
            changes.Any(file => !_scope.Relevant(project).Contains(file)))
        {
            // Source analysis and recordings only cover the files that the project uses. Others can affect it through a component.
            return "Unmarked test in a linked suite";
        }

        if (testEdits)
        {
            // Nothing outside explicit calls reaches the change, so unresolved external calls cannot either.
            return source.CallsReachChange(MethodKey(test), project) ? "Changed test or call path to a change" : null;
        }

        if (!isAffected)
        {
            return null;
        }

        if (selected!.ComponentOnly)
        {
            return test.Links.Count == 0 ? "Unmarked test in a linked suite" : null;
        }

        if (follow)
        {
            return reached.Unknown != null ? $"{selected.Reason} (cannot follow {reached.Unknown})" : null;
        }

        if (!sharedSetup && Precise(project) && (pruneSemantic && reaches == false ||
            coverage && canPrune && (recordedIdle || hits.Any(h => h.Contains("::", StringComparison.Ordinal)))))
        {
            return null;
        }

        return selected.Reason + (!pruneSemantic ? "" :
            !Precise(project) ? " (semantic analysis cannot narrow this change" + (Why(project) is { } why ? ": " + why : "") + ")" :
            Unresolved(project) ? " (the project or a dependency could not be analyzed)" :
            sharedSetup ? " (a hook, constructor, data source or dispatched member may reach the change)" :
            unresolved != null ? $" (cannot follow every call in {unresolved})" : "");
    }

    /// <summary>Which changed file keeps the project from being narrowed, and why. Null when no single file does.</summary>
    private string? Why(ProjectInfo project)
    {
        if (_scope.ChangesBuild(project))
        {
            return "a project that takes part in its build changed";
        }

        var relevant = _scope.Relevant(project);
        var file = relevant.Where(file => source.OpaqueReason(file) != null).Order(StringComparer.Ordinal).FirstOrDefault();
        return file != null ? $"{file} cannot be compared: {source.OpaqueReason(file)}"
            : _scope.TextFile(project) is { } text ? $"code can read the text of {text} at run time"
            : pruneSemantic ? source.ModelConfigurationReason(relevant) : null;
    }

    private bool MatchesType(string name) => _typesUnknown || name.Contains('`') || source.TouchesLink(name) ||
        source.Changed.Any(m => m == name || m.StartsWith(name + "::", StringComparison.Ordinal) ||
            // Links can name a derived type while the change names the declaring
            // interface or base class. The manifest has no inheritance metadata.
            name.IndexOf("::", StringComparison.Ordinal) is var separator && separator >= 0 &&
            m.EndsWith(name[separator..], StringComparison.Ordinal));

    private bool MatchesFiles(string pattern)
    {
        if (!_globs.TryGetValue(pattern, out var match))
        {
            var matcher = new Matcher(OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            match = matcher.AddInclude(pattern).Match(changes).HasMatches;
            _globs.Add(pattern, match);
        }

        return match;
    }
}
