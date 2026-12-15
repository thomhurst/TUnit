using System.Collections.Concurrent;
using System.IO.Pipes;
using TUnit.Assertions.Enums;
using TUnit.Core.Executors;
using TUnit.Core.Extensions;
using TUnit.Core.Interfaces;
using TUnit.Core.Logging;

namespace TUnit.TestProject.TestInstanceExecution;

// Each RPC regression owns its test host. The next request in that host releases the initializer.
internal static class FixtureRpcProbe
{
    internal static readonly string? Mode = Environment.GetEnvironmentVariable("TUNIT_RPC_FIXTURE_PROBE");
    internal static readonly ConcurrentQueue<string> Events = new();
    internal static readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal static readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal static readonly TaskCompletionSource Finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal static TestInstanceExecutorState? State;
    internal static bool SetupArmed;

    internal static void Record(string phase)
    {
        if (Mode is not null) Events.Enqueue(phase);
    }

    internal static async Task WaitForHookReleaseAsync(string scope)
    {
        var path = Path.Combine(TestContext.ResultsDirectory, scope);
        while (!File.Exists(path + ".release")) await Task.Delay(20);
        File.WriteAllText(path + ".finished", "");
    }
}

internal sealed class RpcLogSink(string path) : ILogSink, IDisposable
{
    private readonly ConcurrentQueue<string> _messages = new();

    internal static void Register(string name) =>
        TUnitLoggerFactory.AddSink(new RpcLogSink(Path.Combine(TestContext.ResultsDirectory, name + ".sink")));

    public bool IsEnabled(LogLevel level) => true;

    public void Log(LogLevel level, string message, Exception? exception, Context? context)
    {
        const string prefix = "rpc-sink:";
        var index = message.IndexOf(prefix, StringComparison.Ordinal);
        if (index >= 0) _messages.Enqueue(message.Substring(index + prefix.Length).TrimEnd());
    }

    public ValueTask LogAsync(LogLevel level, string message, Exception? exception, Context? context)
    {
        Log(level, message, exception, context);
        return default;
    }

    public void Dispose()
    {
        File.WriteAllLines(path + ".tmp", _messages);
        File.Move(path + ".tmp", path);
    }
}

public sealed class RpcFixtureParallelLimit : IParallelLimit
{
    public int Limit => 2;
}

[ParallelLimiter<RpcFixtureParallelLimit>]
[NotInParallel("deferred initializer RPC fixture")]
[TestExecutor<TestInstanceExecutorDispatcher>]
public class DeferredInitializerRpcFixture : IAsyncInitializer, IDisposable
{
    [ClassDataSource<DeferredInitializerRpcDependency>]
    public DeferredInitializerRpcDependency? Dependency { get; set; }

    public async ValueTask InitializeAsync(CancellationToken cancellationToken)
    {
        if (FixtureRpcProbe.Mode is not ("individual" or "synchronous" or "abort" or "fail-fast")) return;
        Dependency!.UsedByInitializer = true;
        FixtureRpcProbe.State = TestInstanceExecutorState.Current;
        FixtureRpcProbe.Events.Enqueue("initialize");
        FixtureRpcProbe.Entered.SetResult();
        if (FixtureRpcProbe.Mode == "individual")
        {
            RpcLogSink.Register("original");
            Console.WriteLine("rpc-sink:before-cancel");
            AttachTestArtifact("before-cancel");
            // Cancel during the child's registration. The second RPC releases it after the queue closes.
            try
            {
                await TestContext.Current!.AddDynamicTest(new DynamicTest<DeferredInitializerDynamicChild>
                {
                    TestMethod = child => child.Body(),
                    Attributes = [new DeferredInitializerDynamicChild.RegisterAttribute()]
                });
            }
            catch (InvalidOperationException) when (FixtureRpcProbe.Release.Task.IsCompleted)
            {
                FixtureRpcProbe.Events.Enqueue("queue-closed");
            }
        }
        if (FixtureRpcProbe.Mode == "synchronous") TestContext.Current!.Execution.Cancel();
        if (FixtureRpcProbe.Mode == "abort")
        {
            using var pipe = new NamedPipeClientStream(".", Environment.GetEnvironmentVariable("TUNIT_RPC_INITIALIZER_PIPE")!, PipeDirection.Out, PipeOptions.Asynchronous);
            await pipe.ConnectAsync();
        }

        if (FixtureRpcProbe.Mode == "synchronous")
        {
            // Exercise a dispatcher callback blocked before its first incomplete await.
            FixtureRpcProbe.Release.Task.GetAwaiter().GetResult();
        }
        else
        {
            await FixtureRpcProbe.Release.Task;
        }
        if (FixtureRpcProbe.Mode == "individual") await Console.Out.WriteLineAsync("rpc-sink:resumed");
        FixtureRpcProbe.State.CheckThread("resumed");
        if (Dependency is not { Disposed: false }) throw new InvalidOperationException("Dependency released during initialization.");
        FixtureRpcProbe.Events.Enqueue("resumed");
        if (FixtureRpcProbe.Mode == "fail-fast") throw new InvalidOperationException("Late initializer failure.");
    }

    [Test, Retry(1)]
    public void Body()
    {
        if (FixtureRpcProbe.Mode is "individual" or "synchronous" or "abort" or "fail-fast") FixtureRpcProbe.Events.Enqueue("body");
    }

    [Test, DependsOn(nameof(Body), ProceedOnFailure = true)]
    public void QueuedSibling() { }

    [After(Test)]
    public void AfterTest()
    {
        FixtureRpcProbe.Record("after-test");
        if (FixtureRpcProbe.Mode == "individual") AttachTestArtifact("after-test");
    }

    private static void AttachTestArtifact(string name)
    {
        var path = Path.Combine(TestContext.ResultsDirectory, name + ".txt");
        File.WriteAllText(path, name);
        FixtureRpcProbe.State!.Context.Output.AttachArtifact(path, name);
    }

    public void Dispose()
    {
        if (FixtureRpcProbe.Mode == "individual")
        {
            Console.WriteLine("rpc-sink:fixture-dispose");
            AttachTestArtifact("fixture-dispose");
        }
        FixtureRpcProbe.Record("dispose");
    }

    [After(Class)]
    public static async Task AfterClass()
    {
        if (FixtureRpcProbe.Mode is null) return;
        FixtureRpcProbe.Events.Enqueue("after-class");
        FixtureRpcProbe.Finished.TrySetResult();
        if (FixtureRpcProbe.Mode == "fail-fast") await FixtureRpcProbe.WaitForHookReleaseAsync("class");
    }
}

public static class DeferredInitializerRpcSessionHooks
{
    [After(Assembly)]
    public static async Task FinishAssembly(AssemblyHookContext assembly)
    {
        if (FixtureRpcProbe.Mode == "fail-fast" && assembly.TestSessionContext == FixtureRpcProbe.State?.Context.ClassContext.AssemblyContext.TestSessionContext)
            await FixtureRpcProbe.WaitForHookReleaseAsync("assembly");
    }

    [After(TestSession)]
    public static void AttachDeferredArtifact(TestSessionContext session)
    {
        if (session != FixtureRpcProbe.State?.Context.ClassContext.AssemblyContext.TestSessionContext) return;
        if (FixtureRpcProbe.Mode == "fail-fast")
        {
            var finished = new[] { "class", "assembly" }.All(scope => File.Exists(Path.Combine(TestContext.ResultsDirectory, scope + ".finished")));
            var path = Path.Combine(TestContext.ResultsDirectory, "scoped-hooks.txt");
            File.WriteAllText(path + ".tmp", finished.ToString());
            File.Move(path + ".tmp", path);
        }
        if (FixtureRpcProbe.Mode != "individual") return;
        session.GetDefaultLogger().LogInformation("rpc-sink:after-session");
        var file = new FileInfo(Path.Combine(TestContext.ResultsDirectory, "late-fixture.txt"));
        File.WriteAllText(file.FullName, session.Id);
        session.AddArtifact(new Artifact { File = file, DisplayName = "Late fixture output", Description = "Created by the original session hook." });
    }
}

public class DeferredInitializerDynamicChild
{
    public Task Body() => throw new InvalidOperationException("The child ran after its request completed.");

    public sealed class RegisterAttribute : Attribute, ITestRegisteredEventReceiver
    {
        public int Order => 0;

        public async ValueTask OnTestRegistered(TestRegisteredContext context)
        {
            (context.Events.OnDispose ??= new()).Add((_, _) =>
            {
                FixtureRpcProbe.Events.Enqueue("child-dispose");
                return default;
            });
            context.RegisterCleanup(() =>
            {
                FixtureRpcProbe.Events.Enqueue("child-cleanup");
                return default;
            });
            FixtureRpcProbe.State!.Context.Execution.Cancel();
            await FixtureRpcProbe.Release.Task;
        }
    }
}

public class DeferredInitializerRpcDependency : IDisposable
{
    public bool Disposed { get; private set; }
    internal bool UsedByInitializer { get; set; }

    public void Dispose()
    {
        Disposed = true;
        // The unstarted sibling also acquired a dependency during registration.
        if (UsedByInitializer) FixtureRpcProbe.Record("dependency");
    }
}

public class DeferredInitializerRpcControl
{
    [Test]
    public async Task TriggerFailFast()
    {
        if (FixtureRpcProbe.Mode != "fail-fast") return;
        await FixtureRpcProbe.Entered.Task;
        throw new InvalidOperationException("Trigger fail-fast during fixture initialization.");
    }

    [Test, DependsOn<DeferredInitializerRpcFixture>(nameof(DeferredInitializerRpcFixture.Body), ProceedOnFailure = true), ParallelLimiter<RpcFixtureParallelLimit>]
    public void IndependentSibling() { }

    [Test, DependsOn<DeferredInitializerRpcFixture>(nameof(DeferredInitializerRpcFixture.Body), ProceedOnFailure = true), NotInParallel("deferred initializer RPC fixture")]
    public void ConflictingSibling()
    {
        if (FixtureRpcProbe.Mode == "individual") throw new InvalidOperationException("A conflicting fixture overlapped initialization.");
    }

    [Test, NotInParallel("deferred initializer RPC fixture")]
    public void ConflictingLaterRequest()
    {
        if (FixtureRpcProbe.Mode != "individual") return;
        if (!FixtureRpcProbe.Finished.Task.IsCompleted) throw new InvalidOperationException("The previous request still owns this key.");
        RpcLogSink.Register("after");
        FixtureRpcProbe.State!.Context.GetDefaultLogger().LogInformation("rpc-sink:stale");
        Console.WriteLine("rpc-sink:after-request");
    }

    [Test]
    public async Task ReleaseAndVerify()
    {
        if (FixtureRpcProbe.Mode is not ("individual" or "synchronous" or "abort" or "fail-fast")) return;
        if (FixtureRpcProbe.Mode == "individual")
        {
            RpcLogSink.Register("later");
            Console.WriteLine("rpc-sink:later-request");
            await FixtureRpcProbe.State!.Context.GetDefaultLogger().LogInformationAsync("rpc-sink:saved-logger");
        }
        try
        {
            await Assert.That(FixtureRpcProbe.State!.Context.Execution.Result?.State).IsEqualTo(TestState.Cancelled);
            await Assert.That(FixtureRpcProbe.Events.ToArray()).IsEquivalentTo(new[] { "initialize" }, CollectionOrdering.Matching);
        }
        finally
        {
            FixtureRpcProbe.Release.TrySetResult();
        }
        await FixtureRpcProbe.Finished.Task;
        string[] expected = FixtureRpcProbe.Mode == "individual"
            ? ["initialize", "child-dispose", "child-cleanup", "queue-closed", "resumed", "after-test", "dispose", "dependency", "after-class"]
            : ["initialize", "resumed", "after-test", "dispose", "dependency", "after-class"];
        await Assert.That(FixtureRpcProbe.Events.ToArray()).IsEquivalentTo(expected, CollectionOrdering.Matching);
        await Assert.That(FixtureRpcProbe.State!.Dispatcher!.Stopped).IsTrue();
        await Assert.That(FixtureRpcProbe.State.CleanupFinished).IsTrue();
    }

    [Test]
    public void ArmSetupFailure() => FixtureRpcProbe.SetupArmed = FixtureRpcProbe.Mode is "setup" or "setup-cancel";

    [Test]
    public async Task VerifySetupCleanup()
    {
        if (FixtureRpcProbe.Mode is not ("setup" or "setup-cancel")) return;
        await Assert.That(FixtureRpcProbe.Events.ToArray()).IsEquivalentTo(new[] { "setup", "on-dispose", "cleanup" }, CollectionOrdering.Matching);
    }
}

public class PreSchedulerRpcFixture
{
    [Test, FailSetup]
    public void Body()
    {
        if (FixtureRpcProbe.Mode is "setup" or "setup-cancel")
        {
            FixtureRpcProbe.Events.Enqueue("body");
            throw new InvalidOperationException("A test ran after setup failed.");
        }
    }

    public sealed class FailSetupAttribute : Attribute, ITestRegisteredEventReceiver
    {
        public int Order => 0;

        public ValueTask OnTestRegistered(TestRegisteredContext context)
        {
            if (!FixtureRpcProbe.SetupArmed) return default;
            SourceRegistrar.RegisterGlobalInitializer(() =>
            {
                FixtureRpcProbe.Events.Enqueue("setup");
                FixtureRpcProbe.SetupArmed = false;
                if (FixtureRpcProbe.Mode == "setup-cancel") throw new OperationCanceledException("Intentional pre-scheduler setup cancellation.");
                throw new InvalidOperationException("Intentional pre-scheduler setup failure.");
            });
            (context.Events.OnDispose ??= new()).Add((_, _) =>
            {
                FixtureRpcProbe.Events.Enqueue("on-dispose");
                return default;
            });
            context.RegisterCleanup(() =>
            {
                FixtureRpcProbe.Events.Enqueue("cleanup");
                return default;
            });
            return default;
        }
    }
}
