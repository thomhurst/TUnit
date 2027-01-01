namespace TUnit.Core;

/// <summary>
/// A semaphore whose number of slots can change while holders are inside it.
/// </summary>
/// <remarks>
/// Growing takes effect at once. Shrinking takes free slots at once and the rest as holders
/// release them: a holder is never interrupted. A semaphore that is not resizable takes no
/// lock on release and counts nothing, so it costs what a <see cref="SemaphoreSlim"/> costs.
/// </remarks>
internal sealed class ResizableSemaphore
{
    private readonly SemaphoreSlim _semaphore;
    private readonly int _maximum;
    private readonly bool _resizable;
    private readonly Lock _resizeLock = new();

    // The number of slots there are right now.
    private int _currentLimit;

    // Slots a shrink could not take back because they were held. Each one is taken back when
    // its holder releases it. Guarded by _resizeLock.
    private int _slotsToRetire;

    private long _countedReleases;

    // Callers that are waiting for a slot right now. Counted only when resizable.
    private int _waiting;

    /// <param name="initial">The number of slots to start with.</param>
    /// <param name="maximum">The most slots <see cref="SetLimit"/> can ever grow to.</param>
    /// <param name="resizable">Whether <see cref="SetLimit"/> may be called.</param>
    public ResizableSemaphore(int initial, int maximum, bool resizable)
    {
        _maximum = Math.Max(initial, maximum);
        _semaphore = new SemaphoreSlim(initial, _maximum);
        _resizable = resizable;
        _currentLimit = initial;
    }

    public int CurrentLimit => Volatile.Read(ref _currentLimit);

    /// <summary>
    /// The number of slots nobody holds right now.
    /// </summary>
    public int AvailableSlots => _semaphore.CurrentCount;

    /// <summary>
    /// The number of releases that asked to be counted. Always 0 unless resizable.
    /// </summary>
    public long CountedReleases => Volatile.Read(ref _countedReleases);

    /// <summary>
    /// The number of slots that are held right now. A slot that a shrink is waiting to take
    /// back still counts until its holder releases it.
    /// </summary>
    /// <remarks>
    /// Read without the resize lock, from three values that change separately, so it can be
    /// off by a slot for a moment while a resize or a release is in progress. Adaptive
    /// parallelism reads it once per sample to decide which limit most running tests are
    /// inside and whether a lowered limit is in effect yet. Both are decisions over many
    /// samples, which a reading that is off for one of them does not change.
    /// </remarks>
    public int HeldSlots => Math.Max(0, Volatile.Read(ref _currentLimit) + Volatile.Read(ref _slotsToRetire) - _semaphore.CurrentCount);

    /// <summary>
    /// The number of callers waiting for a slot right now. Always 0 unless resizable.
    /// </summary>
    public int Waiting => Volatile.Read(ref _waiting);

    /// <summary>
    /// Waits for a slot. An uncontended wait completes synchronously without allocating.
    /// </summary>
    public Task WaitAsync(CancellationToken cancellationToken) => _semaphore.WaitAsync(cancellationToken);

    /// <summary>
    /// Counts the caller as waiting for a slot, when <paramref name="wait"/> has to queue
    /// and the semaphore is resizable. Returns whether it was counted, which the caller
    /// hands to <see cref="EndWait"/> once the wait is over, however it ended.
    /// </summary>
    /// <remarks>
    /// The caller awaits the task itself, inside the async method it already is. Wrapping
    /// the task here to keep the count would allocate a second state machine for every
    /// test that has to queue.
    /// </remarks>
    public bool BeginWait(Task wait)
    {
        if (!_resizable || wait.IsCompleted)
        {
            return false;
        }

        Interlocked.Increment(ref _waiting);
        return true;
    }

    /// <param name="counted">What <see cref="BeginWait"/> returned for the wait.</param>
    public void EndWait(bool counted)
    {
        if (counted)
        {
            Interlocked.Decrement(ref _waiting);
        }
    }

    /// <summary>
    /// Waits for a slot for at most <paramref name="millisecondsTimeout"/>. With 0 it never
    /// waits: the task is already complete, with <c>false</c> when no slot is free.
    /// </summary>
    public Task<bool> WaitAsync(int millisecondsTimeout, CancellationToken cancellationToken)
        => _semaphore.WaitAsync(millisecondsTimeout, cancellationToken);

    /// <summary>
    /// Takes a slot if one is free, without waiting.
    /// </summary>
    /// <remarks>
    /// A zero timeout never waits, so the task is always complete (SemaphoreSlim.Wait is not
    /// available on every platform).
    /// </remarks>
    public bool TryTake()
    {
        var taking = _semaphore.WaitAsync(0);
        return taking.IsCompleted ? taking.GetAwaiter().GetResult() : throw new InvalidOperationException("A zero-timeout semaphore wait did not complete synchronously.");
    }

    /// <param name="count">Whether this release adds to <see cref="CountedReleases"/>.</param>
    public void Release(bool count = true)
    {
        if (!_resizable)
        {
            _semaphore.Release();
            return;
        }

        // Ordered against SetLimit. Without the lock, a release could hand its slot to a
        // waiter just after a shrink had counted that slot as one to retire, and the lowered
        // limit would admit one holder too many.
        lock (_resizeLock)
        {
            if (count)
            {
                _countedReleases++;
            }

            if (_slotsToRetire > 0)
            {
                // The slot leaves the semaphore instead of going to the next waiter.
                _slotsToRetire--;
                return;
            }

            _semaphore.Release();
        }
    }

    /// <summary>
    /// Changes the number of slots, kept within 1 and the maximum, and returns it.
    /// </summary>
    public int SetLimit(int limit)
    {
        if (!_resizable)
        {
            throw new InvalidOperationException("This semaphore has a fixed number of slots.");
        }

        limit = Math.Min(Math.Max(limit, 1), _maximum);

        lock (_resizeLock)
        {
            var change = limit - _currentLimit;

            if (change > 0)
            {
                // Cancel pending retirements first: those slots are still held, and return
                // to the semaphore when released.
                var kept = Math.Min(change, _slotsToRetire);
                _slotsToRetire -= kept;
                change -= kept;

                if (change > 0)
                {
                    _semaphore.Release(change);
                }
            }
            else
            {
                for (; change < 0; change++)
                {
                    // A zero timeout never waits: the task is already complete, with false when
                    // no slot is free. (SemaphoreSlim.Wait is unsupported on browser.)
                    var taken = _semaphore.WaitAsync(0);
                    if (taken.Status != TaskStatus.RanToCompletion || !taken.Result)
                    {
                        _slotsToRetire++;
                    }
                }
            }

            Volatile.Write(ref _currentLimit, limit);
            return limit;
        }
    }
}
