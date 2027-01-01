using System.Reflection;
using TUnit.Core;

namespace TUnit.Engine.Services;

// A cancelled dispatcher can remain inside user code after the platform has received its result.
// Keep its physical teardown in the original execution flow and order session cleanup behind it.
internal sealed class DispatchedFixtureCleanup
{
    // IDE requests have separate providers. A fixture left running by one request still holds
    // its parallel constraints when another request in the same process begins.
    private static readonly Lock DetachedLock = new();
    private static AbstractExecutableTest[] s_detached = [];
    private readonly Lock _lock = new();
    private readonly Dictionary<AbstractExecutableTest, FixtureOwner> _owners = new();
    private Task? _pending;

    private sealed class FixtureOwner
    {
        internal readonly TaskCompletionSource<bool> ResourcesReleased = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<bool>? Finished;
    }

    internal void Begin(AbstractExecutableTest test)
    {
        lock (_lock) _owners.Add(test, new());
    }

    internal void ReleaseResources(AbstractExecutableTest test)
    {
        lock (_lock)
        {
            if (_owners.TryGetValue(test, out var owner)) owner.ResourcesReleased.TrySetResult(true);
        }
    }

    internal void End(AbstractExecutableTest test)
    {
        lock (_lock)
        {
            if (_owners.Remove(test, out var owner))
            {
                owner.ResourcesReleased.TrySetResult(true);
                owner.Finished?.TrySetResult(true);
            }
        }

        if (test.Context.IsFixtureInitializationCancelled)
        {
            lock (DetachedLock)
            {
                Volatile.Write(ref s_detached, s_detached.Where(t => !ReferenceEquals(t, test)).ToArray());
            }

            DetachedChanged?.Invoke();
        }
    }

    internal Task RunAfterFixturesAsync(Func<ValueTask<List<Exception>>> hook, Assembly? assembly = null, Type? type = null)
    {
        Task[] owners;
        lock (_lock)
        {
            owners = _owners.Where(pair => (type is null || pair.Key.Metadata.TestClassType == type)
                    && (assembly is null || pair.Key.Metadata.TestClassType.Assembly == assembly))
                // Session hooks wait for scoped teardown too. Scoped hooks wait only for
                // fixture resources, since physical completion itself awaits those hooks.
                .Select(pair => assembly is null
                    ? (pair.Value.Finished ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task
                    : pair.Value.ResourcesReleased.Task).ToArray();
        }

        return ObserveAsync(InvokeAfterOwnersAsync());

        async Task InvokeAfterOwnersAsync()
        {
            if (owners.Length > 0) await Task.WhenAll(owners).ConfigureAwait(false);
            await hook().ConfigureAwait(false);
        }
    }

    internal static bool ConflictsWithCancelledFixture(AbstractExecutableTest test)
    {
        foreach (var owner in Volatile.Read(ref s_detached))
        {
            if (ReferenceEquals(owner, test)) continue;
            if (owner.RequiresGlobalNotInParallelLock || test.RequiresGlobalNotInParallelLock) return true;

            var constraints = owner.Context.ParallelConstraints;
            var other = test.Context.ParallelConstraints;
            var group = constraints.OfType<ParallelGroupConstraint>().FirstOrDefault();
            var otherGroup = other.OfType<ParallelGroupConstraint>().FirstOrDefault();
            if (group?.Group != otherGroup?.Group) return true;
            if (group is not null && constraints.OfType<NotInParallelConstraint>().Any(c => c.NotInParallelConstraintKeys.Count == 0)
                && other.OfType<NotInParallelConstraint>().Any(c => c.NotInParallelConstraintKeys.Count == 0)) return true;
            var keys = constraints.OfType<NotInParallelConstraint>().SelectMany(c => c.NotInParallelConstraintKeys);
            if (other.OfType<NotInParallelConstraint>().Any(c => c.NotInParallelConstraintKeys.Intersect(keys).Any())) return true;
        }
        return false;
    }

    /// <summary>
    /// Raised after a cancelled fixture starts or stops occupying its test's parallel constraints.
    /// </summary>
    internal static event Action? DetachedChanged;

    /// <summary>
    /// The places of a [ParallelLimiter] of <paramref name="limitType"/> that cancelled fixtures
    /// still occupy, in this request or an earlier one.
    /// </summary>
    internal static int OccupiedPlaces(Type limitType)
    {
        var occupied = 0;
        foreach (var owner in Volatile.Read(ref s_detached))
        {
            if (owner.Context.ParallelLimiter?.GetType() == limitType)
            {
                occupied++;
            }
        }

        return occupied;
    }

    internal bool HasPending => Volatile.Read(ref _pending) is { IsCompleted: false };

    internal void Retain(AbstractExecutableTest test, Task execution)
    {
        lock (DetachedLock)
        {
            Volatile.Write(ref s_detached, [.. s_detached, test]);
        }

        DetachedChanged?.Invoke();
        Retain(execution);
    }

    // Cancelled static initialization owns resources but has no test or parallel constraints.
    internal void Retain(Task execution)
    {
        lock (_lock) _pending = _pending is { IsCompleted: false } previous ? Task.WhenAll(previous, ObserveAsync(execution)) : ObserveAsync(execution);
    }

    internal void Defer(Func<Task> cleanup)
    {
        lock (_lock) _pending = RunAfterAsync(_pending!, cleanup);
    }

    private static async Task RunAfterAsync(Task previous, Func<Task> cleanup)
    {
        // Never run teardown under the lock if the predecessor completes during handoff.
        await Task.Yield();
        await previous.ConfigureAwait(false);
        try
        {
            await cleanup().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("Deferred fixture cleanup failed: {0}", ex);
        }
    }

    private static async Task ObserveAsync(Task execution)
    {
        try
        {
            await execution.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("Cancelled fixture teardown failed: {0}", ex);
        }
    }
}
