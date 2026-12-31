namespace TUnit.Assertions.Core;

/// <summary>
/// The reads of one polling assertion (<c>WaitsFor</c>). A read that is still running when the assertion gives up is
/// abandoned, not stopped, so it can complete at any later moment. After <see cref="Abandon"/> such a read no longer
/// changes the value an evaluation context has cached, which a later assertion in the chain may be using.
/// </summary>
internal sealed class PollingSession
{
    /// <summary>Whether the reads were abandoned. Read it while holding the lock on this session.</summary>
    internal bool IsAbandoned { get; private set; }

    /// <summary>Abandons the reads that are still running.</summary>
    internal void Abandon()
    {
        lock (this)
        {
            IsAbandoned = true;
        }
    }
}
