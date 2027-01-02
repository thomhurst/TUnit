using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;
using StreamJsonRpc;
using TUnit.RpcTests.Models;

namespace TUnit.RpcTests.Clients;

public sealed class TestingPlatformClient : IDisposable
{
    private readonly TcpClient _tcpClient;
    private readonly TargetHandler _targetHandler = new();
    private readonly object _disconnectionLock = new();
    private readonly StringBuilder _disconnectionReason = new();

    public TestingPlatformClient(JsonRpc jsonRpc, TcpClient tcpClient)
    {
        JsonRpcClient = jsonRpc;
        _tcpClient = tcpClient;
        JsonRpcClient.AddLocalRpcTarget(
            _targetHandler,
            new JsonRpcTargetOptions
            {
                MethodNameTransform = CommonMethodNameTransforms.CamelCase,
            });

        JsonRpcClient.Disconnected += JsonRpcClient_Disconnected;
        JsonRpcClient.StartListening();
        _ = JsonRpcClient.Completion.ContinueWith(
            static t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private void JsonRpcClient_Disconnected(object? sender, JsonRpcDisconnectedEventArgs e)
    {
        string reason;
        lock (_disconnectionLock)
        {
            _disconnectionReason.AppendLine("Disconnected reason:");
            _disconnectionReason.AppendLine(e.Reason.ToString());
            _disconnectionReason.AppendLine(e.Description);
            _disconnectionReason.AppendLine(e.Exception?.ToString());
            reason = _disconnectionReason.ToString();
        }

        _targetHandler.FailAll(new InvalidOperationException(reason, e.Exception));
    }

    public JsonRpc JsonRpcClient { get; }

    private async Task<T> CheckedInvokeAsync<T>(Func<Task<T>> func)
    {
        try
        {
            return await func();
        }
        catch (Exception ex) when (TryGetDisconnectionReason(out var reason))
        {
            throw new InvalidOperationException($"{ex.Message}\n{reason}", ex);
        }
    }

    private bool TryGetDisconnectionReason(out string reason)
    {
        lock (_disconnectionLock)
        {
            if (_disconnectionReason.Length > 0)
            {
                reason = _disconnectionReason.ToString();
                return true;
            }
        }

        reason = string.Empty;
        return false;
    }

    public void RegisterLogListener(LogsCollector listener)
        => _targetHandler.RegisterLogListener(listener);

    public void RegisterTelemetryListener(TelemetryCollector listener)
        => _targetHandler.RegisterTelemetryListener(listener);

    public async Task<InitializeResponse> InitializeAsync(CancellationToken cancellationToken = default)
        => await CheckedInvokeAsync(async () => await JsonRpcClient.InvokeWithParameterObjectAsync<InitializeResponse>(
            "initialize",
            new InitializeRequest(Environment.ProcessId, new ClientInfo("test-client"),
                new ClientCapabilities(new ClientTestingCapabilities(DebuggerProvider: false))),
            cancellationToken: cancellationToken));

    public async Task ExitAsync()
    {
        try
        {
            await JsonRpcClient.NotifyWithParameterObjectAsync("exit", new object());
        }
        catch
        {
            // Best effort — connection may already be gone
        }
    }

    public async Task<ResponseListener> DiscoverTestsAsync(Guid requestId, Func<TestNodeUpdate[], Task> action, CancellationToken cancellationToken = default)
        => await CheckedInvokeAsync(async () =>
        {
            var discoveryListener = new TestNodeUpdatesResponseListener(requestId, action);
            _targetHandler.RegisterResponseListener(discoveryListener);
            try
            {
                await JsonRpcClient.InvokeWithParameterObjectAsync("testing/discoverTests", new DiscoveryRequest(RunId: requestId), cancellationToken: cancellationToken);
                return (ResponseListener)discoveryListener;
            }
            catch
            {
                _targetHandler.AbandonResponseListener(discoveryListener);
                throw;
            }
        });

    public async Task<ResponseListener> RunTestsAsync(Guid requestId, Func<TestNodeUpdate[], Task> action, TestNode[]? testNodes = null, CancellationToken cancellationToken = default, bool expectSessionFailure = false)
        => await CheckedInvokeAsync(async () =>
        {
            var runListener = new TestNodeUpdatesResponseListener(requestId, action);
            _targetHandler.RegisterResponseListener(runListener);
            try
            {
                try
                {
                    await JsonRpcClient.InvokeWithParameterObjectAsync("testing/runTests", new RunTestsRequest(RunId: requestId, Tests: testNodes), cancellationToken: cancellationToken);
                }
                catch (OperationCanceledException) when (expectSessionFailure && cancellationToken.IsCancellationRequested)
                {
                    // The caller cancelled this RPC. Observe the server's end-of-updates independently.
                }
                catch (RemoteInvocationException ex) when (expectSessionFailure && ex.Message.Contains("TestAdapter testSession failure"))
                {
                    // A failed session still sends terminal test updates and the end-of-updates notification.
                }

                return (ResponseListener)runListener;
            }
            catch
            {
                _targetHandler.AbandonResponseListener(runListener);
                throw;
            }
        });

    /// <summary>
    /// Registers a listener for incoming testing/testUpdates/tests notifications keyed by the
    /// given runId, without sending any RPC itself. Used by tests that need to observe how the
    /// server attributes the runId field on inbound notifications (e.g. #6001 finding 3).
    /// </summary>
    public ResponseListener RegisterTestUpdatesListener(Guid runId, Func<TestNodeUpdate[], Task> action)
    {
        var listener = new TestNodeUpdatesResponseListener(runId, action);
        _targetHandler.RegisterResponseListener(listener);
        return listener;
    }

    public void Dispose()
    {
        JsonRpcClient.Dispose();
        _tcpClient.Dispose();
    }

    public record Log(LogLevel LogLevel, string Message);

    private sealed class TargetHandler
    {
        private readonly ConcurrentDictionary<Guid, ResponseListener> _listeners = new();
        private readonly ConcurrentBag<LogsCollector> _logListeners = [];
        private readonly ConcurrentBag<TelemetryCollector> _telemetryPayloads = [];
        private Exception? _failure;

        public void RegisterTelemetryListener(TelemetryCollector listener)
            => _telemetryPayloads.Add(listener);

        public void RegisterLogListener(LogsCollector listener)
            => _logListeners.Add(listener);

        public void RegisterResponseListener(ResponseListener responseListener)
        {
            if (!_listeners.TryAdd(responseListener.RequestId, responseListener))
            {
                return;
            }

            var failure = Volatile.Read(ref _failure);
            if (failure is not null && _listeners.TryRemove(responseListener.RequestId, out var listener))
            {
                listener.Fail(failure);
            }
        }

        public void AbandonResponseListener(ResponseListener responseListener)
        {
            _listeners.TryRemove(responseListener.RequestId, out _);
            responseListener.ObserveFaultIfAny();
        }

        public void FailAll(Exception exception)
        {
            Interlocked.CompareExchange(ref _failure, exception, null);
            foreach (var key in _listeners.Keys)
            {
                if (_listeners.TryRemove(key, out var listener))
                {
                    listener.Fail(exception);
                }
            }
        }

        [JsonRpcMethod("client/attachDebugger", UseSingleObjectParameterDeserialization = true)]
        public static Task AttachDebuggerAsync(AttachDebuggerInfo attachDebuggerInfo) => throw new NotImplementedException();

        [JsonRpcMethod("testing/testUpdates/tests")]
        public async Task TestsUpdateAsync(Guid runId, TestNodeUpdate[]? changes)
        {
            if (_listeners.TryGetValue(runId, out var responseListener))
            {
                if (changes is null)
                {
                    responseListener.Complete();
                    _listeners.TryRemove(runId, out _);
                    return;
                }

                await responseListener.OnMessageReceiveAsync(changes);
            }
        }

        [JsonRpcMethod("telemetry/update", UseSingleObjectParameterDeserialization = true)]
        public Task TelemetryAsync(TelemetryPayload telemetry)
        {
            foreach (var listener in _telemetryPayloads)
            {
                listener.Add(telemetry);
            }

            return Task.CompletedTask;
        }

        [JsonRpcMethod("client/log")]
        public Task LogAsync(LogLevel level, string message)
        {
            foreach (var listener in _logListeners)
            {
                listener.Add(new Log(level, message));
            }

            return Task.CompletedTask;
        }
    }
}

public abstract class ResponseListener(Guid requestId)
{
    private readonly TaskCompletionSource _allMessageReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Guid RequestId { get; } = requestId;

    public abstract Task OnMessageReceiveAsync(object message);

    internal void Complete() => _allMessageReceived.TrySetResult();

    internal void Fail(Exception exception) => _allMessageReceived.TrySetException(exception);

    internal void ObserveFaultIfAny()
    {
        var task = _allMessageReceived.Task;
        if (task.IsFaulted)
        {
            _ = task.Exception;
        }
        else if (!task.IsCompleted)
        {
            _ = task.ContinueWith(
                static t => _ = t.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

#pragma warning disable VSTHRD003
    public Task WaitCompletionAsync() => _allMessageReceived.Task;
#pragma warning restore VSTHRD003
}

public sealed class TestNodeUpdatesResponseListener(Guid requestId, Func<TestNodeUpdate[], Task> action)
    : ResponseListener(requestId)
{
    public override async Task OnMessageReceiveAsync(object message)
        => await action((TestNodeUpdate[])message);
}
