using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using StreamJsonRpc;
using TUnit.RpcTests.Clients;

namespace TUnit.RpcTests;

public class TestingPlatformClientTests
{
    [Test]
    [Timeout(30_000)]
    public async Task MalformedFrame_FaultsPendingResponseListenerImmediately(CancellationToken cancellationToken)
    {
        using var serverListener = new TcpListener(IPAddress.Loopback, 0);
        serverListener.Start();
        var port = ((IPEndPoint)serverListener.LocalEndpoint).Port;

        using var tcpClient = new TcpClient();
        var connectTask = tcpClient.ConnectAsync(IPAddress.Loopback, port, cancellationToken).AsTask();
        using var serverClient = await serverListener.AcceptTcpClientAsync(cancellationToken);
        await connectTask;

        using var clientStream = tcpClient.GetStream();
        using var serverStream = serverClient.GetStream();
        using var rpc = new JsonRpc(new HeaderDelimitedMessageHandler(clientStream, clientStream, new SystemTextJsonFormatter
        {
            JsonSerializerOptions = RpcJsonSerializerOptions.Default
        }));
        using var client = new TestingPlatformClient(rpc, tcpClient);

        var runId = Guid.NewGuid();
        var listener = client.RegisterTestUpdatesListener(runId, _ => Task.CompletedTask);

        // Simulate MTP cancelling TcpMessageHandler.WriteRequestAsync after flushing headers
        // but before writing the body: the next frame's "Content-Length:" arrives where the
        // client expects the JSON body, triggering JsonReaderException on 'C'.
        const string nextFrame =
            "Content-Length: 92\r\n" +
            "Content-Type: application/testingplatform\r\n\r\n" +
            "{\"jsonrpc\":\"2.0\",\"method\":\"testing/testUpdates/tests\",\"params\":{\"runId\":\"00000000-0000-0000-0000-000000000000\",\"changes\":null}}";
        var corruptedBytes = Encoding.UTF8.GetBytes(
            $"Content-Length: {Encoding.UTF8.GetByteCount(nextFrame)}\r\n" +
            "Content-Type: application/testingplatform\r\n\r\n" +
            nextFrame);

        await serverStream.WriteAsync(corruptedBytes, cancellationToken);
        await serverStream.FlushAsync(cancellationToken);

        var ex = await Assert.That(async () =>
            await listener.WaitCompletionAsync().WaitAsync(TimeSpan.FromSeconds(5), cancellationToken))
            .Throws<InvalidOperationException>();

        await Assert.That(ex!.InnerException).IsAssignableTo<JsonException>();
        await Assert.That(ex.InnerException!.Message).Contains("'C'");

        // Listeners registered after disconnection must also fail immediately instead of hanging.
        var lateListener = client.RegisterTestUpdatesListener(Guid.NewGuid(), _ => Task.CompletedTask);
        var lateEx = await Assert.That(async () =>
            await lateListener.WaitCompletionAsync().WaitAsync(TimeSpan.FromSeconds(5), cancellationToken))
            .Throws<InvalidOperationException>();

        await Assert.That(lateEx!.InnerException).IsAssignableTo<JsonException>();
    }

    [Test]
    [Timeout(30_000)]
    public async Task MalformedFrameDuringRunTests_DoesNotLeakUnobservedListenerException(CancellationToken cancellationToken)
    {
        using var serverListener = new TcpListener(IPAddress.Loopback, 0);
        serverListener.Start();
        var port = ((IPEndPoint)serverListener.LocalEndpoint).Port;

        using var tcpClient = new TcpClient();
        var connectTask = tcpClient.ConnectAsync(IPAddress.Loopback, port, cancellationToken).AsTask();
        using var serverClient = await serverListener.AcceptTcpClientAsync(cancellationToken);
        await connectTask;

        using var clientStream = tcpClient.GetStream();
        using var serverStream = serverClient.GetStream();
        using var rpc = new JsonRpc(new HeaderDelimitedMessageHandler(clientStream, clientStream, new SystemTextJsonFormatter
        {
            JsonSerializerOptions = RpcJsonSerializerOptions.Default
        }));
        using var client = new TestingPlatformClient(rpc, tcpClient);

        var runTask = client.RunTestsAsync(Guid.NewGuid(), _ => Task.CompletedTask, cancellationToken: cancellationToken);

        const string nextFrame =
            "Content-Length: 92\r\n" +
            "Content-Type: application/testingplatform\r\n\r\n" +
            "{\"jsonrpc\":\"2.0\",\"method\":\"testing/testUpdates/tests\",\"params\":{\"runId\":\"00000000-0000-0000-0000-000000000000\",\"changes\":null}}";
        var corruptedBytes = Encoding.UTF8.GetBytes(
            $"Content-Length: {Encoding.UTF8.GetByteCount(nextFrame)}\r\n" +
            "Content-Type: application/testingplatform\r\n\r\n" +
            nextFrame);

        await serverStream.WriteAsync(corruptedBytes, cancellationToken);
        await serverStream.FlushAsync(cancellationToken);

        var ex = await Assert.That(async () =>
            await runTask.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken))
            .Throws<InvalidOperationException>();

        await Assert.That(ex!.Message).Contains("Disconnected reason:");

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }
}
