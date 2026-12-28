using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Build.Locator;
using TUnit.Engine.ImpactData;
using TUnit.ImpactAnalysis;

var request = await JsonSerializer.DeserializeAsync(Console.OpenStandardInput(), ImpactRequestJson.Default.ImpactRequest)
    ?? throw new InvalidDataException("Missing Impact request.");
var command = request.Action;
var baseline = request.Value("base") ?? "origin/main";
var format = request.Has("json") ? "json" : request.Has("html") ? "html" : request.Value("format") ?? "text";
var manifest = request.Manifest;
var requestedProjects = (request.Options.GetValueOrDefault("project") ?? []).Distinct(Repository.PathsComparer).ToArray();
var project = requestedProjects.Length == 1 ? requestedProjects[0] : null;
var requestedProjectSet = requestedProjects.Length > 0 ? requestedProjects.ToHashSet(Repository.PathsComparer) : null;
var cacheCommand = request.Value("cache");
var why = request.Value("why");
var open = request.Has("open");
var shadow = request.Has("shadow");
var explainSelection = request.Has("explain");
var parallel = int.Parse(request.Value("parallel") ?? "1", System.Globalization.CultureInfo.InvariantCulture);
var filter = request.Value("treenode-filter");
var incremental = request.Has("incremental");
var upstream = request.Options.GetValueOrDefault("upstream") ?? [];
var mode = request.Value("mode") ?? "conservative";
var configuration = request.Value("configuration") ?? "Debug";
var runtime = request.Value("runtime");
var workers = request.Value("workers") is { } countText
    ? int.Parse(countText, System.Globalization.CultureInfo.InvariantCulture)
    : Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
var verbose = request.Has("verbose");
var semantic = request.Has("semantic");
var reachable = request.Has("reachable");
var coverage = request.Has("coverage");
string? FullPath(string key) => request.Value(key) is { } value ? Path.GetFullPath(value) : null;
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};
var token = cancellation.Token;
TestIndex.Token = token;
Repository.Token = token;
try
{
    var solution = FullPath("solution");
    var impactExport = FullPath("impact-export");
    var exchange = FullPath("archive");
    var report = FullPath("report");
    var signingKey = FullPath("signing-key");
    TestIndex.NoBuild = request.Has("no-build");
    if (shadow && requestedProjects.Length > 1)
    {
        // Validation history has one entry per project and one for the whole repository. A run of several projects
        // would otherwise be recorded as repository-wide verification of projects it never ran.
        throw new InvalidDataException("--shadow validates one --project or the whole repository. Run it once per project.");
    }

    if (command == "watch")
    {
        return await Tooling.WatchAsync(request, token);
    }

    if (command == "init")
    {
        Directory.SetCurrentDirectory((await Repository.GitAsync(".", "rev-parse", "--show-toplevel")).TrimEnd('\r', '\n'));
        await Tooling.InitAsync();
        return 0;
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
    var cache = CacheFile.ConfiguredDirectory(repository.Root, Environment.GetEnvironmentVariable("TUNIT_IMPACT_CACHE"))
        ?? (await Repository.GitAsync(repository.Root, "rev-parse", "--git-path", "tunit-impact")).TrimEnd('\r', '\n');
    var cacheRoot = Path.Combine(Path.GetFullPath(cache), "v2");
    var variant = CacheFile.Digest(configuration + "\0" + runtime + "\0" + Environment.OSVersion.Platform);
    var dataRoot = Path.Combine(cacheRoot, variant);
    var policy = semantic || coverage ? $"{mode}-explicit-{semantic}-{coverage}{(reachable ? "-reachable" : "")}" : mode;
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
    var scope = projects.Where(p => requestedProjectSet == null || requestedProjectSet.Contains(p.Path)).ToArray();
    if (shadow)
    {
        await history.BeginAsync(repository);
    }

    var native = manifest == null ? null : TestIndex.Read(manifest);
    var declaredFiles = await index.FindDeclaredFilesAsync(scope, changes, command == "run", native);
    var build = Impact.Analyze(projects, config, changes, active, deleted, declaredFiles, packageConsumers, upstream);
    if (native != null)
    {
        // Analyze can mark additional test projects through component configuration.
        scope = scope.Where(p => p.Assemblies.Contains(native.Assembly)).ToArray();
        if (scope.Length != 1 || !scope[0].IsTest)
        {
            throw new InvalidDataException($"Cannot identify a unique project for {native.Assembly}.");
        }
    }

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

    foreach (var requested in requestedProjects)
    {
        if (!projects.Any(p => Repository.PathsComparer.Equals(p.Path, requested) && p.IsTest))
        {
            throw new InvalidDataException($"Unknown test project '{requested}'.");
        }
    }

    if (command == "benchmark" && requestedProjects.Length != 1)
    {
        throw new InvalidDataException("Benchmark requires a single --project.");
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
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        foreach (var (name, component) in config.Components)
        {
            foreach (var glob in component.Files.Intersect(component.FallbackFiles, comparer))
            {
                Console.WriteLine($"Warning: component '{name}' lists '{glob}' in both files and fallbackFiles. The direct match takes precedence.");
            }
        }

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

        // Prime the semantic call index (and reachability graph) even on a clean tree (#8200).
        if (command == "index" && semantic)
        {
            var candidates = WorkspaceAnalysis.ProjectsInScope(projects, scope, [], []);
            timer.Restart();
            var workspace = new WorkspaceAnalysis(reachable: true);
            if (verbose)
            {
                Console.Error.WriteLine($"{ImpactRequest.SemanticProgress} {candidates.Length} of {projects.Length} projects in scope.");
            }

            await workspace.LoadAsync(new SourceImpact(), candidates, projects, configuration, runtime, dataRoot, token, verbose);
            if (verbose || timer.Elapsed.TotalSeconds >= 30)
            {
                Console.Error.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"{ImpactRequest.SemanticProgress} workspace loads {workspace.WorkspaceLoads}, cache hits {workspace.CacheHits}, cache misses {workspace.CacheMisses}, files indexed {workspace.FilesIndexed}, {timer.Elapsed.TotalSeconds:F1} s (workspace {workspace.WorkspaceLoadMs / 1000:F2} s, compilation {workspace.CompilationMs / 1000:F2} s, generators {workspace.GeneratorMs / 1000:F2} s, binding {workspace.BindingMs / 1000:F2} s)."));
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
    var source = full || upstream.Length > 0 ? new SourceImpact() : await SourceImpact.ReadAsync(repository, inspect ? null : changes, reachable, projects, declaredFiles);
    if (benchmark || semantic || coverage)
    {
        // A project that uses a file outside the analysis keeps all its tests, so do not load it.
        var changeScope = new ChangeScope(projects, changes, source);
        var judged = source.CanNarrow ? scope.Where(p => !changeScope.ChangesBuild(p) && !changeScope.Relevant(p).Any(source.IsUnsupported)).ToArray() : scope;
        var analyzed = judged;
        // Without a current index there are no tests to select, so analysis could not change the plan.
        // An application edit makes the index of every dependent test project stale.
        if (!benchmark && source.CanNarrow && native == null && !Runner.Discovers(command, scope.Length, impactExport != null))
        {
            var indexed = new List<ProjectInfo>();
            foreach (var test in judged.Where(p => p.IsTest))
            {
                if (await index.LoadAsync(test, false, false) is { Length: > 0 })
                {
                    indexed.Add(test);
                }
            }

            analyzed = indexed.ToArray();
            var missing = judged.Where(p => p.IsTest).Except(analyzed).Select(p => $"{p.Path}: {index.MissingReason(p)}").ToArray();
            if (missing.Length > 0)
            {
                Console.Error.WriteLine($"{ImpactRequest.SemanticProgress} skipped {missing.Length} test projects without a current index " +
                    $"({string.Join("; ", missing)}). Run 'tunit-impact index' after editing to select individual tests.");
            }
        }

        var candidates = benchmark || source.CanNarrow
            ? WorkspaceAnalysis.ProjectsInScope(projects, analyzed, build, changes.Where(file => projects.Any(p => ChangeScope.Owns(p, file))).ToArray())
            : [];
        timer.Restart();
        var workspace = new WorkspaceAnalysis(reachable);
        var progress = explainSelection || verbose;
        if (progress)
        {
            Console.Error.WriteLine($"{ImpactRequest.SemanticProgress} {candidates.Length} of {projects.Length} projects in scope.");
        }

        source = await workspace.LoadAsync(source, candidates, projects, configuration, runtime, dataRoot, token, progress);
        if (progress)
        {
            // Each of these keeps every test of the projects that use it.
            foreach (var file in changes.Where(file => source.OpaqueReason(file) != null && projects.Any(p => ChangeScope.Owns(p, file))).Order(StringComparer.Ordinal))
            {
                Console.Error.WriteLine($"{ImpactRequest.SemanticProgress} {file} cannot be compared: {source.OpaqueReason(file)}");
            }
        }
        // Explain a long wait even when nobody asked for progress.
        if (progress || timer.Elapsed.TotalSeconds >= 30)
        {
            Console.Error.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{ImpactRequest.SemanticProgress} workspace loads {workspace.WorkspaceLoads}, cache hits {workspace.CacheHits}, cache misses {workspace.CacheMisses}, files indexed {workspace.FilesIndexed}, {timer.Elapsed.TotalSeconds:F1} s (workspace {workspace.WorkspaceLoadMs / 1000:F2} s, compilation {workspace.CompilationMs / 1000:F2} s, generators {workspace.GeneratorMs / 1000:F2} s, binding {workspace.BindingMs / 1000:F2} s)."));
        }

        if (benchmark)
        {
            var semanticMs = timer.Elapsed.TotalMilliseconds;
            var symbols = source.Snapshot().Calls.Count;
            Console.WriteLine(JsonSerializer.Serialize(new { Version = 1, project, configuration, runtime,
                Projects = projects.Length, ScopedProjects = candidates.Length, workspace.WorkspaceLoads, discovered, symbols,
                graphMs, discoveryMs, semanticMs, workspace.WorkspaceLoadMs, workspace.CompilationMs, workspace.GeneratorMs, workspace.BindingMs,
                workspace.CacheHits, workspace.CacheMisses, workspace.FilesIndexed }, options));
            return symbols > 0 && discovered > 0 ? 0 : 1;
        }
    }

    var selectionTimer = System.Diagnostics.Stopwatch.StartNew();
    var planner = new TestPlanner(projects, config, build, active, changes, source, coverage, pruneSemantic,
        full ? null : await ContractSignals.ReadAsync(repository, config.DiscoverServices), semantic);
    var runner = new Runner(scope, index, planner,
        build.Where(p => requestedProjectSet == null || requestedProjectSet.Contains(p.Project)).ToArray(), repository.MergeBase);
    var selected = await runner.SelectAsync(command, semantic, coverage, manifest, native, shadow, exportPlans: impactExport != null);
    selectionTimer.Stop();
    if (verbose)
    {
        Console.Error.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{ImpactRequest.SemanticProgress} timing: msbuild evaluation {graphMs / 1000:F2} s, reachability/selection {selectionTimer.Elapsed.TotalSeconds:F2} s."));
    }

    if (impactExport != null)
    {
        var exported = await PlanExporter.ExportAsync(impactExport, scope, selected, runner, index, full, pruneSemantic, coverage, token);
        if (format == "json")
        {
            Console.WriteLine(JsonSerializer.Serialize(exported, options));
        }
        else
        {
            foreach (var item in exported)
            {
                var target = item.Framework != null ? $" [{item.Framework}]" : "";
                if (item.Plan != null)
                {
                    var status = item.Empty ? $"empty, 0/{item.TotalTests} tests" : $"{item.SelectedTests}/{item.TotalTests} tests";
                    Console.WriteLine($"{item.Project}{target} -> {item.Plan} ({status})");
                }
                else if (item.Empty)
                {
                    Console.WriteLine($"{item.Project}{target} -> empty ({item.Reason})");
                }
                else
                {
                    Console.WriteLine($"{item.Project}{target} -> (no plan: {item.Reason})");
                }
            }
        }

        return 0;
    }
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
        var include = selected.Where(p => p.IsTest).Select(p => new { p.Project, p.BuildOnly, p.TargetFrameworks, p.ActiveComponents, p.RunAll });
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
            Version = 1, p.Project, p.IsTest, p.Reason, p.ExcludedComponents, p.BuildOnly, p.TargetFrameworks, p.ActiveComponents, p.RunAll,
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
