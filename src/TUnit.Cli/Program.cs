using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Build.Locator;
using TUnit.Cli;

const string usage = """
    TUnit Impact (experimental beta, subject to breaking changes)
    dotnet tunit impact [list|explain|run|deploy] [--base <revision>] [--semantic] [--coverage]
    dotnet tunit impact build [--base <revision>]
    dotnet tunit impact run [--parallel <1-32>] [--no-build] [--shadow | --treenode-filter <expression>]
    dotnet tunit impact list [--json|--format github-matrix|--solution <solution>]
    dotnet tunit impact graph [--html] [--base <revision>]
    dotnet tunit impact validate|generate|index|record [--project <repository-relative path>]
    dotnet tunit impact init|doctor|watch|history|suggest
    dotnet tunit impact benchmark --project <test.csproj>
    dotnet tunit impact explore [--report <file.html>] [--open]
    dotnet tunit impact why <test-name> [--base <revision>]
    dotnet tunit impact cache stats|clear|import <file>|export <file>
    Options: --mode conservative|balanced|aggressive --configuration <name> --runtime <rid>
             --workers <1-32> --report <shadow.json> --verbose --signing-key <snk> --incremental --upstream <repository>
    The default base is origin/main. Local changes and untracked files are included.
    Index discovers tests. Record executes tests. Only run against trusted checkouts.
    """;

if (args is ["--help"] or ["-h"] or ["impact", "--help"] or ["impact", "-h"])
{
    Console.WriteLine(usage);
    return 0;
}

if (args is not ["impact", ..])
{
    Console.Error.WriteLine(usage);
    return 2;
}

var command = "list";
var baseline = "origin/main";
var format = "text";
string? solution = null;
string? manifest = null;
string? project = null;
string? cacheCommand = null;
string? exchange = null;
string? why = null;
var open = false;
var shadow = false;
var explainSelection = false;
var parallel = 1;
var noBuild = false;
string? filter = null;
var incremental = false;
var upstream = new List<string>();
var mode = "conservative";
var configuration = "Debug";
string? runtime = null;
var workers = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
var verbose = false;
string? report = null;
string? signingKey = null;
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};
var token = cancellation.Token;
TestIndex.Token = token;
Repository.Token = token;
var semantic = false;
var coverage = false;
try
{
    for (var i = 1; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "benchmark" or "explore" or "watch" or "doctor" or "init" or "history" or "suggest" when i == 1:
                command = args[i];
                break;
            case "why" when i == 1 && args.Length > 2:
                command = "explain";
                why = args[++i];
                break;
            case "cache" when i == 1 && args.Length > 2:
                command = "cache";
                cacheCommand = args[++i];
                if (cacheCommand is "export" or "import" && i + 1 < args.Length)
                {
                    exchange = Path.GetFullPath(args[++i]);
                }

                break;
            case "build" or "list" or "explain" or "run" or "validate" or "graph" or "generate" or "index" or "deploy" or "record" or "select" when i == 1:
                command = args[i];
                break;
            case "--base" when i + 1 < args.Length:
                baseline = args[++i];
                break;
            case "--explain" when command == "select":
                explainSelection = true;
                break;
            case "--manifest" when command == "select" && i + 1 < args.Length:
                manifest = Path.GetFullPath(args[++i]);
                break;
            case "--project" when i + 1 < args.Length:
                project = args[++i];
                break;
            case "--solution" when command == "list" && i + 1 < args.Length:
                solution = Path.GetFullPath(args[++i]);
                break;
            case "--json" when command is "list" or "explain" or "deploy":
                format = "json";
                break;
            case "--html" when command == "graph":
                format = "html";
                break;
            case "--format" when command == "list" && i + 1 < args.Length && args[i + 1] == "github-matrix":
                format = args[++i];
                break;
            case "--shadow" when i == 1 || command == "run":
                command = "run";
                shadow = true;
                break;
            case "--mode" when i + 1 < args.Length && args[i + 1] is "conservative" or "balanced" or "aggressive":
                mode = args[++i];
                break;
            case "--configuration" when i + 1 < args.Length:
                configuration = args[++i];
                break;
            case "--runtime" when i + 1 < args.Length:
                runtime = args[++i];
                break;
            case "--parallel" when command == "run" && i + 1 < args.Length && int.TryParse(args[i + 1], out var degree) && degree is >= 1 and <= 32:
                parallel = degree;
                i++;
                break;
            case "--no-build" when command == "run":
                noBuild = true;
                break;
            case "--treenode-filter" when command == "run" && filter == null && i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]):
                filter = args[++i];
                break;
            case "--workers" when i + 1 < args.Length && int.TryParse(args[i + 1], out var count) && count is >= 1 and <= 32:
                workers = count;
                i++;
                break;
            case "--signing-key" when i + 1 < args.Length && command == "record":
                signingKey = Path.GetFullPath(args[++i]);
                break;
            case "--incremental" when command == "record":
                incremental = true;
                break;
            case "--upstream" when i + 1 < args.Length:
                upstream.Add(args[++i]);
                break;
            case "--verbose":
                verbose = true;
                break;
            case "--open" when command == "explore":
                open = true;
                break;
            case "--report" when i + 1 < args.Length:
                report = Path.GetFullPath(args[++i]);
                break;
            case "--semantic":
                semantic = true;
                break;
            case "--coverage":
                coverage = true;
                break;
            default:
                Console.Error.WriteLine(usage);
                return 2;
        }
    }
}
catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException)
{
    Console.Error.WriteLine($"Invalid path argument. {error.Message}");
    return 2;
}

Console.Error.WriteLine("TUnit Impact is experimental. Commands and configuration may change based on feedback.");
try
{
    if (shadow && filter != null)
    {
        Console.Error.WriteLine("A filtered shard cannot validate a full shadow run.");
        return 2;
    }

    TestIndex.NoBuild = noBuild;
    if (command == "watch")
    {
        return await Tooling.WatchAsync(args, token);
    }

    if (command == "init")
    {
        Directory.SetCurrentDirectory((await Repository.GitAsync(".", "rev-parse", "--show-toplevel")).TrimEnd('\r', '\n'));
        await Tooling.InitAsync();
        return 0;
    }

    if (command == "benchmark" && project == null)
    {
        Console.Error.WriteLine("Benchmark requires --project to scope discovery.");
        return 2;
    }

    var inspect = command is "benchmark" or "cache" or "history" or "suggest" or "doctor" or "validate" or "generate" or "index" or "record" || command == "graph" && format != "html";
    var repository = await Repository.ReadAsync(inspect ? "HEAD" : baseline);
    Directory.SetCurrentDirectory(repository.Root);
    MSBuildLocator.RegisterDefaults();
    var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        WriteIndented = format != "github-matrix"
    };
    var config = File.Exists(ImpactConfig.FileName)
        ? JsonSerializer.Deserialize<ImpactConfig>(await File.ReadAllTextAsync(ImpactConfig.FileName), options)
            ?? throw new InvalidDataException("Empty impact configuration.")
        : new ImpactConfig();
    if (config.Version != 1 || config.RetentionDays is < 1 or > 3650 || config.MinimumVerifiedRuns is < 0 or > 1000)
    {
        throw new InvalidDataException("Unsupported version or invalid retentionDays / minimumVerifiedRuns.");
    }

    BuildInputs.AddAspireResources(config, repository.Root);
    Compose.AddResources(config, repository.Root);
    TestIndex.Configuration = configuration;
    TestIndex.Runtime = runtime;
    var cache = Environment.GetEnvironmentVariable("TUNIT_IMPACT_CACHE") is { Length: > 0 } cacheLocation
        ? Path.Combine(cacheLocation, CacheFile.Digest(repository.Root))
        : (await Repository.GitAsync(repository.Root, "rev-parse", "--git-path", "tunit-impact")).TrimEnd('\r', '\n');
    var cacheRoot = Path.Combine(Path.GetFullPath(cache), "v2");
    var variant = CacheFile.Digest(configuration + "\0" + runtime + "\0" + Environment.OSVersion.Platform);
    var dataRoot = Path.Combine(cacheRoot, variant);
    var policy = semantic || coverage ? $"{mode}-explicit-{semantic}-{coverage}" : mode;
    var historyRoot = Environment.GetEnvironmentVariable("TUNIT_IMPACT_HISTORY") is { Length: > 0 } location
        ? Path.Combine(Path.GetFullPath(location), "v1", variant) : dataRoot;
    using var history = new ValidationHistory(historyRoot, policy, project);
    var globalHistory = project == null ? history : new ValidationHistory(historyRoot, policy, null);
    if (command is "history" or "suggest")
    {
        history.Print(command == "suggest");
        return 0;
    }

    if (command == "cache" && cacheCommand is "stats" or "clear")
    {
        await Tooling.CacheAsync(cacheCommand, exchange, new TestIndex(dataRoot, []), dataRoot, [], token);
        return 0;
    }

    Tooling.Expire(dataRoot, config.RetentionDays);
    var timer = System.Diagnostics.Stopwatch.StartNew();
    var store = new GraphStore(dataRoot, repository, configuration, runtime, config.InputItems);
    var projects = await store.ReadAsync(workers, token, !inspect);
    var index = new TestIndex(dataRoot, projects);
    var graphMs = timer.Elapsed.TotalMilliseconds;
    if (config.DiscoverServices)
    {
        ServiceDiscovery.Discover(config, projects);
    }

    if (verbose)
    {
        Console.Error.WriteLine($"Evaluated {projects.Length} projects, {repository.Changes.Length} changes against {repository.MergeBase}.");
    }
    if (command == "cache")
    {
        await Tooling.CacheAsync(cacheCommand!, exchange, index, dataRoot, projects, token);
        return 0;
    }

    var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var changes = inspect ? [] : repository.Changes;
    var packageConsumers = inspect ? null : await BuildInputs.PackageConsumersAsync(repository, projects);
    // Deleted files no longer appear in evaluated wildcards. Analysis only bounds those the merged baseline lists as inputs.
    var deleted = inspect ? null : repository.Changes.Where(p => !File.Exists(p)).ToArray();
    var scope = projects.Where(p => project == null || p.Path == project).ToArray();
    if (shadow)
    {
        await history.BeginAsync(repository);
    }

    var declaredFiles = await index.FindDeclaredFilesAsync(scope, changes, command == "run", manifest);
    var build = Impact.Analyze(projects, config, changes, active, deleted, declaredFiles, packageConsumers, upstream);
    changes = Impact.Relevant(projects, config, changes, declaredFiles);
    if (store.BaselineUnavailable)
    {
        build = projects.Select(p => new Selection(p.Path, p.IsTest, "Full run (merge base unavailable)", [])).ToArray();
    }

    var verified = project == null && !shadow && !inspect ? history.LatestVerified() : null;
    var globalVerification = project != null && config.MinimumVerifiedRuns == 0 && !shadow && !inspect
        ? globalHistory.LatestVerified() : null;
    var fallback = !shadow && !inspect &&
        (history.NeedsFullRun(config.MinimumVerifiedRuns, globalVerification) ||
         project != null && globalHistory.NeedsFullRun(0) ||
         project == null && projects.Where(p => p.IsTest).Any(p => new ValidationHistory(historyRoot, policy, p.Path)
             .NeedsFullRun(0, verified)));
    if (fallback)
    {
        Console.Error.WriteLine("Full run required. Validate this selection with --shadow before narrowing again.");
        build = projects.Select(p => new Selection(p.Path, p.IsTest, "Full run (validation policy)", [])).ToArray();
    }

    var full = build.Any(p => p.Reason.StartsWith("Full run (", StringComparison.Ordinal));
    foreach (var (name, components) in config.Deployments)
    {
        if (components.Length == 0 || components.Any(c => !config.Components.ContainsKey(c)))
        {
            throw new InvalidDataException($"Unknown or missing component in deployment '{name}'.");
        }
    }

    if (project != null && !projects.Any(p => p.Path == project && p.IsTest))
    {
        throw new InvalidDataException($"Unknown test project '{project}'.");
    }

    if (command == "doctor")
    {
        Console.WriteLine($"Git {repository.Root} at {repository.MergeBase}; runtime {Environment.Version}");
        Console.WriteLine($"Configuration {configuration}, {projects.Count(p => p.IsTest)} test projects; cache {dataRoot}");
        foreach (var p in projects.Where(p => p.IsTest && !p.Outputs.Any(File.Exists)))
        {
            Console.WriteLine($"No built test host found for {p.Path}. Run dotnet build first.");
        }
    }

    if (command is "validate" or "doctor")
    {
        Console.WriteLine($"Validated {projects.Length} projects and {config.Components.Count} components.");
        return 0;
    }

    if (command == "generate")
    {
        Console.Write(Outputs.Generate(projects));
        return 0;
    }

    if (command == "deploy")
    {
        var targets = config.Deployments.Where(d => full || d.Value.Any(active.Contains)).Select(d => d.Key).Order(StringComparer.Ordinal);
        Console.WriteLine(format == "json" ? JsonSerializer.Serialize(targets, options) : string.Join(Environment.NewLine, targets));
        return 0;
    }

    if (command == "graph")
    {
        var graph = projects.Select(p => new { p.Path, p.IsTest, References = p.References.Order(StringComparer.Ordinal) });
        Console.WriteLine(format == "html" ? Outputs.Graph(projects, config, build)
            : JsonSerializer.Serialize(new { Projects = graph, config.Components, config.Deployments }, options));
        return 0;
    }

    if (command is "record" or "index")
    {
        foreach (var test in scope.Where(p => p.IsTest))
        {
            var tests = await index.LoadAsync(test, true, !incremental);
            Console.WriteLine($"{test.Path}: {tests?.Length ?? 0} tests indexed.");
            if (command == "record")
            {
                await Recorder.RecordAsync(test, projects, index, repository.Changes.Length == 0 ? repository.MergeBase : null, signingKey, incremental);
            }
        }

        return 0;
    }

    var benchmark = command == "benchmark";
    var discoveryMs = 0d;
    var discovered = 0;
    if (benchmark)
    {
        timer.Restart();
        var tests = await index.LoadAsync(scope.Single(), true, true)
            ?? throw new InvalidOperationException("Benchmark requires an Impact-aware test host.");
        discoveryMs = timer.Elapsed.TotalMilliseconds;
        discovered = tests.Length;
    }

    var pruneSemantic = semantic || mode == "aggressive";
    semantic |= mode is "balanced" or "aggressive";
    coverage |= mode == "aggressive";
    var source = full || upstream.Count > 0 ? new SourceImpact() : await SourceImpact.ReadAsync(repository, inspect ? null : changes);
    if (benchmark || (semantic || coverage) && source.Precise)
    {
        var closure = new HashSet<string>(scope.Where(p => p.IsTest).Select(p => p.Path), Repository.PathsComparer);
        var pending = new Queue<string>(closure);
        var byPath = projects.ToDictionary(p => p.Path, Repository.PathsComparer);
        while (pending.TryDequeue(out var path))
        {
            if (byPath.TryGetValue(path, out var dependency))
            {
                foreach (var reference in dependency.References.Where(closure.Add))
                {
                    pending.Enqueue(reference);
                }
            }
        }

        timer.Restart();
        var workspace = new WorkspaceAnalysis();
        source = await workspace.LoadAsync(source, projects.Where(p => closure.Contains(p.Path)).ToArray(), configuration, runtime, dataRoot, token, benchmark);
        if (benchmark)
        {
            var semanticMs = timer.Elapsed.TotalMilliseconds;
            var symbols = source.Snapshot().Calls.Count;
            Console.WriteLine(JsonSerializer.Serialize(new { Version = 1, project, configuration, runtime,
                Projects = projects.Length, discovered, symbols, graphMs, discoveryMs, semanticMs, workspace.CacheHits, workspace.CacheMisses }, options));
            return symbols > 0 && discovered > 0 ? 0 : 1;
        }
    }

    var planner = new TestPlanner(projects, config, build, active, changes, source, coverage, pruneSemantic,
        full ? null : await ContractSignals.ReadAsync(repository, config.DiscoverServices), semantic);
    var runner = new Runner(scope, index, planner,
        build.Where(p => project == null || p.Project == project).ToArray(), repository.MergeBase);
    var selected = await runner.SelectAsync(command, semantic, coverage, manifest, shadow);
    if (command == "select")
    {
        if (manifest != null && explainSelection)
        {
            var lines = runner.Included.SelectMany(p => p.Value.Select(t => $"  {t.Key} <- {t.Value}"));
            var count = runner.Included.Sum(p => p.Value.Count);
            var total = count + runner.Excluded.Sum(p => p.Value.Length);
            var summary = runner.Included.Count == 0
                ? "Impact could not narrow the selection. Running all matching tests."
                : $"Impact selected {count} of {total} tests before filters and prerequisites.";
            await File.WriteAllLinesAsync(manifest + ".explanation", lines.Prepend(summary));
        }

        return manifest == null ? 2 : 0;
    }

    if (command == "explore")
    {
        var destination = report ?? Path.Combine(dataRoot, "impact.html");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await TestIndex.SaveAsync(destination, Explorer.Render(scope, selected, runner, history.Read(), repository));
        Console.WriteLine(destination);
        if (open)
        {
            using var browser = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                new Uri(destination).AbsoluteUri) { UseShellExecute = true });
        }

        return 0;
    }

    if (solution != null)
    {
        Console.WriteLine(Outputs.SolutionFilter(solution, selected));
        return 0;
    }

    if (format == "github-matrix")
    {
        var include = selected.Where(p => p.IsTest).Select(p => new { p.Project, p.BuildOnly });
        Console.WriteLine(JsonSerializer.Serialize(new { include }, options));
        return 0;
    }

    if (why != null)
    {
        foreach (var (path, tests) in runner.Included)
        {
            if (!path.Contains(why, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var id in tests.Keys.Where(id => !id.Contains(why, StringComparison.OrdinalIgnoreCase)).ToArray())
                {
                    tests.Remove(id);
                }
            }
        }

        selected = selected.Where(item => item.Project.Contains(why, StringComparison.OrdinalIgnoreCase)
            || runner.Included.GetValueOrDefault(item.Project) is { Count: > 0 }).ToArray();
    }

    if (format == "json")
    {
        Console.WriteLine(JsonSerializer.Serialize(selected.Select(p => new
        {
            Version = 1, p.Project, p.IsTest, p.Reason, p.ExcludedComponents, p.BuildOnly,
            Confidence = full || p.Reason is "Unindexed candidate" or "Unreadable recording" ? "fallback" : pruneSemantic || coverage ? "inferred" : p.ComponentOnly ? "declared" : "project",
            Tests = runner.Included.GetValueOrDefault(p.Project)
        }), options));
        return 0;
    }

    foreach (var item in selected)
    {
        Console.WriteLine(command == "list" ? item.Project : $"{item.Project} <- {item.Reason}");
        if (command == "explain" && runner.Included.TryGetValue(item.Project, out var ids))
        {
            foreach (var (id, reason) in ids)
            {
                Console.WriteLine($"  {id} <- {reason}");
            }
        }
    }

    if (command == "build")
    {
        return await Runner.BuildAsync(selected.Select(p => p.Project));
    }

    if (command != "run")
    {
        return 0;
    }

    var exit = await runner.RunAsync(selected, shadow, fallback, parallel, filter);
    if (shadow)
    {
        await history.RecordAsync(runner, repository, active, report);
        if (!runner.Complete && exit == 0)
        {
            Console.Error.WriteLine("Incomplete shadow validation. Full selection required.");
            return 1;
        }
    }

    return exit;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Impact cancelled.");
    return 130;
}
catch (Exception error)
{
    Console.Error.WriteLine($"TUnit Impact failed. {error.Message}");
    return 1;
}
