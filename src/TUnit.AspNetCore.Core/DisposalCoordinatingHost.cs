using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Hosting;

namespace TUnit.AspNetCore;

// Minimal-hosting entry points dispose the host from app.Run() while the test factory
// also disposes it. ServiceProvider marks itself disposed before releasing singletons,
// so a second DisposeAsync alone does not wait for those releases to finish.
// Both paths also share one stop so disposal cannot overtake ApplicationStopped callbacks.
internal sealed class DisposalCoordinatingHost(IHost inner) : IHost, IAsyncDisposable
{
    private readonly object _stopLock = new();
    private TaskCompletionSource? _stop;
    private readonly TaskCompletionSource _disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly AsyncLocal<bool> _disposing = new();
    private int _disposalStarted;

    public IServiceProvider Services => inner.Services;

    public Task StartAsync(CancellationToken cancellationToken = default) => inner.StartAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        // The initiating caller's token governs the stop. Other callers join a stop in
        // progress before they can dispose services, even if their tokens are canceled.
        // A failed or canceled stop is not cached: a later caller (such as a retried
        // factory disposal) must be able to stop the host again.
        TaskCompletionSource stop;
        lock (_stopLock)
        {
            if (_stop is { } current && (!current.Task.IsCompleted || current.Task.IsCompletedSuccessfully))
            {
                return current.Task;
            }

            stop = _stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        // Started outside the lock: stopping raises ApplicationStopping, which can re-enter this method.
        _ = StopInnerAsync(stop, cancellationToken);
        return stop.Task;
    }

    private async Task StopInnerAsync(TaskCompletionSource stop, CancellationToken cancellationToken)
    {
        try
        {
            await inner.StopAsync(cancellationToken).ConfigureAwait(false);
            stop.SetResult();
        }
        catch (OperationCanceledException exception)
        {
            stop.SetCanceled(exception.CancellationToken);
        }
        catch (Exception exception)
        {
            stop.SetException(exception);
        }
    }

    public void Dispose()
    {
        // Concurrent synchronous callers do not block on asynchronous disposal.
        // Factory teardown uses StopAsync to await the shared completion instead.
        if (Interlocked.Exchange(ref _disposalStarted, 1) != 0)
        {
            return;
        }

        _disposing.Value = true;
        try
        {
            inner.Dispose();
            _disposed.TrySetResult();
        }
        catch (Exception exception)
        {
            _disposed.TrySetException(exception);
            // The initiating caller gets the exception directly. There may be no other waiter.
            _ = _disposed.Task.Exception;
            throw;
        }
        finally
        {
            _disposing.Value = false;
        }
    }

    public ValueTask DisposeAsync()
    {
        // The host is itself owned by DI. Disposing its provider re-enters this
        // wrapper on the same execution context; waiting there would deadlock.
        if (_disposing.Value)
        {
            return default;
        }

        return Interlocked.Exchange(ref _disposalStarted, 1) == 0
            ? DisposeInnerAsync()
            : new ValueTask(_disposed.Task);
    }

    private async ValueTask DisposeInnerAsync()
    {
        _disposing.Value = true;
        try
        {
            if (inner is IAsyncDisposable asyncDisposable)
            {
                await asyncDisposable.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                inner.Dispose();
            }

            _disposed.TrySetResult();
        }
        catch (Exception exception)
        {
            _disposed.TrySetException(exception);
            // The initiating caller gets the exception directly. There may be no other waiter.
            _ = _disposed.Task.Exception;
            throw;
        }
        finally
        {
            _disposing.Value = false;
        }
    }
}

// WebApplicationFactory calls synchronous Dispose after awaiting StopAsync. Finish
// async disposal here, including any disposal already started by app.Run().
internal sealed class DisposalAwaitingHost(IHost inner, DisposalCoordinatingHost applicationHost) : IHost
{
    public IServiceProvider Services => inner.Services;
    public Task StartAsync(CancellationToken cancellationToken = default) => inner.StartAsync(cancellationToken);
    public void Dispose() => inner.Dispose();

    // This wrapper is used by factory teardown: stopping also finishes application disposal.
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        Exception? stopException = null;
        try
        {
            await applicationHost.StopAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            stopException = exception;
        }

        try
        {
            await applicationHost.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception disposalException) when (stopException is not null)
        {
            throw new AggregateException(stopException, disposalException);
        }

        if (stopException is not null)
        {
            ExceptionDispatchInfo.Capture(stopException).Throw();
        }
    }
}
