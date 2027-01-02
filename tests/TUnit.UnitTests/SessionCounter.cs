using System.Collections.Concurrent;

namespace TUnit.UnitTests;

/// <summary>
/// Counts what happens during one test session. A server-mode host can run several sessions in one process, also at
/// the same time. They share static values, so a session that only borrowed a value sees the count of the session
/// that created it.
/// </summary>
public sealed class SessionCounter
{
    private static readonly object s_noSession = new();
    private readonly ConcurrentDictionary<object, int> _counts = new();

    private static object Session => TestSessionContext.Current ?? s_noSession;

    public int Value => _counts.TryGetValue(Session, out var own) ? own : _counts.Values.DefaultIfEmpty().Max();
    public int Increment() => _counts.AddOrUpdate(Session, 1, static (_, count) => count + 1);
}
