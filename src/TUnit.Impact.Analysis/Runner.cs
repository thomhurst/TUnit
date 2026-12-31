using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;
using TUnit.Engine.ImpactData;

namespace TUnit.ImpactAnalysis;

internal sealed class Runner(ProjectInfo[] projects, TestIndex index, TestPlanner planner, Selection[] build, string baseline)
{
    internal readonly List<ImpactOutcome> Outcomes = [];
    internal bool Complete { get; private set; } = true;
    private readonly Dictionary<string, string[]> _excluded = [];
    internal IReadOnlyDictionary<string, string[]> Excluded => _excluded;
    internal readonly Dictionary<string, Dictionary<string, string>> Included = [];

    internal static bool Discovers(string command, int scope, bool exportPlans = false) =>
        command == "run" || exportPlans || command == "explore" && scope == 1;

    public async Task<Selection[]> SelectAsync(string command, bool semantic, bool coverage, string? manifest, ImpactManifest? native, bool shadow, bool exportPlans = false)
    {
        var selections = build.ToDictionary(p => p.Project, Repository.PathsComparer);
        foreach (var project in projects.Where(p => p.IsTest))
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

            var hasLinks = project.Sources.Where(File.Exists).Any(f => File.ReadLines(f).Any(Impact.DeclaresLink));
            var candidate = hasLinks || recorded || semantic || coverage || shadow;
            var discover = Discovers(command, projects.Length, exportPlans) && (candidate || command == "explore" || (exportPlans && selections.ContainsKey(project.Path)));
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
                recording.Fingerprint == TestIndex.Fingerprint(project) && planner.CoversChanges(recording.Instrumented, project);
            // A recording cannot see into another process, so it is no evidence for a test or hook that may start one.
            var observesAll = canPrune && recording!.Shared != null && !planner.MayLeaveProcess(project);
            // An older recording does not say which calls came from hooks and fixtures that several tests share.
            var shared = canPrune && recording!.Shared != null && planner.Observes(recording.Shared);
            var idle = observesAll
                ? history.Where(pair => pair.Value.Length == 0).Select(pair => pair.Key).Except(recording!.Skipped ?? []).ToHashSet() : [];
            // TFM-specific links can differ for a shared test ID. Include the union.
            var groups = tests.GroupBy(t => t.Id).ToArray();
            var keep = new Dictionary<string, string>();
            // Runtime hooks, data factories and dispatch can execute changed code without an explicit call.
            var confined = planner.OnlyTestSourcesChanged(project);
            var sharedSetup = shared || planner.SetupMayReachChange(project, confined, observesAll);
            var testEdits = semantic && confined && !sharedSetup;
            foreach (var group in groups.OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var reason = group.Select(t => planner.Reason(project, t, history, canPrune, testEdits, sharedSetup, idle.Contains(t.Id))).FirstOrDefault(r => r != null);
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
            else if (testEdits || planner.ChangesInputs(project))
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

    internal double ExecutionWallMs { get; private set; }
    internal double EstimatedAvoidableWallMs { get; private set; }

    // One solution build lets MSBuild schedule shared references exactly once before test hosts start.
    internal static async Task<int> BuildAsync(IEnumerable<string> paths)
    {
        var roots = paths.Distinct(Repository.PathsComparer).Select(Path.GetFullPath).ToArray();
        if (roots.Length == 0)
        {
            return 0;
        }

        // The SDK does not support --runtime for a solution build.
        if (roots.Length == 1 || TestIndex.Runtime != null)
        {
            foreach (var root in roots)
            {
                var code = await TestIndex.ExecuteAsync(TestIndex.Dotnet("build", root), allowFailure: true);
                if (code != 0)
                {
                    return code;
                }
            }

            return 0;
        }

        var temp = Directory.CreateTempSubdirectory("impact-build-");
        try
        {
            var solution = Path.Combine(temp.FullName, "Impact.slnx");
            new XElement("Solution", roots.Select(path =>
                new XElement("Project", new XAttribute("Path", Path.GetRelativePath(temp.FullName, path))))).Save(solution);
            return await TestIndex.ExecuteAsync(TestIndex.Dotnet("build", solution), allowFailure: true);
        }
        finally
        {
            temp.Delete(true);
        }
    }

    public async Task<int> RunAsync(Selection[] selections, bool shadow, bool fallback, int parallel, string? filter)
    {
        var plan = selections.ToDictionary(s => s.Project, Repository.PathsComparer);
        var targets = projects.Where(p => p.IsTest && (shadow || fallback || plan.ContainsKey(p.Path))).ToArray();
        var prebuild = parallel > 1 && !TestIndex.NoBuild;
        if (prebuild)
        {
            var code = await BuildAsync(targets.Select(p => p.Path));
            if (code != 0)
            {
                Complete = false;
                return code;
            }
        }

        var exit = 0;
        var durations = new (double Milliseconds, bool Selected)[targets.Length];
        var timer = Stopwatch.StartNew();
        var options = new ParallelOptions { MaxDegreeOfParallelism = parallel, CancellationToken = TestIndex.Token };
        await Parallel.ForEachAsync(Enumerable.Range(0, targets.Length), options, async (i, _) =>
        {
            if (!shadow && Volatile.Read(ref exit) != 0)
            {
                return;
            }

            var project = targets[i];
            var selection = plan.GetValueOrDefault(project.Path);
            int code;
            var start = Stopwatch.GetTimestamp();
            if (!shadow && !fallback && selection is { BuildOnly: true })
            {
                code = prebuild || TestIndex.NoBuild ? 0 : await BuildAsync([project.Path]);
            }
            else
            {
                code = await RunProjectAsync(project, selection, shadow, fallback, prebuild, filter);
            }

            durations[i] = (Stopwatch.GetElapsedTime(start).TotalMilliseconds, selection != null);
            if (code != 0)
            {
                Interlocked.CompareExchange(ref exit, code, 0);
            }
        });
        ExecutionWallMs = timer.Elapsed.TotalMilliseconds;
        if (shadow)
        {
            EstimatedAvoidableWallMs = ImpactSchedule.EstimateSavings(durations, parallel);
        }

        return exit;
    }

    private async Task<int> RunProjectAsync(ProjectInfo project, Selection? selection, bool shadow, bool fallback,
        bool prebuilt, string? filter)
    {
        var temp = Directory.CreateTempSubdirectory("impact-run-");
        try
        {
            var start = TestIndex.Dotnet("test", "--project", Path.GetFullPath(project.Path));
            if (prebuilt)
            {
                start.ArgumentList.Add("--no-build");
            }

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

            if (filter != null)
            {
                start.ArgumentList.Add("--treenode-filter");
                start.ArgumentList.Add(filter);
                // A valid shard may have no tests left after applying the impact plan.
                start.ArgumentList.Add("--ignore-exit-code");
                start.ArgumentList.Add("8");
            }

            var code = await TestIndex.ExecuteAsync(start, allowFailure: true);
            if (code != 0)
            {
                Console.Error.WriteLine($"dotnet test failed for {project.Path} (exit {code}).");
            }

            if (shadow && index.WithoutMetadata.Contains(project.Path))
            {
                // Without Impact metadata the project writes no receipt. The plan always
                // selects such a project in full, so it cannot hide a missed failure.
                Console.Error.WriteLine($"Shadow validation skipped {project.Path}: no Impact metadata.");
            }
            else if (shadow)
            {
                var complete = _excluded.ContainsKey(project.Path);
                var receipts = temp.GetFiles("*.receipt");
                var outcomes = new List<ImpactOutcome>();
                var matched = new HashSet<(string, string?)>();
                foreach (var file in receipts)
                {
                    var receipt = JsonSerializer.Deserialize(await File.ReadAllTextAsync(file.FullName), ImpactJson.Default.ImpactReceipt)!;
                    if (project.Assemblies.Contains(receipt.Assembly))
                    {
                        complete &= receipt.Complete && receipt.Outcomes.Length > 0 &&
                            matched.Add((receipt.Assembly, receipt.Framework));
                        outcomes.AddRange(receipt.Outcomes.Select(o => o with { Id = project.Path + " / " + o.Id, Excluded = selection == null || o.Excluded }));
                    }
                }

                complete &= matched.Count == Math.Max(1, project.Outputs.Count) && outcomes.Count > 0 && (code == 0 || outcomes.Any(o => o.Failed));
                lock (Outcomes)
                {
                    Complete &= complete;
                    Outcomes.AddRange(outcomes);
                }
            }

            return code;
        }
        finally
        {
            temp.Delete(true);
        }
    }
}
