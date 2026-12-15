namespace TUnit.Engine.Scheduling;

/// <summary>
/// Async writer-prefer reader/writer primitive that enforces the runtime
/// "completely alone" semantic of global <c>[NotInParallel]</c>.
///
/// Phase ordering in <see cref="TestScheduler"/> drains the global NotInParallel
/// bucket last, but a Parallel-bucket test with <c>[DependsOn(NIPTest)]</c> can
/// trigger that NIPTest mid–parallel-phase via dependency recursion in
/// <see cref="TestRunner"/>. Without runtime exclusion the NIPTest then runs
/// alongside its siblings — violating the documented contract.
///
/// Acquisition must happen <em>after</em> dependency recursion, otherwise a
/// global-NIP test that depends on a Parallel test would deadlock against its
/// own dependency.
///
/// Suites with no global <c>[NotInParallel]</c> tests pay no overhead: the lock
/// stays disabled and Enter/Exit short-circuit. <see cref="TestScheduler"/>
/// flips the flag via <see cref="Enable"/> as soon as grouping reports any
/// global-NIP test (initial set or dynamic batch).
/// </summary>
internal sealed class NotInParallelLock : IDisposable
{
    private readonly SemaphoreSlim _writerGate = new(1, 1);
    private readonly Lock _stateLock = new();
    private int _activeReaders;
    private TaskCompletionSource? _drainTcs;
    private volatile bool _enabled;

    // Tests that entered while the lock was disabled. They take neither lock: an interlocked
    // count keeps the disabled path cheap. A dynamic batch can enable the lock while they
    // run (#8096), so a writer waits for them to leave as it waits for _activeReaders.
    private int _unlockedReaders;

    public void Enable()
    {
        _enabled = true;

        // Pairs with the increment in EnterAsync: a reader either sees the flag and takes the
        // counted path, or the writer that follows this call sees the reader's count.
        Interlocked.MemoryBarrier();
    }

    public void Dispose() => _writerGate.Dispose();

    public ValueTask<Scope> EnterAsync(bool exclusive, CancellationToken cancellationToken)
    {
        if (!_enabled)
        {
            if (exclusive)
            {
                // Only tests marked after Enable() ask for exclusion.
                return new ValueTask<Scope>(default(Scope));
            }

            Interlocked.Increment(ref _unlockedReaders);
            if (!_enabled)
            {
                return new ValueTask<Scope>(new Scope(this, ScopeKind.Unlocked));
            }

            // Enabled in between: leave the uncounted path and queue behind any writer.
            ExitUnlocked();
        }
        return EnterEnabledAsync(exclusive, cancellationToken);
    }

    private async ValueTask<Scope> EnterEnabledAsync(bool exclusive, CancellationToken cancellationToken)
    {
        if (exclusive)
        {
            await EnterExclusiveAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await EnterSharedAsync(cancellationToken).ConfigureAwait(false);
        }
        return new Scope(this, exclusive ? ScopeKind.Exclusive : ScopeKind.Shared);
    }

    private async Task EnterSharedAsync(CancellationToken cancellationToken)
    {
        await _writerGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_stateLock)
            {
                _activeReaders++;
            }
        }
        finally
        {
            _writerGate.Release();
        }
    }

    private void ExitShared()
    {
        TaskCompletionSource? toComplete = null;
        lock (_stateLock)
        {
            _activeReaders--;
            toComplete = TakeDrainIfDrained();
        }
        toComplete?.TrySetResult();
    }

    private void ExitUnlocked()
    {
        if (Interlocked.Decrement(ref _unlockedReaders) != 0 || Volatile.Read(ref _drainTcs) is null)
        {
            return;
        }

        TaskCompletionSource? toComplete;
        lock (_stateLock)
        {
            toComplete = TakeDrainIfDrained();
        }
        toComplete?.TrySetResult();
    }

    // Under _stateLock. Returns the writer's drain signal once no reader of either kind is left.
    private TaskCompletionSource? TakeDrainIfDrained()
    {
        if (_activeReaders != 0 || Volatile.Read(ref _unlockedReaders) != 0 || _drainTcs is not { } tcs)
        {
            return null;
        }

        _drainTcs = null;
        return tcs;
    }

    private async Task EnterExclusiveAsync(CancellationToken cancellationToken)
    {
        await _writerGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        TaskCompletionSource? drainTcs;
        lock (_stateLock)
        {
            if (_activeReaders == 0 && Volatile.Read(ref _unlockedReaders) == 0)
            {
                // Already drained — keep _writerGate held until ExitExclusive so new
                // readers stay blocked while the writer's body runs.
                return;
            }
            drainTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _drainTcs, drainTcs);

            // An unlocked reader leaves without the lock: it decrements, then looks for this
            // signal. Look at its count again after publishing the signal, so one of the two
            // always sees the other.
            Interlocked.MemoryBarrier();
            if (_activeReaders == 0 && Volatile.Read(ref _unlockedReaders) == 0)
            {
                _drainTcs = null;
                return;
            }
        }

        var drained = false;
        try
        {
            using (cancellationToken.Register(static state =>
                       ((TaskCompletionSource)state!).TrySetCanceled(), drainTcs))
            {
                await drainTcs.Task.ConfigureAwait(false);
            }
            drained = true;
        }
        finally
        {
            if (!drained)
            {
                lock (_stateLock)
                {
                    if (ReferenceEquals(_drainTcs, drainTcs))
                    {
                        _drainTcs = null;
                    }
                }
                _writerGate.Release();
            }
        }
    }

    private void ExitExclusive()
    {
        _writerGate.Release();
    }

    internal enum ScopeKind : byte
    {
        Shared,
        Exclusive,
        Unlocked
    }

    internal readonly struct Scope : IDisposable
    {
        private readonly NotInParallelLock? _owner;
        private readonly ScopeKind _kind;

        internal Scope(NotInParallelLock owner, ScopeKind kind)
        {
            _owner = owner;
            _kind = kind;
        }


        public void Dispose()
        {
            switch (_kind)
            {
                case ScopeKind.Shared:
                    _owner?.ExitShared();
                    break;
                case ScopeKind.Exclusive:
                    _owner?.ExitExclusive();
                    break;
                case ScopeKind.Unlocked:
                    _owner?.ExitUnlocked();
                    break;
            }
        }
    }
}
