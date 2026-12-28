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
        public int BlockedHolders;
        public readonly Dictionary<WaitingTestIndex, KeyWait> Batches = [];
        public long LastTick;
        public long WaitTicks;
        public long SlotTicks;
        public long PreviousSampleTicks;
        public TimeSpan WithFreeSlots;
        public double CpuSeconds;
        public TimeSpan CpuMeasured;
        public bool LaneQueued;

        public void Advance(long now)
        {
            if (Waiting > 0 || LaneQueued)
            {
                WaitTicks += now - LastTick;
                if (BlockedHolders > 0)
                {
                    SlotTicks += now - LastTick;
                }
            }
            LastTick = now;
        }
    }

    // Dynamic batches have separate key schedulers. A holder in one batch cannot
    // delay a waiter in another merely because the same key string appears in both.
    private sealed class KeyWait
    {
        public int Waiters;
        public int Holders;
        public bool Blocked => Waiters > 0 && Holders > 0;
    }

    private static void ChangeKeyWait(Row row, WaitingTestIndex batch, int waiters, int holders)
    {
        if (!row.Batches.TryGetValue(batch, out var state))
        {
            row.Batches.Add(batch, state = new KeyWait());
        }
        var wasBlocked = state.Blocked;
        state.Waiters += waiters;
        state.Holders += holders;
        if (state.Blocked != wasBlocked)
        {
            row.BlockedHolders += state.Blocked ? 1 : -1;
        }
        if (state.Waiters == 0 && state.Holders == 0)
        {
            row.Batches.Remove(batch);
        }
    }

    private sealed class Registration(Action finish) : IDisposable
    {
        private Action? _finish = finish;
        public void Dispose() => Interlocked.Exchange(ref _finish, null)?.Invoke();
    }

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Row> _rows = new(StringComparer.Ordinal);
    private readonly Dictionary<ParallelLimitLock, Row> _limiterRows = [];
    private readonly Dictionary<ParallelLimitLock, List<Func<bool>>> _lanes = [];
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

    private Row GetLimiterRow(ParallelLimitLock limiter)
    {
        if (!_limiterRows.TryGetValue(limiter, out var row))
        {
            _limiterRows.Add(limiter, row = GetRow(LimiterName(limiter)));
        }
        return row;
    }

    public IDisposable Wait(string name, string testId, WaitingTestIndex? batch = null)
    {
        lock (_lock)
        {
            var row = GetRow(name);
            row.Advance(_timestamp());
            row.Tests.Add(testId);
            row.Waiting++;
            if (batch is not null) ChangeKeyWait(row, batch, 1, 0);
            return new Registration(() =>
            {
                lock (_lock)
                {
                    row.Advance(_timestamp());
                    row.Waiting--;
                    if (batch is not null) ChangeKeyWait(row, batch, -1, 0);
                }
            });
        }
    }

    // The same key holder can wait for admission more than once as it executes
    // dependencies. Keep that holder's own keys and batch for its entire call.
    public Func<IDisposable> SlotWaitObserver(IReadOnlyList<string> keys, WaitingTestIndex batch)
        => () => WaitForSlot(keys, batch);

    public IDisposable WaitForSlot(IReadOnlyList<string> keys, WaitingTestIndex batch)
    {
        lock (_lock)
        {
            var rows = keys.Select(key => GetRow(KeyName(key))).Distinct().ToArray();
            var start = _timestamp();
            foreach (var row in rows)
            {
                row.Advance(start);
                ChangeKeyWait(row, batch, 0, 1);
            }
            return new Registration(() =>
            {
                lock (_lock)
                {
                    var end = _timestamp();
                    foreach (var row in rows)
                    {
                        row.Advance(end);
                        ChangeKeyWait(row, batch, 0, -1);
                    }
                }
            });
        }
    }

    // A lane queues tests before they ever call EnterAsync. Its queue only shrinks:
    // every test in the remaining suffix is counted once, the first time it binds.
    public IDisposable ObserveLane(ParallelLimitLock limiter, AbstractExecutableTest[] tests, Func<int> next)
    {
        lock (_lock)
        {
            var row = GetLimiterRow(limiter);
            var counted = false;
            bool Queued()
            {
                var first = next();
                if (!limiter.IsFull || first >= tests.Length)
                {
                    return false;
                }
                if (!counted)
                {
                    for (var i = first; i < tests.Length; i++)
                    {
                        row.Tests.Add(tests[i].TestId);
                    }
                    counted = true;
                }
                return true;
            }

            if (!_lanes.TryGetValue(limiter, out var lanes))
            {
                _lanes.Add(limiter, lanes = []);
            }
            lanes.Add(Queued);
            RefreshLimiter(limiter);
            return new Registration(() =>
            {
                lock (_lock)
                {
                    lanes.Remove(Queued);
                    RefreshLimiter(limiter);
                    if (lanes.Count == 0) _lanes.Remove(limiter);
                }
            });
        }
    }

    public void LimiterChanged(ParallelLimitLock limiter)
    {
        lock (_lock)
        {
            RefreshLimiter(limiter);
        }
    }

    private void RefreshLimiter(ParallelLimitLock limiter)
    {
        var row = GetLimiterRow(limiter);
        row.Advance(_timestamp());
        row.LaneQueued = false;
        if (_lanes.TryGetValue(limiter, out var lanes))
        {
            foreach (var queued in lanes)
            {
                // Visit every lane so each records the tests behind it.
                row.LaneQueued |= queued();
            }
        }
    }

    public void Sample(TimeSpan elapsed, double? cpu, bool hasFreeSlots)
    {
        lock (_lock)
        {
            foreach (var limiter in _lanes.Keys)
            {
                RefreshLimiter(limiter);
            }
            var now = _timestamp();
            foreach (var row in _rows.Values)
            {
                row.Advance(now);
                var seconds = Math.Min(elapsed.TotalSeconds, (row.WaitTicks - row.PreviousSampleTicks) / (double) Stopwatch.Frequency);
                row.PreviousSampleTicks = row.WaitTicks;
                if (row.Waiting == 0 && !row.LaneQueued)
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
                var slots = pair.Key.StartsWith("[NotInParallel] key", StringComparison.Ordinal)
                    ? FormattableString.Invariant($", holder waiting for a session slot with tests behind it {row.SlotTicks / (double) Stopwatch.Frequency:0.###}s")
                    : "";
                lines.Add(FormattableString.Invariant($"Parallel constraints ({TestProcessName.Current}): {pair.Key}: {row.Tests.Count} {(row.Tests.Count == 1 ? "test" : "tests")} observed, elapsed {duration:0.###}s, sampled with free slots {row.WithFreeSlots.TotalSeconds:0.###}s, CPU {cpu}{slots}."));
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
