using System.Net;
using System.Net.Sockets;
using CliWrap;
using StreamJsonRpc;
using TUnit.RpcTests.Clients;
using TUnit.RpcTests.Models;
using TUnit.Tests.Shared;

namespace TUnit.RpcTests;

/// <summary>
/// Owns a running TUnit.TestProject subprocess in <c>--server</c> mode plus the
/// JSON-RPC connection to it. Use <see cref="StartAsync"/> to spin one up and
/// dispose it to tear everything down.
/// </summary>
internal sealed class TestHostSession : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CommandTask<CommandResult> _cliProcess;
    private readonly TcpClient _tcpClient;
    private readonly NetworkStream _stream;
    private readonly JsonRpc _rpc;

    private static readonly TimeSpan HostStartupTimeout = TimeSpan.FromMinutes(3);

    public TestingPlatformClient Client { get; }

    private TestHostSession(
        TcpListener listener,
        CommandTask<CommandResult> cliProcess,
        TcpClient tcpClient,
        NetworkStream stream,
        JsonRpc rpc,
        TestingPlatformClient client)
    {
        _listener = listener;
        _cliProcess = cliProcess;
        _tcpClient = tcpClient;
        _stream = stream;
        _rpc = rpc;
        Client = client;
    }

    public static async Task<TestHostSession> StartAsync(string framework, CancellationToken cancellationToken, string? fixtureProbe = null, bool reflection = false, string? initializerPipe = null, string? resultsDirectory = null)
    {
        await TestProjectBuilds.EnsureBuiltAsync(framework, cancellationToken);

        var listener = new TcpListener(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var cliProcess = Cli.Wrap(DotNetCli.Path)
            .WithWorkingDirectory(TestProjectBuilds.WorkingDirectory)
            // Start the built host directly. `dotnet run --no-build` evaluates the project with
            // MSBuild first, which costs seconds of CPU per session on a busy runner.
            .WithArguments([
                TestProjectBuilds.HostAssemblyPath(framework),
                "--server",
                "--client-port", port.ToString(),
                .. resultsDirectory is null ? Array.Empty<string>() : new[] { "--results-directory", resultsDirectory },
                .. reflection ? new[] { "--reflection" } : Array.Empty<string>(),
                .. fixtureProbe == "fail-fast" ? new[] { "--fail-fast" } : Array.Empty<string>()
            ])
            // The RPC host is an implementation detail of this suite. Keep the outer
            // TUnit.RpcTests report, but do not generate or upload one per RPC run.
            .WithEnvironmentVariables(new Dictionary<string, string?>
            {
                ["TUNIT_DISABLE_HTML_REPORTER"] = "true",
                ["TUNIT_RPC_FIXTURE_PROBE"] = fixtureProbe,
                ["TUNIT_RPC_INITIALIZER_PIPE"] = initializerPipe
            })
            .WithStandardOutputPipe(PipeTarget.Null)
            .WithStandardErrorPipe(PipeTarget.Null)
            .WithValidation(CommandResultValidation.None)
            .ExecuteAsync(cancellationToken);

        // The host is the full TUnit.TestProject. On a loaded CI runner (macOS at 100% CPU while
        // other test modules run) it took over 60 seconds to connect, so this budget is generous:
        // a healthy host connects as soon as it is up, and a host that exits early is still
        // reported at once.
        var tcpClient = await AcceptWithTimeoutAsync(listener, cliProcess.Task, HostStartupTimeout, port, cancellationToken);

        var stream = tcpClient.GetStream();
        var rpc = new JsonRpc(new HeaderDelimitedMessageHandler(stream, stream, new SystemTextJsonFormatter
        {
            JsonSerializerOptions = RpcJsonSerializerOptions.Default
        }));

        var client = new TestingPlatformClient(rpc, tcpClient);

        using (var initCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            initCts.CancelAfter(HostStartupTimeout);
            await client.InitializeAsync(initCts.Token);
        }

        return new TestHostSession(listener, cliProcess, tcpClient, stream, rpc, client);
    }

    private static async Task<TcpClient> AcceptWithTimeoutAsync(
        TcpListener listener,
        Task<CommandResult> cliProcessTask,
        TimeSpan timeout,
        int port,
        CancellationToken cancellationToken)
    {
        var acceptTask = listener.AcceptTcpClientAsync(cancellationToken).AsTask();
        var timeoutTask = Task.Delay(timeout, cancellationToken);
        var completed = await Task.WhenAny(cliProcessTask, acceptTask, timeoutTask);

        if (completed == timeoutTask)
        {
            throw new TimeoutException($"Timeout waiting for TCP connection after {timeout.TotalSeconds}s on port {port}");
        }

        if (completed == cliProcessTask)
        {
            var result = await cliProcessTask;
            throw new InvalidOperationException($"Test host exited unexpectedly before connecting (exit code {result.ExitCode})");
        }

        return await acceptTask;
    }

    public async Task<List<TestNodeUpdate>> DiscoverAsync(CancellationToken cancellationToken)
    {
        var updates = new List<TestNodeUpdate>();
        var response = await Client.DiscoverTestsAsync(Guid.NewGuid(), batch =>
        {
            lock (updates) updates.AddRange(batch);
            return Task.CompletedTask;
        }, cancellationToken);

        await response.WaitCompletionAsync();
        return updates;
    }

    public async Task<List<TestNodeUpdate>> RunAsync(
        TestNode[]? tests,
        CancellationToken cancellationToken,
        bool expectSessionFailure = false,
        Action<TestNodeUpdate[]>? onUpdate = null)
    {
        var updates = new List<TestNodeUpdate>();
        var response = await Client.RunTestsAsync(Guid.NewGuid(), batch =>
        {
            lock (updates) updates.AddRange(batch);
            onUpdate?.Invoke(batch);
            return Task.CompletedTask;
        }, tests, cancellationToken, expectSessionFailure);

        await response.WaitCompletionAsync();
        return updates;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await Client.ExitAsync();
        }
        finally
        {
            Client.Dispose();
            await _stream.DisposeAsync();
            _tcpClient.Dispose();
            _rpc.Dispose();
            _listener.Stop();

            try
            {
                using var killCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await _cliProcess.Task.WaitAsync(killCts.Token);
            }
            catch
            {
                // Best effort — subprocess may already be gone or stuck
            }
        }
    }
}
