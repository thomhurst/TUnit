#if NET
using System.Collections.Concurrent;

namespace TUnit.Engine.Services;

// Links and observations from remote processes can arrive in different batches,
// in either order. Keep them per recording, separate from report/log routing.
internal sealed class ImpactTraceMap
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _consumers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _signals = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _owners = new(StringComparer.OrdinalIgnoreCase);

    internal void Link(string child, string parent) =>
        _consumers.GetOrAdd(parent, static _ => new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase)).TryAdd(child, 0);

    internal void Register(string trace, string test) =>
        _owners.GetOrAdd(trace, static _ => new ConcurrentDictionary<string, byte>(StringComparer.Ordinal)).TryAdd(test, 0);

    internal void Observe(string trace, string signal)
    {
        if (!string.IsNullOrWhiteSpace(signal))
        {
            _signals.GetOrAdd(trace, static _ => new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase)).TryAdd(signal, 0);
        }
    }

    internal void Flush(Action<string, string> add)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>();
        foreach (var owner in _owners)
        {
            seen.Clear();
            pending.Push(owner.Key);
            while (pending.Count > 0)
            {
                var trace = pending.Pop();
                if (!seen.Add(trace))
                {
                    continue;
                }

                if (_signals.TryGetValue(trace, out var signals))
                {
                    foreach (var signal in signals)
                    {
                        foreach (var test in owner.Value)
                        {
                            add(test.Key, "service:" + signal.Key);
                        }
                    }
                }

                if (_consumers.TryGetValue(trace, out var children))
                {
                    foreach (var child in children)
                    {
                        pending.Push(child.Key);
                    }
                }
            }
        }
    }
}
#endif
