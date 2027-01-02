using TUnit.Core.Helpers;

namespace TUnit.Engine.Services;

/// <summary>
/// Finds out when fixtures that depend on each other would wait for each other.
/// </summary>
/// <remarks>
/// A flow that prepares a fixture or a static property records what it waits for. If that already waits for this
/// flow, directly or through others, <see cref="TryEnter"/> returns false: the caller must not wait, and continues
/// with the object or property value as it is now. Two fixtures in a cycle can therefore not both see the other one
/// fully prepared, but neither hangs. The lock is only held to read and change the recorded waits.
/// </remarks>
internal static class InitializationChain
{
    private static readonly AsyncLocal<object?> s_current = new();
    private static readonly Dictionary<object, List<object>> s_waits = new(ReferenceEqualityComparer<object>.Instance);

    public static bool TryEnter(object target, out Wait wait)
    {
        var waiter = s_current.Value;
        if (waiter != null)
        {
            lock (s_waits)
            {
                if (Reaches(target, waiter, new(ReferenceEqualityComparer<object>.Instance)))
                {
                    wait = default;
                    return false;
                }

                if (!s_waits.TryGetValue(waiter, out var targets)) s_waits.Add(waiter, targets = []);
                targets.Add(target);
            }
        }

        s_current.Value = target;
        wait = new(waiter, target);
        return true;
    }

    private static bool Reaches(object from, object to, HashSet<object> visited)
    {
        if (ReferenceEquals(from, to)) return true;
        if (!visited.Add(from) || !s_waits.TryGetValue(from, out var targets)) return false;
        foreach (var next in targets)
        {
            if (Reaches(next, to, visited)) return true;
        }

        return false;
    }

    public readonly struct Wait(object? waiter, object? target) : IDisposable
    {
        public void Dispose()
        {
            if (target == null) return;
            s_current.Value = waiter;
            if (waiter == null) return;
            lock (s_waits)
            {
                var targets = s_waits[waiter];
                var index = targets.Count - 1;
                while (!ReferenceEquals(targets[index], target)) index--;
                targets.RemoveAt(index);
                if (targets.Count == 0) s_waits.Remove(waiter);
            }
        }
    }
}
