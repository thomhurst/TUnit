namespace TUnit.ImpactAnalysis;

/// <summary>
/// Relates changed files to the projects that can use them. A file only limits how precisely Impact can judge a
/// project when that project, or one of its references, lists the file as an input.
/// </summary>
internal sealed class ChangeScope(ProjectInfo[] projects, string[] changes, SourceImpact source)
{
    private readonly Dictionary<string, ProjectInfo> _projects = projects.ToDictionary(p => p.Path, Repository.PathsComparer);
    private readonly Dictionary<string, HashSet<string>> _closures = new(Repository.PathsComparer);
    private readonly Dictionary<string, bool> _build = new(Repository.PathsComparer);
    private readonly Dictionary<string, HashSet<string>> _relevant = new(Repository.PathsComparer);

    internal static bool Owns(ProjectInfo project, string file) =>
        project.Inputs.Contains(file) || Repository.PathsComparer.Equals(project.Path, file);

    /// <summary>The project and everything it references, directly or not.</summary>
    internal HashSet<string> Closure(ProjectInfo project)
    {
        if (!_closures.TryGetValue(project.Path, out var closure))
        {
            _closures[project.Path] = closure = Follow(project, static (_, _) => true);
        }

        return closure;
    }

    private HashSet<string> Follow(ProjectInfo project, Func<ProjectInfo, string, bool> include)
    {
        var closure = new HashSet<string>(Repository.PathsComparer) { project.Path };
        var pending = new Stack<string>(closure);
        while (pending.TryPop(out var path))
        {
            if (_projects.GetValueOrDefault(path) is { } current)
            {
                foreach (var reference in current.References.Where(reference => include(current, reference) && closure.Add(reference)))
                {
                    pending.Push(reference);
                }
            }
        }

        return closure;
    }

    /// <summary>The changed files that the project or its references use.</summary>
    internal HashSet<string> Relevant(ProjectInfo project)
    {
        if (!_relevant.TryGetValue(project.Path, out var relevant))
        {
            var closure = Closure(project).Select(path => _projects.GetValueOrDefault(path)).OfType<ProjectInfo>().Append(project).ToArray();
            _relevant[project.Path] = relevant = changes.Where(file => closure.Any(p => Owns(p, file))).ToHashSet(Repository.PathsComparer);
        }

        return relevant;
    }

    /// <summary>Whether the project can use a changed file that source analysis cannot judge.</summary>
    internal bool Opaque(ProjectInfo project) => Relevant(project).Any(source.IsOpaque) || ChangesBuild(project);

    /// <summary>
    /// Whether a project that only takes part in the build changed, such as a source generator. It can change the code
    /// of the tests, but no test calls it.
    /// </summary>
    internal bool ChangesBuild(ProjectInfo project)
    {
        if (!_build.TryGetValue(project.Path, out var result))
        {
            var loaded = Follow(project, static (current, reference) => !current.BuildReferences.Contains(reference));
            _build[project.Path] = result = Closure(project).Where(path => !loaded.Contains(path))
                .Any(path => _projects.TryGetValue(path, out var tool) && changes.Any(file => Owns(tool, file)));
        }

        return result;
    }

    /// <summary>Whether a change that source analysis cannot compare may have changed any type.</summary>
    internal bool TypesUnknown => changes.Any(file => source.IsOpaque(file) &&
        (file.EndsWith(".cs", StringComparison.Ordinal) || projects.Any(p => Owns(p, file))));
}
