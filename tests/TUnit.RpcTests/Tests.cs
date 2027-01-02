using System.IO.Pipes;
using TUnit.RpcTests.Models;

namespace TUnit.RpcTests;

[NotInParallel(nameof(Tests))]
public class Tests
{
    public static IEnumerable<Func<string>> Frameworks()
    {
        yield return () => "net10.0";
        yield return () => "net11.0";
    }

    [Test]
    [Arguments("individual", false)]
    [Arguments("individual", true)]
    [Arguments("synchronous", false)]
    [Arguments("synchronous", true)]
    [Arguments("abort", false)]
    [Arguments("abort", true)]
    [Arguments("fail-fast", false)]
    [Arguments("fail-fast", true)]
    [Timeout(300_000)]
    public async Task StuckInitializerReturnsCancelledAndCleansUpAfterRelease(string mode, bool reflection, CancellationToken cancellationToken)
    {
        var pipeName = $"tunit-init-{Guid.NewGuid():N}";
        using var pipe = mode == "abort" ? new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous) : null;
        using var abort = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var results = Path.Combine(TestContext.ResultsDirectory, pipeName);
        await using var session = await TestHostSession.StartAsync("net11.0", cancellationToken, mode, reflection, pipeName, results);
        var discovered = (await session.DiscoverAsync(cancellationToken)).Select(update => update.Node).ToArray();
        var stuck = discovered.Single(node => node.Uid.Contains(".DeferredInitializerRpcFixture.") && node.Uid.Contains(".Body.") && node.ExecutionState == "discovered");
        var queued = discovered.Single(node => node.Uid.Contains(".QueuedSibling.") && node.ExecutionState == "discovered");
        var fail = discovered.Single(node => node.Uid.Contains(".TriggerFailFast.") && node.ExecutionState == "discovered");
        var release = discovered.Single(node => node.Uid.Contains(".ReleaseAndVerify.") && node.ExecutionState == "discovered");

        var independent = discovered.Single(node => node.Uid.Contains(".IndependentSibling.") && node.ExecutionState == "discovered");
        var conflicting = discovered.Single(node => node.Uid.Contains(".ConflictingSibling.") && node.ExecutionState == "discovered");
        TestNode[] selected = mode switch
        {
            "individual" => [stuck, independent, conflicting],
            "fail-fast" => [stuck, fail, queued],
            _ => [stuck]
        };
        var inProgress = mode == "abort"
            ? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
            : null;
        var run = session.RunAsync(selected, abort.Token, expectSessionFailure: true, onUpdate: inProgress is null ? null : batch =>
        {
            if (batch.Any(update => update.Node.Uid == stuck.Uid && update.Node.ExecutionState == "in-progress"))
            {
                inProgress.TrySetResult();
            }
        });
        if (pipe is not null)
        {
            await pipe.WaitForConnectionAsync(cancellationToken);
            // Wait for MTP's 200ms idle update timer to finish writing the "in-progress" notification
            // before sending $/cancelRequest. Cancelling the per-request token while MTP's
            // TcpMessageHandler.WriteRequestAsync is between flushing Content-Length headers and
            // writing the JSON body leaves an orphaned header on the TCP stream (#8280).
            await Task.WhenAny(inProgress!.Task, run).WaitAsync(cancellationToken);
            await abort.CancelAsync();
        }
        var first = await run.WaitAsync(cancellationToken);
        var terminal = first.Where(update => update.Node.Uid == stuck.Uid && update.Node.ExecutionState is not (null or "in-progress")).ToArray();
        // MTP may close the update stream when the client explicitly cancels its RPC.
        // ReleaseAndVerify also checks the engine's terminal result before opening the gate.
        if (mode == "abort") await Assert.That(terminal.Length).IsLessThanOrEqualTo(1);
        else await Assert.That(terminal.Length).IsEqualTo(1);
        foreach (var update in terminal) await Assert.That(update.Node.ExecutionState).IsEqualTo("canceled");
        if (mode == "individual")
        {
            await Assert.That(first.Count(update => update.Node.Uid == independent.Uid && update.Node.ExecutionState == "passed")).IsEqualTo(1);
            await Assert.That(first.Count(update => update.Node.Uid == conflicting.Uid && update.Node.ExecutionState == "skipped")).IsEqualTo(1);
            var sameKey = discovered.Single(node => node.Uid.Contains(".ConflictingLaterRequest.") && node.ExecutionState == "discovered");
            var later = await session.RunAsync([sameKey], cancellationToken);
            await Assert.That(later.Count(update => update.Node.Uid == sameKey.Uid && update.Node.ExecutionState == "skipped")).IsEqualTo(1);
        }

        string? index = null;
        if (mode == "individual")
        {
            var locator = Directory.GetFiles(results, "tunit-deferred-artifacts-*.location.txt").Single();
            index = File.ReadAllLines(locator).Last();
            await Assert.That(File.Exists(index)).IsFalse();
            await Assert.That(File.Exists(Path.Combine(results, "late-fixture.txt"))).IsFalse();
        }

        try
        {
            var second = await session.RunAsync([release], cancellationToken).WaitAsync(cancellationToken);
            await Assert.That(second.Count(update => update.Node.Uid == release.Uid && update.Node.ExecutionState == "passed")).IsEqualTo(1);
            await Assert.That(second.Any(update => update.Node.Uid == stuck.Uid)).IsFalse();
            if (mode == "fail-fast")
            {
                var sameKey = discovered.Single(node => node.Uid.Contains(".ConflictingLaterRequest.") && node.ExecutionState == "discovered");
                var duringClassHook = await session.RunAsync([sameKey], cancellationToken);
                await Assert.That(duringClassHook.Count(update => update.Node.Uid == sameKey.Uid && update.Node.ExecutionState == "skipped")).IsEqualTo(1);
                File.WriteAllText(Path.Combine(results, "class.release"), "");
                while (!File.Exists(Path.Combine(results, "class.finished"))) await Task.Delay(20, cancellationToken);
                var duringAssemblyHook = await session.RunAsync([sameKey], cancellationToken);
                await Assert.That(duringAssemblyHook.Count(update => update.Node.Uid == sameKey.Uid && update.Node.ExecutionState == "skipped")).IsEqualTo(1);
            }
        }
        finally
        {
            if (mode == "fail-fast")
            {
                File.WriteAllText(Path.Combine(results, "class.release"), "");
                File.WriteAllText(Path.Combine(results, "assembly.release"), "");
            }
        }
        if (mode == "fail-fast")
        {
            var hookOrder = Path.Combine(results, "scoped-hooks.txt");
            while (!File.Exists(hookOrder)) await Task.Delay(20, cancellationToken);
            await Assert.That(await File.ReadAllTextAsync(hookOrder, cancellationToken)).IsEqualTo("True");
        }
        if (mode == "individual")
        {
            // The locator is already published. Its index appears after the deferred hook creates its output.
            while (!File.Exists(index)) await Task.Delay(20, cancellationToken);
            var listing = await File.ReadAllTextAsync(index!, cancellationToken);
            var lateFile = Path.Combine(results, "late-fixture.txt");
            await Assert.That(listing).Contains($"Late fixture output: {lateFile}");
            foreach (var name in new[] { "after-test", "fixture-dispose" })
            {
                var path = Path.Combine(results, name + ".txt");
                await Assert.That(listing.Split(Environment.NewLine).Count(line => line == $"{name}: {path}")).IsEqualTo(1);
                await Assert.That(await File.ReadAllTextAsync(path, cancellationToken)).IsEqualTo(name);
            }
            await Assert.That(listing).DoesNotContain("before-cancel.txt");
            await Assert.That(listing).Contains($"Session {await File.ReadAllTextAsync(lateFile, cancellationToken)}");
            await Assert.That(Directory.GetFiles(results, "tunit-deferred-artifacts-*.location.txt").Length).IsEqualTo(1);

            var originalSink = Path.Combine(results, "original.sink");
            var laterSink = Path.Combine(results, "later.sink");
            while (!File.Exists(originalSink) || !File.Exists(laterSink)) await Task.Delay(20, cancellationToken);
            await Assert.That(await File.ReadAllLinesAsync(originalSink, cancellationToken)).IsEquivalentTo(
                new[] { "before-cancel", "saved-logger", "resumed", "fixture-dispose", "after-session" }, TUnit.Assertions.Enums.CollectionOrdering.Matching);
            await Assert.That(await File.ReadAllLinesAsync(laterSink, cancellationToken)).IsEquivalentTo(new[] { "later-request" });

            // The final class hook can signal just before the coordinator releases the key.
            var sameKey = discovered.Single(node => node.Uid.Contains(".ConflictingLaterRequest.") && node.ExecutionState == "discovered");
            while (true)
            {
                var later = await session.RunAsync([sameKey], cancellationToken).WaitAsync(cancellationToken);
                if (later.Any(update => update.Node.Uid == sameKey.Uid && update.Node.ExecutionState == "passed")) break;
                await Assert.That(later.Count(update => update.Node.Uid == sameKey.Uid && update.Node.ExecutionState == "skipped")).IsEqualTo(1);
                await Task.Delay(20, cancellationToken);
            }
            await Assert.That(await File.ReadAllLinesAsync(Path.Combine(results, "after.sink"), cancellationToken)).IsEquivalentTo(new[] { "after-request" });
        }
    }

    [Test]
    [Arguments("setup", false)]
    [Arguments("setup", true)]
    [Arguments("setup-cancel", false)]
    [Arguments("setup-cancel", true)]
    [Timeout(300_000)]
    public async Task FailedPreSchedulerSetupCompletesRegistrations(string mode, bool reflection, CancellationToken cancellationToken)
    {
        await using var session = await TestHostSession.StartAsync("net11.0", cancellationToken, mode, reflection);
        var nodes = (await session.DiscoverAsync(cancellationToken)).Select(update => update.Node).Where(node => node.ExecutionState == "discovered").ToArray();
        var arm = nodes.Single(node => node.Uid.Contains(".ArmSetupFailure."));
        var fixture = nodes.Single(node => node.Uid.Contains(".PreSchedulerRpcFixture."));
        var verify = nodes.Single(node => node.Uid.Contains(".VerifySetupCleanup."));
        var armed = await session.RunAsync([arm], cancellationToken);
        await Assert.That(armed.Count(update => update.Node.ExecutionState == "passed")).IsEqualTo(1);
        var failed = await session.RunAsync([fixture], cancellationToken, expectSessionFailure: true);
        if (mode == "setup")
        {
            await Assert.That(failed.Count(update => update.Node.ExecutionState == "error" && update.Node.ExtensionData?["error.message"].GetString() == "Intentional pre-scheduler setup failure.")).IsEqualTo(1);
        }
        else
        {
            // Cancellation during setup ends the request before the scheduler publishes a test node.
            await Assert.That(failed.Any(update => update.Node.Uid == fixture.Uid)).IsFalse();
        }
        var verified = await session.RunAsync([verify], cancellationToken);
        await Assert.That(verified.Count(update => update.Node.ExecutionState == "passed")).IsEqualTo(1);
    }

    [Test]
    [Timeout(300_000)]
    [Retry(3)]
    [MethodDataSource(nameof(Frameworks))]
    public async Task Discovery_ReturnsFullTestCatalogue(string framework, CancellationToken cancellationToken)
    {
        await using var session = await TestHostSession.StartAsync(framework, cancellationToken);

        var updates = await session.DiscoverAsync(cancellationToken);

        var discovered = updates.Where(x => x.Node.ExecutionState is "discovered").ToArray();
        await Assert.That(discovered).Count().IsGreaterThanOrEqualTo(4000);
    }

    [Test]
    [Timeout(300_000)]
    [Retry(3)]
    [MethodDataSource(nameof(Frameworks))]
    public async Task RunTests_WithUidFilter_ExecutesOnlySelectedTests(string framework, CancellationToken cancellationToken)
    {
        await using var session = await TestHostSession.StartAsync(framework, cancellationToken);

        var discovered = await session.DiscoverAsync(cancellationToken);

        var basicTests = discovered
            .Select(x => x.Node)
            .Where(node => node.Uid.Contains(".BasicTests."))
            .ToArray();

        await Assert.That(basicTests).Count().IsGreaterThan(0);

        var runUpdates = await session.RunAsync(basicTests, cancellationToken);

        var executed = runUpdates.Where(x => x.Node.ExecutionState is not null and not "in-progress").ToArray();
        var passed = executed.Count(x => x.Node.ExecutionState == "passed");

        using (Assert.Multiple())
        {
            await Assert.That(executed).Count().IsEqualTo(basicTests.Length);
            await Assert.That(passed).IsEqualTo(basicTests.Length);
        }
    }

    [Test]
    [Timeout(300_000)]
    [MethodDataSource(nameof(Frameworks))]
    public async Task LifecycleVerification_UsesOnlyTheCurrentRun(string framework, CancellationToken cancellationToken)
    {
        await using var session = await TestHostSession.StartAsync(framework, cancellationToken);
        var discovered = await session.DiscoverAsync(cancellationToken);
        var tests = discovered.Select(update => update.Node)
            .Where(node => node.ExecutionState == "discovered" && (node.Uid.Contains(".TestInstanceExecutorGeneratedTests.")
                || node.Uid.Contains(".GeneratedInstancesHaveExactlyOneCompleteLifecycle.")))
            .ToArray();
        await Assert.That(tests).Count().IsEqualTo(4);

        for (var run = 0; run < 2; run++)
        {
            var updates = await session.RunAsync(tests, cancellationToken);
            var completed = updates.Select(update => update.Node).Where(node => node.ExecutionState is not null and not "in-progress");
            await Assert.That(completed.Select(node => (node.Uid, node.ExecutionState))).IsEquivalentTo(tests.Select(test => (test.Uid, (string?)"passed")));
        }
    }

    // No [Retry] on this one by design: it pins the regression for #6001. A flaky failure
    // here is exactly the signal we want to preserve — retrying would mask a re-introduced
    // race rather than surface it.
    [Test]
    [Timeout(600_000)]
    [MethodDataSource(nameof(Frameworks))]
    public async Task RunTests_ConcurrentRpcsOnSameSession_AllReceiveFullResults(string framework, CancellationToken cancellationToken)
    {
        // Regression for https://github.com/thomhurst/TUnit/issues/6001 — concurrent testing/runTests
        // RPCs on a single MTP server-mode session were producing zero results for some calls because
        // per-session state (cancellation token, initializer handlers) was mutated on every RPC.
        await using var session = await TestHostSession.StartAsync(framework, cancellationToken);

        var discovered = await session.DiscoverAsync(cancellationToken);

        var basicTests = discovered
            .Select(x => x.Node)
            .Where(node => node.Uid.Contains(".BasicTests."))
            .ToArray();

        await Assert.That(basicTests).Count().IsGreaterThan(0);

        const int concurrentRpcs = 4;
        const int iterations = 3;

        for (var iteration = 0; iteration < iterations; iteration++)
        {
            var runTasks = Enumerable.Range(0, concurrentRpcs)
                .Select(_ => session.RunAsync(basicTests, cancellationToken))
                .ToArray();

            var allUpdates = await Task.WhenAll(runTasks);

            for (var rpc = 0; rpc < allUpdates.Length; rpc++)
            {
                var executed = allUpdates[rpc]
                    .Where(x => x.Node.ExecutionState is not null and not "in-progress")
                    .ToArray();

                await Assert.That(executed.Length)
                    .IsEqualTo(basicTests.Length)
                    .Because($"Iteration {iteration}, RPC #{rpc} expected {basicTests.Length} results but received {executed.Length}");
            }
        }
    }

    // Confirms the upstream Microsoft.Testing.Platform behaviour reported in issue #6001
    // (finding 3): sending a non-Guid runId silently coerces to Guid.Empty rather than
    // returning a protocol error. Skipped because the fix lives in microsoft/testfx — keep
    // this as a canonical repro to attach when filing upstream, and to unskip once MTP
    // changes the behaviour.
    [Test, Skip("Confirms MTP-side coercion of malformed runId to Guid.Empty — pending upstream fix in microsoft/testfx (linked from issue #6001).")]
    [Timeout(120_000)]
    [MethodDataSource(nameof(Frameworks))]
    public async Task RunTests_WithMalformedRunId_ServerAttributesUpdatesToGuidEmpty(string framework, CancellationToken cancellationToken)
    {
        await using var session = await TestHostSession.StartAsync(framework, cancellationToken);

        var discovered = await session.DiscoverAsync(cancellationToken);
        var someTest = discovered
            .Select(x => x.Node)
            .Where(node => node.Uid.Contains(".BasicTests."))
            .Take(1)
            .ToArray();
        await Assert.That(someTest).Count().IsGreaterThan(0);

        var emptyRunIdUpdates = new List<TestNodeUpdate>();
        var listener = session.Client.RegisterTestUpdatesListener(Guid.Empty, batch =>
        {
            lock (emptyRunIdUpdates) emptyRunIdUpdates.AddRange(batch);
            return Task.CompletedTask;
        });

        await session.Client.JsonRpcClient.InvokeWithParameterObjectAsync(
            "testing/runTests",
            new
            {
                runId = "not-a-guid",
                tests = someTest
            },
            cancellationToken: cancellationToken);

        await listener.WaitCompletionAsync();

        await Assert.That(emptyRunIdUpdates)
            .Count()
            .IsGreaterThan(0)
            .Because("If MTP rejected the malformed runId as a protocol error, we would never receive notifications attributed to Guid.Empty. If we do, MTP silently coerced.");
    }

    [Test]
    [Timeout(300_000)]
    [Retry(3)]
    [MethodDataSource(nameof(Frameworks))]
    public async Task RunTests_WithSkippedTest_ReportsSkippedState(string framework, CancellationToken cancellationToken)
    {
        await using var session = await TestHostSession.StartAsync(framework, cancellationToken);

        var discovered = await session.DiscoverAsync(cancellationToken);

        var skipTest = discovered
            .Select(x => x.Node)
            .Where(node => node.Uid.Contains(".SimpleSkipTest."))
            .ToArray();

        await Assert.That(skipTest).Count().IsGreaterThan(0);

        var runUpdates = await session.RunAsync(skipTest, cancellationToken);

        var skipped = runUpdates
            .Where(x => x.Node.ExecutionState == "skipped")
            .ToArray();

        await Assert.That(skipped).Count().IsGreaterThan(0);
    }

    // Regression for https://github.com/thomhurst/TUnit/issues/1327 - MTP's server-mode serializer only
    // sends Exception.Message and Exception.StackTrace to IDE clients, never the InnerException chain,
    // so Rider and Visual Studio showed just the outermost exception. The engine must fold the chain
    // into both fields for non-console clients.
    [Test]
    [Timeout(300_000)]
    [Retry(3)]
    [MethodDataSource(nameof(Frameworks))]
    public async Task RunTests_WithNestedException_ReportsInnerExceptionsToIdeClients(string framework, CancellationToken cancellationToken)
    {
        await using var session = await TestHostSession.StartAsync(framework, cancellationToken);

        var discovered = await session.DiscoverAsync(cancellationToken);

        var nestedExceptionTests = discovered
            .Select(x => x.Node)
            .Where(node => node.Uid.Contains(".NestedExceptionTests."))
            .ToArray();

        await Assert.That(nestedExceptionTests).Count().IsEqualTo(1);

        var runUpdates = await session.RunAsync(nestedExceptionTests, cancellationToken);

        var failed = runUpdates
            .Select(x => x.Node)
            .Where(node => node.ExecutionState is "error" or "failed")
            .ToArray();

        await Assert.That(failed).Count().IsEqualTo(1);

        var errorMessage = failed[0].ExtensionData?["error.message"].GetString();
        var errorStackTrace = failed[0].ExtensionData?["error.stacktrace"].GetString();

        using (Assert.Multiple())
        {
            await Assert.That(errorMessage).Contains("Thrown from Method1");
            await Assert.That(errorMessage).Contains("System.ArgumentException: Thrown from Method2");
            await Assert.That(errorMessage).Contains("System.InvalidOperationException: Thrown from Method3");
            await Assert.That(errorStackTrace).Contains("NestedExceptionTests.Test()");
            await Assert.That(errorStackTrace).Contains("NestedExceptionTests.Method1()");
            await Assert.That(errorStackTrace).Contains("NestedExceptionTests.Method2()");
            await Assert.That(errorStackTrace).Contains("NestedExceptionTests.Method3()");
        }
    }

    // Regression for https://github.com/thomhurst/TUnit/issues/1327 - a multi-member AggregateException
    // used to be reduced to its first member before reporting, so IDE clients never saw the siblings.
    [Test]
    [Timeout(300_000)]
    [Retry(3)]
    [MethodDataSource(nameof(Frameworks))]
    public async Task RunTests_WithAggregateException_ReportsEverySiblingToIdeClients(string framework, CancellationToken cancellationToken)
    {
        await using var session = await TestHostSession.StartAsync(framework, cancellationToken);

        var discovered = await session.DiscoverAsync(cancellationToken);

        var aggregateTests = discovered
            .Select(x => x.Node)
            .Where(node => node.Uid.Contains(".IdeExceptionReportingTests.") && node.Uid.Contains(".AggregateFailures."))
            .ToArray();

        await Assert.That(aggregateTests).Count().IsEqualTo(1);

        var runUpdates = await session.RunAsync(aggregateTests, cancellationToken);

        var failed = runUpdates
            .Select(x => x.Node)
            .Where(node => node.ExecutionState is "error" or "failed")
            .ToArray();

        await Assert.That(failed).Count().IsEqualTo(1);

        var errorMessage = failed[0].ExtensionData?["error.message"].GetString();
        var errorStackTrace = failed[0].ExtensionData?["error.stacktrace"].GetString();

        using (Assert.Multiple())
        {
            await Assert.That(errorMessage).Contains("System.InvalidOperationException: First failure");
            await Assert.That(errorMessage).Contains("System.ArgumentException: Second failure");
            await Assert.That(errorMessage).Contains("System.FormatException: Second failure cause");
            await Assert.That(errorStackTrace).Contains("IdeExceptionReportingTests.First()");
            await Assert.That(errorStackTrace).Contains("IdeExceptionReportingTests.Second()");
        }
    }

    // Regression for https://github.com/thomhurst/TUnit/issues/1327 - the timeout explanation is what IDE
    // clients receive as error.message, and it used to carry only the immediate diagnostic message.
    [Test]
    [Timeout(300_000)]
    [Retry(3)]
    [MethodDataSource(nameof(Frameworks))]
    public async Task RunTests_WithTimeoutDiagnosticChain_ReportsEveryDiagnosticMessageToIdeClients(string framework, CancellationToken cancellationToken)
    {
        await using var session = await TestHostSession.StartAsync(framework, cancellationToken);

        var discovered = await session.DiscoverAsync(cancellationToken);

        var timeoutTests = discovered
            .Select(x => x.Node)
            .Where(node => node.Uid.Contains(".IdeExceptionReportingTests.") && node.Uid.Contains("Timeout_With_Nested_Diagnostic"))
            .ToArray();

        await Assert.That(timeoutTests).Count().IsEqualTo(1);

        var runUpdates = await session.RunAsync(timeoutTests, cancellationToken);

        var timedOut = runUpdates
            .Select(x => x.Node)
            .Where(node => node.ExecutionState is "timed-out")
            .ToArray();

        await Assert.That(timedOut).Count().IsEqualTo(1);

        var errorMessage = timedOut[0].ExtensionData?["error.message"].GetString();

        using (Assert.Multiple())
        {
            await Assert.That(errorMessage).Contains("timed out");
            await Assert.That(errorMessage).Contains("Custom task cancellation diagnostic");
            await Assert.That(errorMessage).Contains("Inner diagnostic");
            await Assert.That(errorMessage).Contains("System.FormatException: Root cause");
        }
    }
}
