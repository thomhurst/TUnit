using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using TUnit.Core;
using TUnit.Core.Logging;
using TUnit.Engine.Logging;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Lightweight, NativeAOT-safe cross-run execution profile storing the converged parallel
/// limit and EWMA durations of slower tests (>= 50ms). Powers warm-start concurrency and
/// Longest-Processing-Time-first (LPT) / duration-weighted critical-path scheduling.
/// </summary>
internal sealed class AdaptiveExecutionProfile
{
    private const string Header = "# tunit-adaptive-profile v1";
    private const int MinRecordedDurationMs = 50;
    private const int MaxRecordedTests = 16384;
    private const double EwmaAlpha = 0.35;
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly Dictionary<string, int> _testDurationsMs;

    public AdaptiveExecutionProfile(
        string path,
        int optimalLimit,
        int processorCount,
        int runs,
        Dictionary<string, int>? testDurationsMs = null)
    {
        Path = path;
        OptimalLimit = optimalLimit;
        ProcessorCount = processorCount;
        Runs = runs;
        _testDurationsMs = testDurationsMs ?? new Dictionary<string, int>(StringComparer.Ordinal);
    }

    public string Path { get; }
    public int OptimalLimit { get; private set; }
    public int ProcessorCount { get; private set; }
    public int Runs { get; private set; }
    public IReadOnlyDictionary<string, int> TestDurationsMs => _testDurationsMs;

    /// <summary>
    /// Resolves the profile file path from an explicit setting (<c>auto</c> resolves to a
    /// deterministic per-process/cores path in the temp directory).
    /// </summary>
    public static string ResolvePath(string configured, int processorCount)
    {
        if (!configured.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            return System.IO.Path.GetFullPath(configured);
        }

        var key = FormattableString.Invariant($"{TestProcessName.Current ?? "tunit"}|{Environment.OSVersion.Platform}|{processorCount}");
        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(key));
        var fileName = BitConverter.ToString(hash, 0, 8).Replace("-", "") + ".profile";
        return System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tunit-adaptive-profiles", fileName);
    }

    /// <summary>
    /// Loads an existing profile from <paramref name="path"/>, or returns a fresh empty
    /// profile if the file does not exist or cannot be parsed.
    /// </summary>
    public static AdaptiveExecutionProfile Load(string path, int currentProcessorCount)
    {
        var durations = new Dictionary<string, int>(StringComparer.Ordinal);
        var optimalLimit = 0;
        var cores = currentProcessorCount;
        var runs = 0;

        try
        {
            if (File.Exists(path))
            {
                foreach (var line in File.ReadLines(path, Encoding.UTF8))
                {
                    if (line.Length == 0 || line[0] == '#')
                    {
                        continue;
                    }

                    var parts = line.Split('\t');
                    if (parts.Length >= 4 && parts[0] == "meta")
                    {
                        for (var i = 1; i < parts.Length; i++)
                        {
                            var part = parts[i];
                            if (part.StartsWith("limit=", StringComparison.Ordinal)
                                && int.TryParse(part.Substring(6), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedLimit))
                            {
                                optimalLimit = parsedLimit;
                            }
                            else if (part.StartsWith("cores=", StringComparison.Ordinal)
                                && int.TryParse(part.Substring(6), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedCores))
                            {
                                cores = parsedCores;
                            }
                            else if (part.StartsWith("runs=", StringComparison.Ordinal)
                                && int.TryParse(part.Substring(5), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedRuns))
                            {
                                runs = parsedRuns;
                            }
                        }
                    }
                    else if (parts.Length >= 3 && parts[0] == "test"
                        && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var ms)
                        && ms >= MinRecordedDurationMs
                        && durations.Count < MaxRecordedTests)
                    {
                        durations[parts[1]] = ms;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ignore unreadable profiles; the run proceeds cleanly without warm-start data.
        }

        // Only reuse a saved optimal limit when the core count matches this machine/container.
        if (cores != currentProcessorCount)
        {
            optimalLimit = 0;
        }

        return new AdaptiveExecutionProfile(path, optimalLimit, currentProcessorCount, runs, durations);
    }

    /// <summary>
    /// Estimated duration in milliseconds for <paramref name="testId"/>, or <paramref name="defaultMs"/>
    /// if the test has no profile entry (i.e., fast or never profiled).
    /// </summary>
    public int GetEstimatedDurationMs(string testId, int defaultMs = 10)
        => _testDurationsMs.TryGetValue(testId, out var ms) ? ms : defaultMs;

    /// <summary>
    /// Sorts <paramref name="tests"/> stably within each <see cref="AbstractExecutableTest"/>
    /// execution priority bucket by descending estimated duration (Longest-Processing-Time-first)
    /// so slow stragglers start at t=0 and overlap with fast tests.
    /// </summary>
    public void OrderLongestFirst(AbstractExecutableTest[] tests)
    {
        if (tests.Length <= 1 || _testDurationsMs.Count == 0)
        {
            return;
        }

        var indexed = new (AbstractExecutableTest Test, int Priority, int DurationMs, int OriginalIndex)[tests.Length];
        var anyKnown = false;
        for (var i = 0; i < tests.Length; i++)
        {
            var test = tests[i];
            var durationMs = _testDurationsMs.TryGetValue(test.TestId, out var ms) ? ms : 0;
            if (durationMs > 0)
            {
                anyKnown = true;
            }

            indexed[i] = (test, (int) test.Context.ExecutionPriority, durationMs, i);
        }

        if (!anyKnown)
        {
            return;
        }

        Array.Sort(indexed, static (a, b) =>
        {
            var priorityCompare = b.Priority.CompareTo(a.Priority);
            if (priorityCompare != 0)
            {
                return priorityCompare;
            }

            var durationCompare = b.DurationMs.CompareTo(a.DurationMs);
            if (durationCompare != 0)
            {
                return durationCompare;
            }

            return a.OriginalIndex.CompareTo(b.OriginalIndex);
        });

        for (var i = 0; i < tests.Length; i++)
        {
            tests[i] = indexed[i].Test;
        }
    }

    /// <summary>
    /// Updates EWMA test durations and converged optimal limit from this run and writes the
    /// profile atomically (temp file + replace) so concurrent runs never observe partial writes.
    /// </summary>
    public void UpdateAndSave(int? convergedLimit, IReadOnlyDictionary<string, long> observedTicks, ILogger? logger = null)
    {
        if (convergedLimit is { } limit && limit > 0)
        {
            OptimalLimit = OptimalLimit > 0
                ? Math.Max(1, (int) Math.Round(OptimalLimit * (1 - EwmaAlpha) + limit * EwmaAlpha))
                : limit;
        }

        Runs++;

        foreach (var entry in observedTicks)
        {
            var ms = (int) Math.Round(entry.Value * 1000.0 / Stopwatch.Frequency);
            if (ms < MinRecordedDurationMs)
            {
                if (_testDurationsMs.TryGetValue(entry.Key, out var existing))
                {
                    var decayed = (int) Math.Round(existing * (1 - EwmaAlpha) + ms * EwmaAlpha);
                    if (decayed < MinRecordedDurationMs)
                    {
                        _testDurationsMs.Remove(entry.Key);
                    }
                    else
                    {
                        _testDurationsMs[entry.Key] = decayed;
                    }
                }

                continue;
            }

            if (_testDurationsMs.TryGetValue(entry.Key, out var previous))
            {
                _testDurationsMs[entry.Key] = (int) Math.Round(previous * (1 - EwmaAlpha) + ms * EwmaAlpha);
            }
            else if (_testDurationsMs.Count < MaxRecordedTests)
            {
                _testDurationsMs[entry.Key] = ms;
            }
        }

        string? tempPath = null;
        var moved = false;
        try
        {
            var directory = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            tempPath = Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var writer = new StreamWriter(tempPath, append: false, Utf8NoBom))
            {
                writer.WriteLine(Header);
                writer.WriteLine(FormattableString.Invariant($"meta\tlimit={OptimalLimit}\tcores={ProcessorCount}\truns={Runs}"));

                foreach (var entry in _testDurationsMs)
                {
                    if (entry.Key.IndexOf('\t') >= 0 || entry.Key.IndexOf('\n') >= 0 || entry.Key.IndexOf('\r') >= 0)
                    {
                        continue;
                    }

                    writer.WriteLine(FormattableString.Invariant($"test\t{entry.Key}\t{entry.Value}"));
                }
            }

#if NET
            File.Move(tempPath, Path, overwrite: true);
#else
            if (File.Exists(Path))
            {
                File.Delete(Path);
            }

            File.Move(tempPath, Path);
#endif
            moved = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger?.LogDebug($"Adaptive execution profile could not be saved to '{Path}': {ex.Message}");
        }
        finally
        {
            if (!moved && tempPath is not null)
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Best-effort cleanup of abandoned temporary file.
                }
            }
        }
    }
}
