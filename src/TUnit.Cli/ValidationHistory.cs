using System.Text.Json;

namespace TUnit.Cli;

internal sealed record ValidationRun(int Version, DateTimeOffset Timestamp, string Baseline, string Mode,
    bool Complete, int Tests, int Selected, int Failures, string[] Missed, double TotalTestMs,
    double AvoidableTestMs, string[] Changes, string[] Components)
{
    public double? FailureRecall => Failures == 0 ? null : (double)(Failures - Missed.Length) / Failures;
}

internal sealed class ValidationHistory(string root, string mode, string? project)
{
    private readonly string _directory = Path.Combine(root, "history", CacheFile.Digest(mode + "/" + project));
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly DateTimeOffset _started = DateTimeOffset.UtcNow;
    private readonly string _id = Guid.NewGuid().ToString("N");
    private string Entry => Path.Combine(_directory, $"{_started.UtcTicks:D19}-{_id}.json");

    // Persist a pessimistic result before discovery. A killed process cannot
    // silently leave an older verification authoritative.
    public async Task BeginAsync(Repository repo)
    {
        Directory.CreateDirectory(_directory);
        var pending = new ValidationRun(1, _started, repo.MergeBase, mode, false, 0, 0, 0, [], 0, 0, repo.Changes, []);
        await TestIndex.SaveAsync(Entry, JsonSerializer.Serialize(pending, Json));
    }

    public IEnumerable<ValidationRun> Read()
    {
        if (!Directory.Exists(_directory))
        {
            yield break;
        }

        foreach (var file in Directory.EnumerateFiles(_directory, "*.json").OrderDescending(StringComparer.Ordinal))
        {
            var run = JsonSerializer.Deserialize<ValidationRun>(File.ReadAllText(file), Json);
            if (run is { Version: 1 })
            {
                yield return run;
            }
        }
    }

    internal DateTimeOffset? LatestVerified() =>
        Read().FirstOrDefault() is { Complete: true, Missed.Length: 0 } run ? run.Timestamp : null;

    internal bool NeedsFullRun(int threshold, DateTimeOffset? verified = null)
    {
        var recent = Read().Where(r => verified == null || r.Timestamp > verified).Take(Math.Max(1, threshold)).ToArray();
        return recent.Length < threshold || recent.Any(r => !r.Complete || r.Missed.Length != 0);
    }

    public async Task RecordAsync(Runner runner, Repository repo, HashSet<string> active, string? report)
    {
        var tests = runner.Outcomes;
        var missed = tests.Where(t => t.Failed && t.Excluded).Select(t => t.Id).ToArray();
        var run = new ValidationRun(1, _started, repo.MergeBase, mode, runner.Complete && tests.Count > 0,
            tests.Count, tests.Count(t => !t.Excluded), tests.Count(t => t.Failed), missed,
            tests.Sum(t => t.Milliseconds), tests.Where(t => t.Excluded).Sum(t => t.Milliseconds),
            repo.Changes, active.ToArray());
        Directory.CreateDirectory(_directory);
        var json = JsonSerializer.Serialize(run, Json);
        await TestIndex.SaveAsync(Entry, json);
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
