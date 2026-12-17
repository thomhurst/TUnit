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

    // Analysis is incomplete when the project or any of its transitive references failed to load or compile.
    private bool Unresolved(ProjectInfo project)
    {
        if (source.Unresolved.Count == 0)
        {
            return false;
        }

        if (!_unresolved.TryGetValue(project.Path, out var result))
        {
            var closure = new HashSet<string>(Repository.PathsComparer) { project.Path };
            var pending = new Stack<string>(closure);
            while (pending.TryPop(out var path))
            {
                foreach (var reference in (_projects.GetValueOrDefault(path)?.References ?? []).Where(closure.Add))
                {
                    pending.Push(reference);
                }
            }

            _unresolved[project.Path] = result = closure.Any(path => source.Unresolved.Contains(Path.GetFullPath(path)));
        }

        return result;
    }

    internal bool SetupMayReachChange(ProjectInfo project, bool confined) => Unresolved(project) || source.SetupMayReachChange(project, confined, _projects);

    internal bool CoversChanges(string[] instrumented) =>
        changes.Length > 0 && changes.All(file =>
        {
            var owners = projects.Where(p => p.Sources.Contains(file)).ToArray();
            return owners.Length > 0 && owners.All(p => instrumented.Contains(p.Path, Repository.PathsComparer));
        });

    // Edits, additions and removals confined to this project's C# files. Inputs include deleted
    // files from the merge base, which the current compile items no longer list.
    internal bool OnlyTestSourcesChanged(ProjectInfo project) =>
        pruneSemantic && source.Precise && changes.Length > 0 &&
        changes.All(file => file.EndsWith(".cs", StringComparison.Ordinal) && project.Inputs.Contains(file));

    private static string MethodKey(ImpactTest test) => test.Class.Replace('+', '.') + "::" + test.Method;

    internal string? Reason(ProjectInfo project, ImpactTest test, Dictionary<string, string[]> history,
        bool canPrune = false, bool testEdits = false, bool sharedSetup = false)
    {
        if (test.Links.ContainsKey("Always"))
        {
            return "AlwaysRun";
        }

        if (_full || !testEdits && _affected.ContainsKey(project.Path) && changes.Any(project.Inputs.Contains))
        {
            return "Project input or build graph changed";
        }

        if (changes.Length == 0 && active.Count == 0)
        {
            return null;
        }

        // A new call target can be absent from a valid baseline recording.
        string? unresolved = null;
        var reaches = semantic || coverage ? source.ReachesChange(MethodKey(test), out unresolved) : null;
        if (reaches == true)
        {
            return "Call path to changed method";
        }

        var hits = history.GetValueOrDefault(test.Id) ?? [];
        foreach (var key in hits)
        {
            if (source.Changed.Contains(key) || key.StartsWith("service:", StringComparison.Ordinal) && _signals.Contains(key[8..]))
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

        if (testEdits)
        {
            // Nothing outside explicit calls reaches the change, so unresolved external calls cannot either.
            return source.CallsReachChange(MethodKey(test), project) ? "Changed test or call path to a change" : null;
        }

        if (!_affected.TryGetValue(project.Path, out var selected))
        {
            return null;
        }

        if (selected.ComponentOnly)
        {
            return test.Links.Count == 0 ? "Unmarked test in a linked suite" : null;
        }

        if (!sharedSetup && source.Precise && (pruneSemantic && reaches == false ||
            coverage && canPrune && hits.Any(h => h.Contains("::", StringComparison.Ordinal))))
        {
            return null;
        }

        return selected.Reason + (!pruneSemantic ? "" :
            !source.Precise ? " (semantic analysis cannot narrow this change)" :
            Unresolved(project) ? " (the project or a dependency could not be analyzed)" :
            sharedSetup ? " (a hook, constructor, data source or dispatched member may reach the change)" :
            unresolved != null ? $" (cannot follow every call in {unresolved})" : "");
    }

    private bool MatchesType(string name) => !source.Precise || name.Contains('`') ||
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
