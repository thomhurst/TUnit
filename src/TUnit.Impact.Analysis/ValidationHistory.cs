using System.Text.Json;

namespace TUnit.ImpactAnalysis;

internal sealed record ValidationRun(int Version, DateTimeOffset Timestamp, string Baseline, string Mode,
    bool Complete, int Tests, int Selected, int Failures, string[] Missed, double TotalTestMs,
    double AvoidableTestMs, string[] Changes, string[] Components, int Skipped = 0,
    double? ExecutionWallMs = null, double? EstimatedAvoidableWallMs = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Running { get; init; }
    public double? FailureRecall => Failures == 0 ? null : (double)(Failures - Missed.Length) / Failures;
}

internal sealed class ValidationHistory(string root, string mode, string? project) : IDisposable
{
    private readonly string _directory = Path.Combine(root, "history", CacheFile.Digest(mode + "/" + project));
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly DateTimeOffset _started = DateTimeOffset.UtcNow;
    private readonly string _id = Guid.NewGuid().ToString("N");
    private string Entry => Path.Combine(_directory, $"{_started.UtcTicks:D19}-{_id}.json");

    private FileStream? _lease;
    public void Dispose() => _lease?.Dispose();

    // Persist a pessimistic result before discovery. A killed process cannot
    // silently leave an older verification authoritative.
    public async Task BeginAsync(Repository repo)
    {
        Directory.CreateDirectory(_directory);
        _lease = new FileStream(Entry + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None,
            1, FileOptions.DeleteOnClose);
        using var publication = await HistoryPublication.AcquireAsync(root, TimeProvider.System, TestIndex.Token);
        var pending = new ValidationRun(1, publication.Timestamp, repo.MergeBase, mode, false, 0, 0, 0, [], 0, 0, repo.Changes, []);
        await TestIndex.SaveAsync(Entry, JsonSerializer.Serialize(pending, Json));
    }

    public IEnumerable<ValidationRun> Read()
    {
        if (!Directory.Exists(_directory))
        {
            yield break;
        }

        // A live shadow takes precedence over completed runs. An interrupted
        // shadow loses its lease and can be superseded by a later verification.
        var runs = new List<ValidationRun>();
        foreach (var file in Directory.EnumerateFiles(_directory, "*.json"))
        {
            // Publication precedes lease release. Inspect the lease before opening
            // the snapshot so we never accept a pre-publication pending entry as stale.
            var running = IsRunning(file + ".lock");
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var run = JsonSerializer.Deserialize<ValidationRun>(stream, Json);
            if (run is { Version: 1 })
            {
                if (running)
                {
                    yield return run with { Running = true, Complete = false };
                }
                else
                {
                    runs.Add(run);
                }
            }
        }

        foreach (var result in runs.OrderByDescending(r => r.Timestamp))
        {
            yield return result;
        }
    }

    private static bool IsRunning(string path)
    {
        try
        {
            using var lease = File.OpenRead(path);
            return false;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    internal DateTimeOffset? LatestVerified() =>
        Read().FirstOrDefault() is { Complete: true, Missed.Length: 0 } run ? run.Timestamp : null;

    internal bool NeedsFullRun(int threshold, DateTimeOffset? verified = null)
    {
        var recent = Read().Where(r => r.Running || verified == null || r.Timestamp > verified).Take(Math.Max(1, threshold)).ToArray();
        return recent.Length < threshold || recent.Any(r => !r.Complete || r.Missed.Length != 0);
    }

    public async Task RecordAsync(Runner runner, Repository repo, HashSet<string> active, string? report)
    {
        var tests = runner.Outcomes;
        var missed = tests.Where(t => t.Failed && t.Excluded).Select(t => t.Id).ToArray();
        var run = new ValidationRun(1, default, repo.MergeBase, mode, runner.Complete && tests.Count > 0,
            tests.Count, tests.Count(t => !t.Excluded), tests.Count(t => t.Failed), missed,
            tests.Sum(t => t.Milliseconds), tests.Where(t => t.Excluded).Sum(t => t.Milliseconds),
            repo.Changes, active.ToArray(), tests.Count(t => t.Skipped), runner.ExecutionWallMs, runner.EstimatedAvoidableWallMs);
        Directory.CreateDirectory(_directory);
        string json;
        using (var publication = await HistoryPublication.AcquireAsync(root, TimeProvider.System, TestIndex.Token))
        {
            run = run with { Timestamp = publication.Timestamp };
            json = JsonSerializer.Serialize(run, Json);
            await TestIndex.SaveAsync(Entry, json);
            Dispose();
        }

        if (report != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(report)!);
            await TestIndex.SaveAsync(report, json);
        }

        var window = Read().Take(100).ToArray();
        var verified = window.Where(r => r.Complete).ToArray();
        var failures = verified.Sum(r => r.Failures);
        var recall = failures == 0 ? "no failing tests" : $"{failures - verified.Sum(r => r.Missed.Length)}/{failures} failures selected";
        var summary = $"Impact selected {run.Selected} of {run.Tests} tests. {run.Failures} failed, {missed.Length} missed. " +
            $"Execution wall time: {run.ExecutionWallMs / 1000:F2}s. Estimated wall time saved by skipping whole projects: {run.EstimatedAvoidableWallMs / 1000:F2}s. " +
            $"Consecutive verified runs: {Read().TakeWhile(r => r.Complete && r.Missed.Length == 0).Count()}. " +
            $"Last {window.Length} runs: {verified.Length} complete, {recall}, {verified.Sum(r => r.AvoidableTestMs) / 1000:F2}s avoidable test time.";
        Console.WriteLine(summary);
        foreach (var id in missed)
        {
            Console.Error.WriteLine($"Impact would have skipped failing test: {id}");
        }

        if (Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") is { Length: > 0 } destination)
        {
            await File.AppendAllTextAsync(destination, $"### Impact validation\n\n{summary}\n\n");
        }
    }

    public void Print(bool suggestions)
    {
        if (!suggestions)
        {
            Console.WriteLine(JsonSerializer.Serialize(Read(), Json));
            return;
        }

        foreach (var run in Read().Where(r => r.Missed.Length != 0))
        {
            foreach (var test in run.Missed)
            {
                var links = run.Components.Length > 0
                    ? run.Components.Select(c => $"[CoversComponent({JsonSerializer.Serialize(c)})]")
                    : run.Changes.Select(c => $"[CoversFiles({JsonSerializer.Serialize(c)})]");
                Console.WriteLine($"{test} — inspect {string.Join(" or ", links.Take(5))}");
            }
        }
    }
}
