using System.Text.Json;
using TUnit.Engine.ImpactData;

namespace TUnit.Cli;

internal sealed class Runner(ProjectInfo[] projects, TestIndex index, TestPlanner planner, Selection[] build, string baseline)
{
    private readonly Dictionary<string, string[]> _excluded = [];
    internal readonly Dictionary<string, Dictionary<string, string>> Included = [];

    public async Task<Selection[]> SelectAsync(string command, bool semantic, bool coverage, string? manifest, bool shadow)
    {
        var selections = build.ToDictionary(p => p.Project, Repository.PathsComparer);
        var native = manifest == null ? null : TestIndex.Read(manifest);
        if (native != null && projects.Count(p => p.Assembly == native.Assembly) != 1)
        {
            throw new InvalidDataException($"Cannot identify a unique project for {native.Assembly}.");
        }

        foreach (var project in projects.Where(p => p.IsTest && (native == null || native.Assembly == p.Assembly)))
        {
            var historyFile = Path.Combine(index.DirectoryFor(project), "observations.json");
            var recording = File.Exists(historyFile)
                ? JsonSerializer.Deserialize<Recorder.Recording>(await File.ReadAllTextAsync(historyFile))
                : null;
            var recorded = recording != null;
            var hasLinks = project.Sources.Where(File.Exists).Any(f => File.ReadLines(f).Any(line =>
                line.Contains("Covers", StringComparison.Ordinal) || line.Contains("AlwaysRun", StringComparison.Ordinal)));
            var candidate = hasLinks || recorded || semantic || coverage || shadow;
            var discover = command == "run" && candidate;
            var tests = native?.Tests ?? await index.LoadAsync(project, discover, false);
            if (tests == null || tests.Length == 0 && native == null)
            {
                if (candidate && !selections.ContainsKey(project.Path))
                {
                    selections.TryAdd(project.Path, new Selection(project.Path, true, "Unindexed candidate", []));
                }

                continue;
            }

            // Historical hits can always add tests. Only allow negative evidence
            // from a clean recording at this exact baseline with the same test inputs.
            var history = recording?.Hits ?? [];
            var canPrune = recording?.Baseline == baseline && recording.Fingerprint == TestIndex.Fingerprint(project);
            // TFM-specific links can differ for a shared test ID. Include the union.
            var groups = tests.GroupBy(t => t.Id).ToArray();
            var keep = new Dictionary<string, string>();
            var testEdits = semantic && planner.OnlyTestBodiesChanged(project, tests);
            foreach (var group in groups.OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var reason = group.Select(t => planner.Reason(project, t, history, canPrune, testEdits)).FirstOrDefault(r => r != null);
                if (reason != null)
                {
                    keep.Add(group.Key, reason);
                }
            }

            Included[project.Path] = keep;
            _excluded[project.Path] = groups.Select(g => g.Key).Except(keep.Keys).ToArray();
            if (keep.Count > 0)
            {
                selections.TryAdd(project.Path, new Selection(project.Path, true, "Test dependency", []));
            }
            else
            {
                selections.Remove(project.Path);
            }

            if (manifest != null)
            {
                await File.WriteAllTextAsync(manifest + ".excluded", JsonSerializer.Serialize(_excluded[project.Path]));
            }
        }

        if (manifest != null && !File.Exists(manifest + ".excluded"))
        {
            throw new InvalidDataException("No matching test project in the Impact manifest.");
        }

        return selections.Values.OrderBy(s => s.Project, StringComparer.Ordinal).ToArray();
    }

    public async Task<int> RunAsync(Selection[] selections, bool shadow)
    {
        var exit = 0;
        foreach (var project in projects.Where(p => p.IsTest))
        {
            var selection = selections.FirstOrDefault(p => p.Project == project.Path);
            if (selection == null && !shadow)
            {
                continue;
            }

            var temp = Directory.CreateTempSubdirectory("impact-run-");
            try
            {
                var start = TestIndex.Dotnet("test", "--project", Path.GetFullPath(project.Path));
                if (_excluded.TryGetValue(project.Path, out var excluded))
                {
                    var file = Path.Combine(temp.FullName, "excluded.json");
                    await File.WriteAllTextAsync(file, JsonSerializer.Serialize(excluded));
                    start.Environment["TUNIT_IMPACT_EXCLUSIONS"] = file;
                }
                else if (!shadow && selection != null)
                {
                    start.Environment["TUNIT_IMPACT_EXCLUDED_COMPONENTS"] = string.Join(';', selection.ExcludedComponents);
                }

                if (shadow)
                {
                    start.Environment["TUNIT_IMPACT_SHADOW"] = temp.FullName;
                }

                var code = await TestIndex.ExecuteAsync(start, allowFailure: true);
                if (code != 0)
                {
                    exit = code;
                    Console.Error.WriteLine($"dotnet test failed for {project.Path} (exit {code}).");
                    if (!shadow)
                    {
                        break;
                    }
                }

                foreach (var failure in temp.GetFiles().Where(f => f.Name != "excluded.json"))
                {
                    Console.Error.WriteLine($"Impact would have skipped failing test: {await File.ReadAllTextAsync(failure.FullName)}");
                }
            }
            finally
            {
                temp.Delete(true);
            }
        }

        return exit;
    }
}
