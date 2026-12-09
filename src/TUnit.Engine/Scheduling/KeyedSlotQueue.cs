using TUnit.Core;

namespace TUnit.Engine.Scheduling;

/// <summary>Orders contended admissions. The underlying semaphore still owns every permit and resize.</summary>
internal sealed class KeyedSlotQueue(ResizableSemaphore slots)
{
    private sealed record Request(TestPriority Priority, int Backlog, long Sequence)
    {
        public TaskCompletionSource<bool> Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly Lock _lock = new();
    private readonly SortedSet<Request> _byArrival = new(Comparer<Request>.Create((x, y) => Compare(x, y, false)));
    private readonly SortedSet<Request> _byBacklog = new(Comparer<Request>.Create((x, y) => Compare(x, y, true)));
    private long _sequence;
    private bool _pumping;
    private bool _preferBacklog = true;

    private static int Compare(Request x, Request y, bool useBacklog)
    {
        var order = x.Priority.CompareTo(y.Priority);
        if (order == 0 && useBacklog)
        {
            order = y.Backlog.CompareTo(x.Backlog);
        }

        return order != 0 ? order : x.Sequence.CompareTo(y.Sequence);
    }

    public Task WaitAsync(TestPriority priority, int backlog, CancellationToken token)
    {
        if (token.IsCancellationRequested)
        {
            return Task.FromCanceled(token);
        }

        Request request;
        bool startPump;
        lock (_lock)
        {
            if (!_pumping && slots.WaitAsync(0, CancellationToken.None) is { Status: TaskStatus.RanToCompletion, Result: true })
            {
                return Task.CompletedTask;
            }

            request = new Request(priority, backlog, ++_sequence);
            _byArrival.Add(request);
            _byBacklog.Add(request);
            startPump = !_pumping;
            _pumping = true;
        }

        if (startPump)
        {
            _ = GrantSlotsAsync();
        }

        return WaitOrCancelAsync(request, token);
    }

    private async Task WaitOrCancelAsync(Request request, CancellationToken token)
    {
        using var registration = token.Register(() =>
        {
            lock (_lock)
            {
                if (_byArrival.Remove(request))
                {
                    _byBacklog.Remove(request);
                    request.Ready.TrySetCanceled(token);
                }
            }
        });
        await request.Ready.Task.ConfigureAwait(false);
    }

    private async Task GrantSlotsAsync()
    {
        while (true)
        {
            // Select after acquisition so a chain that became runnable during this wait
            // can take the slot. A cancelled caller never owns the pump's pending permit.
            await slots.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            lock (_lock)
            {
                if (_byArrival.Count == 0)
                {
                    slots.Release(count: false);
                }
                else
                {
                    var first = _byArrival.Min!;
                    var next = _preferBacklog ? _byBacklog.Min! : first;
                    _byArrival.Remove(next);
                    _byBacklog.Remove(next);
                    _preferBacklog = next == first;
                    next.Ready.SetResult(true);
                }

                if (_byArrival.Count == 0)
                {
                    _pumping = false;
                    return;
                }
            }
        }
    }
}
