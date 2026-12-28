namespace TUnit.Impact;

internal enum ImpactArity { Zero, ZeroOrOne, ZeroOrMore }

internal sealed record ImpactOption(string Name, string Description, ImpactArity Arity);

internal static class ImpactOptions
{
    private const string Actions = "list explain run build deploy graph validate generate index record init doctor watch history suggest benchmark explore cache";

    internal static readonly ImpactOption[] All =
    [
        new("action", $"Repository operation (default list). Choose from {Actions}", ImpactArity.ZeroOrOne),
        new("base", "Git revision (default origin/main)", ImpactArity.ZeroOrOne),
        new("project", "Repository-relative test project(s)", ImpactArity.ZeroOrMore),
        new("configuration", "MSBuild configuration (default Debug)", ImpactArity.ZeroOrOne),
        new("runtime", "Runtime identifier", ImpactArity.ZeroOrOne),
        new("mode", "conservative, balanced or aggressive", ImpactArity.ZeroOrOne),
        new("semantic", "Analyze C# calls", ImpactArity.Zero),
        new("reachable", "Experimental. After an application edit, keep only tests that can reach it. Requires --semantic", ImpactArity.Zero),
        new("coverage", "Use matching recorded observations", ImpactArity.Zero),
        new("upstream", "Changed upstream repositories", ImpactArity.ZeroOrMore),
        new("workers", "Concurrent project evaluations (1-32)", ImpactArity.ZeroOrOne),
        new("verbose", "Print evaluation details", ImpactArity.Zero),
        new("json", "Emit JSON for list, explain or deploy", ImpactArity.Zero),
        new("format", "Emit a github-matrix for list", ImpactArity.ZeroOrOne),
        new("solution", "Emit a solution filter for list", ImpactArity.ZeroOrOne),
        new("html", "Emit an HTML graph", ImpactArity.Zero),
        new("why", "Filter explanations by test or project name", ImpactArity.ZeroOrOne),
        new("shadow", "Run all tests and validate selection", ImpactArity.Zero),
        new("parallel", "Concurrent test projects for run (1-32)", ImpactArity.ZeroOrOne),
        new("no-build", "Reuse existing test binaries for run, index, or list --impact-export", ImpactArity.Zero),
        new("impact-export", "Write one replayable --impact-plan file per test project into a directory (for list)", ImpactArity.ZeroOrOne),
        new("treenode-filter", "Restrict run to a test filter", ImpactArity.ZeroOrOne),
        new("report", "Shadow report or explorer output path", ImpactArity.ZeroOrOne),
        new("open", "Open explorer output in a browser", ImpactArity.Zero),
        new("incremental", "Reuse matching recordings", ImpactArity.Zero),
        new("signing-key", "Signing key for instrumented copies", ImpactArity.ZeroOrOne),
        new("cache", "stats, clear, import or export", ImpactArity.ZeroOrOne),
        new("archive", "Cache import or export path", ImpactArity.ZeroOrOne)
    ];

    internal static string? ValidateValue(ImpactOption option, string[] arguments)
    {
        var value = arguments.FirstOrDefault();
        var valid = option.Name switch
        {
            "action" => Actions.Split(' ').Contains(value),
            "mode" => value is "conservative" or "balanced" or "aggressive",
            "format" => value == "github-matrix",
            "cache" => value is "stats" or "clear" or "import" or "export",
            "workers" or "parallel" => int.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var count) && count is >= 1 and <= 32,
            _ => option.Arity == ImpactArity.Zero || arguments.Length > 0 && !arguments.Any(string.IsNullOrWhiteSpace)
        };
        return valid ? null : $"Invalid value for --{option.Name}.";
    }

    internal static string? Validate(string action, Func<string, bool> Has, string? cache)
    {
        if (action == "benchmark" && !Has("project"))
        {
            return "Benchmark requires --project to scope discovery.";
        }

        if (Has("reachable") && !Has("semantic"))
        {
            return "--reachable requires --semantic.";
        }

        if (Has("shadow") && Has("treenode-filter"))
        {
            return "A filtered shard cannot validate a full shadow run.";
        }

        if (action == "cache" && (cache == null ||
            (cache is "import" or "export") != Has("archive")))
        {
            return "Use --cache stats|clear or --cache import|export --archive <file>.";
        }

        if ((Has("shadow") || Has("parallel") || Has("treenode-filter")) && action != "run" ||
            Has("no-build") && action != "run" && action != "index" && !(action == "list" && Has("impact-export")) ||
            (Has("format") || Has("solution") || Has("impact-export")) && action != "list" ||
            Has("impact-export") && (Has("format") || Has("solution")) ||
            Has("json") && action is not ("list" or "explain" or "deploy") ||
            Has("why") && action != "explain" || Has("html") && action != "graph" ||
            Has("report") && action != "explore" && !Has("shadow") ||
            Has("open") && action != "explore" || (Has("cache") || Has("archive")) && action != "cache" ||
            (Has("incremental") || Has("signing-key")) && action != "record")
        {
            return $"Incompatible options for Impact action '{action}'.";
        }

        return null;
    }
}
