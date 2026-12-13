using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Build.Locator;
using TUnit.Cli;

const string usage = """
    TUnit Impact (experimental beta, subject to breaking changes)
    dotnet tunit impact [list|explain|run|validate] [--base <revision>] [--json]
    dotnet tunit impact graph
    dotnet tunit impact list --format github-matrix [--base <revision>]
    Includes local changes and untracked files. The default base is origin/main.
    Run uses dotnet test in Microsoft.Testing.Platform mode.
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
for (var i = 1; i < args.Length; i++)
{
    switch (args[i])
    {
        case "list" or "explain" or "run" or "validate" or "graph" when i == 1:
            command = args[i];
            break;
        case "--base" when i + 1 < args.Length && command is not ("graph" or "validate"):
            baseline = args[++i];
            break;
        case "--json" when command is "list" or "explain":
            format = "json";
            break;
        case "--format" when command == "list" && i + 1 < args.Length && args[i + 1] == "github-matrix":
            format = args[++i];
            break;
        default:
            Console.Error.WriteLine(usage);
            return 2;
    }
}

Console.Error.WriteLine("TUnit Impact is experimental. Commands and configuration may change based on feedback.");
try
{
    var inspect = command is "validate" or "graph";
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
    var projects = ProjectReader.Read(repository);
    var selected = Impact.Analyze(projects, config, inspect ? [] : repository.Changes);
    if (command == "validate")
    {
        Console.WriteLine($"Validated {projects.Length} projects and {config.Components.Count} components.");
        return 0;
    }

    if (command == "graph")
    {
        var graph = projects.Select(p => new { p.Path, p.IsTest, References = p.References.Order(StringComparer.Ordinal) });
        Console.WriteLine(JsonSerializer.Serialize(new { Projects = graph, config.Components }, options));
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
        Console.WriteLine(JsonSerializer.Serialize(selected, options));
        return 0;
    }

    foreach (var item in selected)
    {
        Console.WriteLine(command == "list" ? item.Project : $"{item.Project} <- {item.Reason}");
    }

    if (command == "run")
    {
        foreach (var item in selected.Where(p => p.IsTest))
        {
            var start = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false,
                ArgumentList = { "test", "--project", Path.GetFullPath(item.Project) }
            };
            start.Environment["TUNIT_IMPACT_EXCLUDED_COMPONENTS"] = string.Join(';', item.ExcludedComponents);
            using var process = Process.Start(start)!;
            await process.WaitForExitAsync();
            if (process.ExitCode != 0)
            {
                Console.Error.WriteLine($"dotnet test failed for {item.Project} (exit {process.ExitCode}).");
                return process.ExitCode;
            }
        }
    }

    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine($"TUnit Impact failed. {error.Message}");
    return 1;
}
