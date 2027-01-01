using System.Diagnostics;
using System.Globalization;
using TUnit.Core;
using TUnit.Core.Logging;
using TUnit.Engine.Logging;

namespace TUnit.Engine.Scheduling;

/// <summary>Opt-in, process-local measurements. Times for different constraints may overlap.</summary>
internal sealed class ConstraintReport(ILogger logger, Func<long>? timestamp = null) : IDisposable
{
    private sealed class Row
    {
        public readonly HashSet<string> Tests = new(StringComparer.Ordinal);
        public int Waiting;
        public long LastTick;
        public long WaitTicks;
        public long PreviousSampleTicks;
        public TimeSpan WithFreeSlots;
        public double CpuSeconds;
        public TimeSpan CpuMeasured;

        public void Advance(long now)
        {
            if (Waiting > 0)
            {
                WaitTicks += now - LastTick;
            }
            LastTick = now;
        }
    }

    private sealed class Registration(Action finish) : IDisposable
    {
        private Action? _finish = finish;
        public void Dispose() => Interlocked.Exchange(ref _finish, null)?.Invoke();
    }

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Row> _rows = new(StringComparer.Ordinal);
    private readonly Func<long> _timestamp = timestamp ?? Stopwatch.GetTimestamp;

    public static string LimiterName(ParallelLimitLock limiter)
        => $"[ParallelLimiter] {limiter.LimitType.FullName ?? limiter.LimitType.Name}";

    // Starts with a character a key written in code does not contain.
    private const string ParallelGroupKeyPrefix = "\0[ParallelGroup] ";

    /// <summary>
    /// The key that keyless <c>[NotInParallel]</c> tests in <paramref name="group"/> share.
    /// </summary>
    public static string ParallelGroupKey(string group) => ParallelGroupKeyPrefix + group;

    public static string KeyName(string key) => key.StartsWith(ParallelGroupKeyPrefix, StringComparison.Ordinal)
        ? $"[NotInParallel] in [ParallelGroup] \"{key.Substring(ParallelGroupKeyPrefix.Length)}\""
        : $"[NotInParallel] key \"{key}\"";

    public void Include(string name)
    {
        lock (_lock)
        {
            GetRow(name);
        }
    }

    private Row GetRow(string name)
    {
        if (!_rows.TryGetValue(name, out var row))
        {
            _rows.Add(name, row = new Row());
        }
        return row;
    }

    public IDisposable Wait(string name, string testId)
    {
        lock (_lock)
        {
            var row = GetRow(name);
            row.Advance(_timestamp());
            row.Tests.Add(testId);
            row.Waiting++;
            return new Registration(() =>
            {
                lock (_lock)
                {
                    row.Advance(_timestamp());
                    row.Waiting--;
                }
            });
        }
    }

    public void Sample(TimeSpan elapsed, double? cpu, bool hasFreeSlots)
    {
        lock (_lock)
        {
            var now = _timestamp();
            foreach (var row in _rows.Values)
            {
                row.Advance(now);
                var seconds = Math.Min(elapsed.TotalSeconds, (row.WaitTicks - row.PreviousSampleTicks) / (double) Stopwatch.Frequency);
                row.PreviousSampleTicks = row.WaitTicks;
                if (row.Waiting == 0)
                {
                    continue;
                }
                var observed = TimeSpan.FromSeconds(seconds);
                if (hasFreeSlots)
                {
                    row.WithFreeSlots += observed;
                }
                if (cpu.HasValue)
                {
                    row.CpuMeasured += observed;
                    row.CpuSeconds += seconds * cpu.Value;
                }
            }
        }
    }

    internal string[] Lines()
    {
        lock (_lock)
        {
            var now = _timestamp();
            foreach (var row in _rows.Values) row.Advance(now);
            var lines = new List<string>();
            foreach (var pair in _rows.OrderByDescending(pair => pair.Value.WithFreeSlots)
                         .ThenByDescending(pair => pair.Value.WaitTicks).ThenBy(pair => pair.Key, StringComparer.Ordinal))
            {
                var row = pair.Value;
                var cpu = row.CpuMeasured == TimeSpan.Zero ? "unmeasured"
                    : (row.CpuSeconds / row.CpuMeasured.TotalSeconds).ToString("0%", CultureInfo.InvariantCulture);
                var duration = row.WaitTicks / (double) Stopwatch.Frequency;
                lines.Add(FormattableString.Invariant($"Parallel constraints ({TestProcessName.Current}): {pair.Key}: {row.Tests.Count} {(row.Tests.Count == 1 ? "test" : "tests")} observed, elapsed {duration:0.###}s, sampled with free slots {row.WithFreeSlots.TotalSeconds:0.###}s, CPU {cpu}."));
            }
            return lines.ToArray();
        }
    }

    public void Dispose()
    {
        var lines = Lines();
        if (lines.Length == 0)
        {
            logger.LogSessionMessage($"Parallel constraints ({TestProcessName.Current}): no constraints observed.");
        }
        foreach (var line in lines) logger.LogSessionMessage(line);
    }
}
