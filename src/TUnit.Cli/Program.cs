using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Build.Locator;
using TUnit.Cli;

const string usage = """
    TUnit Impact (experimental beta, subject to breaking changes)
    dotnet tunit impact [list|explain|run|deploy] [--base <revision>] [--semantic] [--coverage]
    dotnet tunit impact run [--shadow]
    dotnet tunit impact list [--json|--format github-matrix|--solution <solution>]
    dotnet tunit impact graph [--html] [--base <revision>]
    dotnet tunit impact validate|generate|index|record [--project <repository-relative path>]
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
var shadow = false;
var semantic = false;
var coverage = false;
for (var i = 1; i < args.Length; i++)
{
    switch (args[i])
    {
        case "list" or "explain" or "run" or "validate" or "graph" or "generate" or "index" or "deploy" or "record" or "select" when i == 1:
            command = args[i];
            break;
        case "--base" when i + 1 < args.Length:
            baseline = args[++i];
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
        case "--shadow":
            command = "run";
            shadow = true;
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

Console.Error.WriteLine("TUnit Impact is experimental. Commands and configuration may change based on feedback.");
try
{
    var inspect = command is "validate" or "generate" or "index" or "record" || command == "graph" && format != "html";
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
    BuildInputs.AddAspireResources(config, repository.Root);
    var projects = ProjectReader.Read(repository);
    var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var changes = inspect ? [] : await BuildInputs.ChangesAsync(repository, projects);
    // Deleted files no longer appear in evaluated wildcards, even if a component glob matches.
    var deleted = inspect ? null : repository.Changes.FirstOrDefault(p => !File.Exists(p));
    var cache = (await Repository.GitAsync(repository.Root, "rev-parse", "--git-path", "tunit-impact")).TrimEnd('\r', '\n');
    var index = new TestIndex(Path.Combine(Path.GetFullPath(cache), "v1"));
    var scope = projects.Where(p => project == null || p.Path == project).ToArray();
    var declaredFiles = await index.FindDeclaredFilesAsync(scope, changes, command == "run", manifest);
    var build = Impact.Analyze(projects, config, changes, active, deleted, declaredFiles);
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

    if (command == "validate")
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
            var tests = await index.LoadAsync(test, true, true);
            Console.WriteLine($"{test.Path}: {tests?.Length ?? 0} tests indexed.");
            if (command == "record")
            {
                await Recorder.RecordAsync(test, projects, index, repository.Changes.Length == 0 ? repository.MergeBase : null);
            }
        }

        return 0;
    }

    var source = full ? new SourceImpact() : await SourceImpact.ReadAsync(repository, projects, semantic);
    var planner = new TestPlanner(projects, config, build, active, changes, source, coverage);
    var runner = new Runner(scope, index, planner,
        build.Where(p => project == null || p.Project == project).ToArray(), repository.MergeBase);
    var selected = await runner.SelectAsync(command, semantic, coverage, manifest, shadow);
    if (command == "select")
    {
        return manifest == null ? 2 : 0;
    }

    if (solution != null)
    {
        Console.WriteLine(Outputs.SolutionFilter(solution, selected));
        return 0;
    }

    if (format == "github-matrix")
    {
        var include = selected.Where(p => p.IsTest).Select(p => new { p.Project });
        Console.WriteLine(JsonSerializer.Serialize(new { include }, options));
        return 0;
    }

    if (format == "json")
    {
        Console.WriteLine(JsonSerializer.Serialize(selected.Select(p => new
        {
            p.Project, p.IsTest, p.Reason, p.ExcludedComponents, Tests = runner.Included.GetValueOrDefault(p.Project)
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

    return command == "run" ? await runner.RunAsync(selected, shadow) : 0;
}
catch (Exception error)
{
    Console.Error.WriteLine($"TUnit Impact failed. {error.Message}");
    return 1;
}
