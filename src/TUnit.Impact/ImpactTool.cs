using Microsoft.Testing.Platform.CommandLine;
using Microsoft.Testing.Platform.Extensions;
using Microsoft.Testing.Platform.Extensions.CommandLine;
using Microsoft.Testing.Platform.Tools;
using TUnit.Engine.ImpactData;

namespace TUnit.Impact;

#pragma warning disable TPEXP // MTP tools are experimental.
internal sealed class ImpactTool(ICommandLineOptions? options = null) : ITool, IToolCommandLineOptionsProvider
#pragma warning restore TPEXP
{
    private const string Actions = "list explain run build deploy graph validate generate index record init doctor watch history suggest benchmark explore cache";

    public string Name => "impact";
    public string ToolName => Name;
    public string Uid => "TUnit.Impact.Tool";
    public string Version => typeof(ImpactTool).Assembly.GetName().Version?.ToString() ?? "1.0.0";
    public string DisplayName => "TUnit Impact";
    public string Description => "Plan and validate test selection across a Git repository";
    public Task<bool> IsEnabledAsync() => Task.FromResult(true);

    // MTP treats a nonzero minimum as a required tool option. Validate supplied values below.
    public IReadOnlyCollection<CommandLineOption> GetCommandLineOptions() =>
    [
        new("action", $"Repository operation (default list). Choose from {Actions}", ArgumentArity.ZeroOrOne, false),
        new("base", "Git revision (default origin/main)", ArgumentArity.ZeroOrOne, false),
        new("project", "Repository-relative test project", ArgumentArity.ZeroOrOne, false),
        new("configuration", "MSBuild configuration (default Debug)", ArgumentArity.ZeroOrOne, false),
        new("runtime", "Runtime identifier", ArgumentArity.ZeroOrOne, false),
        new("mode", "conservative, balanced or aggressive", ArgumentArity.ZeroOrOne, false),
        new("semantic", "Analyze C# calls", ArgumentArity.Zero, false),
        new("coverage", "Use matching recorded observations", ArgumentArity.Zero, false),
        new("upstream", "Changed upstream repositories", ArgumentArity.ZeroOrMore, false),
        new("workers", "Concurrent project evaluations (1-32)", ArgumentArity.ZeroOrOne, false),
        new("verbose", "Print evaluation details", ArgumentArity.Zero, false),
        new("json", "Emit JSON for list, explain or deploy", ArgumentArity.Zero, false),
        new("format", "Emit a github-matrix for list", ArgumentArity.ZeroOrOne, false),
        new("solution", "Emit a solution filter for list", ArgumentArity.ZeroOrOne, false),
        new("html", "Emit an HTML graph", ArgumentArity.Zero, false),
        new("why", "Filter explanations by test or project name", ArgumentArity.ZeroOrOne, false),
        new("shadow", "Run all tests and validate selection", ArgumentArity.Zero, false),
        new("parallel", "Concurrent test projects for run (1-32)", ArgumentArity.ZeroOrOne, false),
        new("no-build", "Reuse existing test binaries for run", ArgumentArity.Zero, false),
        new("treenode-filter", "Restrict run to a test filter", ArgumentArity.ZeroOrOne, false),
        new("report", "Shadow report or explorer output path", ArgumentArity.ZeroOrOne, false),
        new("open", "Open explorer output in a browser", ArgumentArity.Zero, false),
        new("incremental", "Reuse matching recordings", ArgumentArity.Zero, false),
        new("signing-key", "Signing key for instrumented copies", ArgumentArity.ZeroOrOne, false),
        new("cache", "stats, clear, import or export", ArgumentArity.ZeroOrOne, false),
        new("archive", "Cache import or export path", ArgumentArity.ZeroOrOne, false)
    ];

    public Task<ValidationResult> ValidateOptionArgumentsAsync(CommandLineOption option, string[] arguments)
    {
        var value = arguments.FirstOrDefault();
        var valid = option.Name switch
        {
            "action" => Actions.Split(' ').Contains(value),
            "mode" => value is "conservative" or "balanced" or "aggressive",
            "format" => value == "github-matrix",
            "cache" => value is "stats" or "clear" or "import" or "export",
            "workers" or "parallel" => int.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var count) && count is >= 1 and <= 32,
            _ => option.Arity == ArgumentArity.Zero || arguments.Length > 0 && !arguments.Any(string.IsNullOrWhiteSpace)
        };
        return valid ? ValidationResult.ValidTask : ValidationResult.InvalidTask($"Invalid value for --{option.Name}.");
    }

    public Task<ValidationResult> ValidateCommandLineOptionsAsync(ICommandLineOptions options)
    {
        var action = options.TryGetOptionArgumentList("action", out var values) ? values[0] : "list";
        bool Has(string name) => options.IsOptionSet(name);
        if (action == "benchmark" && !Has("project"))
        {
            return ValidationResult.InvalidTask("Benchmark requires --project to scope discovery.");
        }

        if (Has("shadow") && Has("treenode-filter"))
        {
            return ValidationResult.InvalidTask("A filtered shard cannot validate a full shadow run.");
        }

        if (action == "cache" && (!options.TryGetOptionArgumentList("cache", out var cache) ||
            (cache[0] is "import" or "export") != Has("archive")))
        {
            return ValidationResult.InvalidTask("Use --cache stats|clear or --cache import|export --archive <file>.");
        }

        if ((Has("shadow") || Has("parallel") || Has("no-build") || Has("treenode-filter")) && action != "run" ||
            (Has("format") || Has("solution")) && action != "list" ||
            Has("json") && action is not ("list" or "explain" or "deploy") ||
            Has("why") && action != "explain" || Has("html") && action != "graph" ||
            Has("report") && action != "explore" && !Has("shadow") ||
            Has("open") && action != "explore" || (Has("cache") || Has("archive")) && action != "cache" ||
            (Has("incremental") || Has("signing-key")) && action != "record")
        {
            return ValidationResult.InvalidTask($"Incompatible options for Impact action '{action}'.");
        }

        return ValidationResult.ValidTask;
    }

    public Task<int> RunAsync(CancellationToken cancellationToken)
    {
        if (options!.IsOptionSet("help"))
        {
            foreach (var option in GetCommandLineOptions())
            {
                Console.WriteLine($"  --{option.Name}  {option.Description}");
            }

            return Task.FromResult(0);
        }

        var arguments = new Dictionary<string, string[]>();
        foreach (var option in GetCommandLineOptions())
        {
            if (options.TryGetOptionArgumentList(option.Name, out var values))
            {
                arguments.Add(option.Name, values);
            }
        }

        var action = arguments.Remove("action", out var actions) ? actions[0] : "list";
        return new ImpactRequest(action, arguments).RunAsync(cancellationToken);
    }
}
