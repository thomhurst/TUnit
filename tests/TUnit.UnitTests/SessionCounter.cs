using System.Collections.Concurrent;

namespace TUnit.UnitTests;

/// <summary>
/// Counts what happens during one test session. A server-mode host can run several sessions in one process.
/// </summary>
public sealed class SessionCounter
{
    private static readonly ConcurrentBag<SessionCounter> s_all = [];
    private int _value;

    public SessionCounter() => s_all.Add(this);

    public int Value => _value;
    public int Increment() => Interlocked.Increment(ref _value);

    // Static properties are first resolved during discovery.
    [Before(TestDiscovery)]
    public static void ResetAll()
    {
        foreach (var counter in s_all) counter._value = 0;
    }
}
