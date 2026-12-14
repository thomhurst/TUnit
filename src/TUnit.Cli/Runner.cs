using System.Text.Json;
using TUnit.Engine.ImpactData;

namespace TUnit.Cli;

internal sealed class Runner(ProjectInfo[] projects, TestIndex index, TestPlanner planner, Selection[] build, string baseline)
{
    internal readonly List<ImpactOutcome> Outcomes = [];
    internal bool Complete { get; private set; } = true;
    private readonly Dictionary<string, string[]> _excluded = [];
    internal IReadOnlyDictionary<string, string[]> Excluded => _excluded;
    internal readonly Dictionary<string, Dictionary<string, string>> Included = [];

    public async Task<Selection[]> SelectAsync(string command, bool semantic, bool coverage, string? manifest, bool shadow)
    {
        var selections = build.ToDictionary(p => p.Project, Repository.PathsComparer);
        var native = manifest == null ? null : TestIndex.Read(manifest);
        if (native != null && projects.Count(p => p.Assemblies.Contains(native.Assembly)) != 1)
        {
            throw new InvalidDataException($"Cannot identify a unique project for {native.Assembly}.");
        }

        foreach (var project in projects.Where(p => p.IsTest && (native == null || p.Assemblies.Contains(native.Assembly))))
        {
            var historyFile = Path.Combine(index.DirectoryFor(project), "observations.bin");
            var recording = await CacheFile.ReadAsync<Recorder.Recording>(historyFile, TestIndex.Token);
            var recorded = recording != null || File.Exists(historyFile);
            if (recorded && recording == null)
            {
                selections[project.Path] = new Selection(project.Path, true, "Unreadable recording", []);
                if (manifest != null)
                {
                    await File.WriteAllTextAsync(manifest + ".excluded", "[]");
                }

                continue;
            }

            var hasLinks = project.Sources.Where(File.Exists).Any(f => File.ReadLines(f).Any(line =>
                line.Contains("Covers", StringComparison.Ordinal) || line.Contains("AlwaysRun", StringComparison.Ordinal)));
            var candidate = hasLinks || recorded || semantic || coverage || shadow;
            var discover = command == "run" && candidate || command == "explore" && projects.Length == 1;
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
            var canPrune = recording is { Complete: true } && recording.Baseline == baseline &&
                recording.Fingerprint == TestIndex.Fingerprint(project) && planner.CoversChanges(recording.Instrumented);
            // TFM-specific links can differ for a shared test ID. Include the union.
            var groups = tests.GroupBy(t => t.Id).ToArray();
            var keep = new Dictionary<string, string>();
            // Runtime hooks, data factories and dispatch can execute changed code without an explicit call.
            var confined = planner.OnlyTestSourcesChanged(project);
            var sharedSetup = planner.SetupMayReachChange(project, confined);
            var testEdits = semantic && confined && !sharedSetup;
            foreach (var group in groups.OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var reason = group.Select(t => planner.Reason(project, t, history, canPrune, testEdits, sharedSetup)).FirstOrDefault(r => r != null);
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
            else if (testEdits)
            {
                // Removed tests or unused helpers leave no test to run, but the project must still build.
                selections[project.Path] = new Selection(project.Path, true, "Build check (no affected tests)", [], BuildOnly: true);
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

    public async Task<int> RunAsync(Selection[] selections, bool shadow, bool fallback)
    {
        var exit = 0;
        foreach (var project in projects.Where(p => p.IsTest))
        {
            var selection = selections.FirstOrDefault(p => p.Project == project.Path);
            if (selection == null && !shadow && !fallback)
            {
                continue;
            }

            if (selection is { BuildOnly: true } && !shadow && !fallback)
            {
                var built = await TestIndex.ExecuteAsync(TestIndex.Dotnet("build", Path.GetFullPath(project.Path)), allowFailure: true);
                if (built != 0)
                {
                    exit = built;
                    Console.Error.WriteLine($"dotnet build failed for {project.Path} (exit {built}).");
                    break;
                }

                continue;
            }

            var temp = Directory.CreateTempSubdirectory("impact-run-");
            try
            {
                var start = TestIndex.Dotnet("test", "--project", Path.GetFullPath(project.Path));
                if (!fallback && _excluded.TryGetValue(project.Path, out var excluded))
                {
                    var file = Path.Combine(temp.FullName, "excluded.json");
                    await File.WriteAllTextAsync(file, JsonSerializer.Serialize(excluded));
                    start.Environment["TUNIT_IMPACT_EXCLUSIONS"] = file;
                }
                else if (!fallback && !shadow && selection != null)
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

                if (shadow && index.WithoutMetadata.Contains(project.Path))
                {
                    // Without Impact metadata the project writes no receipt. The plan always
                    // selects such a project in full, so it cannot hide a missed failure.
                    Console.Error.WriteLine($"Shadow validation skipped {project.Path}: no Impact metadata.");
                }
                else if (shadow)
                {
                    Complete &= _excluded.ContainsKey(project.Path);
                    var receipts = temp.GetFiles("*.receipt");
                    var count = Outcomes.Count;
                    var matched = new HashSet<(string, string?)>();
                    foreach (var file in receipts)
                    {
                        var receipt = JsonSerializer.Deserialize(await File.ReadAllTextAsync(file.FullName), ImpactJson.Default.ImpactReceipt)!;
                        if (project.Assemblies.Contains(receipt.Assembly))
                        {
                            Complete &= receipt.Complete && receipt.Outcomes.Length > 0 &&
                                matched.Add((receipt.Assembly, receipt.Framework));
                            Outcomes.AddRange(receipt.Outcomes.Select(o => o with { Id = project.Path + " / " + o.Id, Excluded = selection == null || o.Excluded }));
                        }
                    }

                    Complete &= matched.Count == Math.Max(1, project.Outputs.Count) && Outcomes.Count > count && (code == 0 || Outcomes.Skip(count).Any(o => o.Failed));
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
