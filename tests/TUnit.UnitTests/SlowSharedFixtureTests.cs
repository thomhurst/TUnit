#if NET

using System.Collections.Concurrent;
using System.Globalization;
using TUnit.Core;
using TUnit.Core.Enums;
using TUnit.Core.Interfaces;
using TUnit.Core.Tracking;
using TUnit.Engine;
using TUnit.Engine.Scheduling;
using TUnit.Engine.Services;
using TUnit.Engine.Services.TestExecution;
using TUnit.Playwright;

namespace TUnit.UnitTests;

/// <summary>
/// The lifecycle of shared fixtures that are slow to initialize: starting them before the tests that use
/// them, cancelling them with the run, and reporting how long they took.
/// </summary>
public class SlowSharedFixtureTests
{
    // Only bounds a hang: a healthy run finishes in milliseconds.
    private static readonly TimeSpan HangTimeout = TimeSpan.FromMinutes(2);

    [Test]
    [Arguments(SharedType.PerTestSession)]
    [Arguments(SharedType.PerAssembly)]
    [Arguments(SharedType.PerClass)]
    [Arguments(SharedType.Keyed)]
    public async Task EagerFixture_StartsBeforeItsTest_WhichWaitsForTheSameInitialization(SharedType shared)
    {
        await using var engine = new EngineSlice();
        var fixture = await ResolveAsync<GatedFixture<EagerScopes>>(shared, eager: true);
        var test = engine.CreateTest(fixture);

        engine.Eager.Start([test]);
        await fixture.Started.WaitAsync(HangTimeout);

        await Assert.That(await ResolveAsync<GatedFixture<EagerScopes>>(shared, eager: true)).IsSameReferenceAs(fixture);
        var consumer = engine.InitializeAsync(test);
        await Assert.That(consumer.IsCompleted).IsFalse();

        fixture.Gate.SetResult();
        await consumer.WaitAsync(HangTimeout);
        await Assert.That(fixture.InitializeCount).IsEqualTo(1);
    }

    [Test]
    [Arguments(SharedType.PerTestSession, false)]
    [Arguments(SharedType.PerClass, false)]
    [Arguments(SharedType.Keyed, false)]
    [Arguments(SharedType.None, false)]
    [Arguments(SharedType.None, true)]
    public async Task OtherFixture_StartsWithItsFirstTest(SharedType shared, bool eager)
    {
        await using var engine = new EngineSlice();
        var started = await ResolveAsync<GatedFixture<LazyScopes>>(SharedType.Keyed, eager: true, key: Guid.NewGuid().ToString());
        started.Gate.SetResult();
        var fixture = await ResolveAsync<GatedFixture<LazyScopes>>(shared, eager);
        fixture.Gate.SetResult();
        var test = engine.CreateTest(fixture, started);

        // Everything that starts eagerly has finished after this, so the absence is not a race.
        engine.Eager.Start([test]);
        await engine.Eager.WaitAsync().WaitAsync(HangTimeout);
        await Assert.That(started.InitializeCount).IsEqualTo(1);
        await Assert.That(fixture.InitializeCount).IsEqualTo(0);

        await engine.InitializeAsync(test).WaitAsync(HangTimeout);
        await Assert.That(fixture.InitializeCount).IsEqualTo(1);
    }

    [Test]
    public async Task EagerFixture_DoesNotStart_WhenNoTestThatUsesItRuns()
    {
        await using var engine = new EngineSlice();
        var used = await ResolveAsync<GatedFixture<Excluded>>(SharedType.Keyed, eager: true);
        var filteredOut = await ResolveAsync<GatedFixture<Excluded>>(SharedType.Keyed, eager: true);
        var skipped = await ResolveAsync<GatedFixture<Excluded>>(SharedType.Keyed, eager: true);
        var failed = await ResolveAsync<GatedFixture<Excluded>>(SharedType.Keyed, eager: true);
        used.Gate.SetResult();

        var runs = engine.CreateTest(used);
        engine.CreateTest(filteredOut);
        var skippedTest = engine.CreateTest(skipped);
        skippedTest.Context.SkipReason = "skipped";
        var failedTest = engine.CreateTest(failed);
        failedTest.SetResult(TestState.Failed, new InvalidOperationException("registration failed"));

        engine.Eager.Start([runs, skippedTest, failedTest]);
        await engine.Eager.WaitAsync().WaitAsync(HangTimeout);

        await Assert.That(used.InitializeCount).IsEqualTo(1);
        await Assert.That(filteredOut.InitializeCount).IsEqualTo(0);
        await Assert.That(skipped.InitializeCount).IsEqualTo(0);
        await Assert.That(failed.InitializeCount).IsEqualTo(0);
    }

    [Test]
    public async Task EagerFixture_IsInitializedAfterTheFixturesItDependsOn()
    {
        await using var engine = new EngineSlice();
        var outer = await ResolveAsync<OuterFixture>(SharedType.Keyed, eager: true);
        var test = engine.CreateTest(outer);

        engine.Eager.Start([test]);
        await outer.Inner.Started.WaitAsync(HangTimeout);
        await Assert.That(outer.InnerWasReady).IsNull();

        outer.Inner.Gate.SetResult();
        await engine.Eager.WaitAsync().WaitAsync(HangTimeout);
        await Assert.That(outer.InnerWasReady).IsTrue();
    }

    // When a test starts them, an object reached by paths of different lengths starts at the deepest.
    [Test]
    public async Task EagerFixture_StartsASharedDependency_BeforeEveryFixtureThatHoldsIt()
    {
        await using var engine = new EngineSlice();
        var root = await ResolveAsync<DiamondFixture>(SharedType.Keyed, eager: true);
        var test = engine.CreateTest(root);

        engine.Eager.Start([test]);
        await root.Short.Dependency.Started.WaitAsync(HangTimeout);
        await Assert.That(root.Long.Dependent.DependencyWasReady).IsNull();

        root.Short.Dependency.Gate.SetResult();
        await engine.Eager.WaitAsync().WaitAsync(HangTimeout);
        await Assert.That(root.Long.Dependent.DependencyWasReady).IsTrue();
    }

    [Test]
    public async Task EagerFixture_IsLeftToItsTests_WhenItsResourcesBelongToATestAttempt()
    {
        await using var engine = new EngineSlice();
        var fixture = await ResolveAsync<AttemptFixture>(SharedType.Keyed, eager: true);

        engine.Eager.Start([engine.CreateTest(fixture)]);
        await engine.Eager.WaitAsync().WaitAsync(HangTimeout);

        await Assert.That(fixture.InitializeCount).IsEqualTo(0);
    }

    [Test]
    public async Task EagerFailure_ReachesTheTests_NotTheRun()
    {
        await using var engine = new EngineSlice();
        var fixture = await ResolveAsync<GatedFixture<Failing>>(SharedType.Keyed, eager: true);
        var failure = new InvalidOperationException("the fixture did not start");
        var first = engine.CreateTest(fixture);
        var second = engine.CreateTest(fixture);

        engine.Eager.Start([first, second]);
        fixture.Gate.SetException(failure);

        // Does not throw, so the failure was observed here.
        await engine.Eager.WaitAsync().WaitAsync(HangTimeout);

        await Assert.That(await CatchAsync(engine.InitializeAsync(first))).IsSameReferenceAs(failure);
        await Assert.That(await CatchAsync(engine.InitializeAsync(second))).IsSameReferenceAs(failure);
        await Assert.That(fixture.InitializeCount).IsEqualTo(1);
    }

    // The tests can all end without needing the fixture, for example when a dependency fails.
    [Test]
    public async Task EagerFixture_IsNotDisposedWhileItStarts()
    {
        await using var engine = new EngineSlice();
        var outer = await ResolveAsync<OuterFixture>(SharedType.Keyed, eager: true);
        var test = engine.CreateTest(outer);
        engine.Eager.Start([test]);
        await outer.Inner.Started.WaitAsync(HangTimeout);

        var cleanup = engine.CleanupAsync(test);
        await Assert.That(cleanup.IsCompleted).IsFalse();
        await Assert.That(outer.IsDisposed).IsFalse();
        await Assert.That(outer.Inner.IsDisposed).IsFalse();

        outer.Inner.Gate.SetResult();
        await cleanup.WaitAsync(HangTimeout);
        await Assert.That(outer.InnerWasReady).IsTrue();
        await Assert.That(outer.IsDisposed).IsTrue();
        await Assert.That(outer.Inner.IsDisposed).IsTrue();
    }

    [Test]
    public async Task CancellingTheRun_CancelsAnEagerFixture_AndDisposesItOnceItHasStopped()
    {
        await using var engine = new EngineSlice();
        var fixture = await ResolveAsync<CancellableFixture>(SharedType.Keyed, eager: true);
        var test = engine.CreateTest(fixture);
        engine.Eager.Start([test]);
        await fixture.Started.WaitAsync(HangTimeout);

        engine.Run.Cancel();
        await fixture.Cancelled.WaitAsync(HangTimeout);

        var cleanup = engine.CleanupAsync(test);
        await Assert.That(cleanup.IsCompleted).IsFalse();
        await Assert.That(fixture.IsDisposed).IsFalse();

        fixture.Unwind.SetResult();
        await cleanup.WaitAsync(HangTimeout);
        await Assert.That(fixture.IsDisposed).IsTrue();
    }

    // A fixture can own resources that a fixture inside it still uses while that one stops.
    [Test]
    public async Task CancellingTheRun_KeepsTheEagerParent_UntilItsChildHasStopped()
    {
        await using var engine = new EngineSlice();
        var parent = await ResolveAsync<ParentFixture>(SharedType.Keyed, eager: true);
        var test = engine.CreateTest(parent);
        engine.Eager.Start([test]);
        await parent.Inner.Started.WaitAsync(HangTimeout);

        engine.Run.Cancel();
        await parent.Inner.Cancelled.WaitAsync(HangTimeout);

        var cleanup = engine.CleanupAsync(test);
        await Assert.That(engine.Eager.WaitAsync().IsCompleted).IsFalse();
        await Assert.That(cleanup.IsCompleted).IsFalse();
        await Assert.That(parent.IsDisposed).IsFalse();

        parent.Inner.Unwind.SetResult();
        await cleanup.WaitAsync(HangTimeout);
        await Assert.That(parent.IsDisposed).IsTrue();
        await Assert.That(parent.Inner.IsDisposed).IsTrue();
    }

    // The same when a test starts them. The parent has no initializer, so only its child is running.
    [Test]
    [Arguments("constructor argument")]
    [Arguments("method argument")]
    [Arguments("test class")]
    public async Task CancellingTheRun_KeepsTheParentThatATestStarted_UntilItsChildHasStopped(string usedAs)
    {
        await using var engine = new EngineSlice();
        var parent = new PlainParent();
        var isTestClass = usedAs == "test class";
        var test = isTestClass ? engine.CreateTest() : engine.CreateTest(parent);
        if (isTestClass)
        {
            test.Context.Metadata.TestDetails.ClassInstance = parent;
        }

        var consumer = usedAs == "constructor argument"
            ? engine.Lifecycle.InitializeObjectForExecutionAsync(parent, test.Context)
            : engine.InitializeAsync(test);
        await parent.Inner.Started.WaitAsync(HangTimeout);

        engine.Run.Cancel();
        await Assert.That(await CatchAsync(consumer)).IsAssignableTo<OperationCanceledException>();

        var disposal = isTestClass ? TestExecutor.DisposeTestInstance(test) : engine.CleanupAsync(test);
        await Assert.That(disposal.IsCompleted).IsFalse();
        await Assert.That(parent.IsDisposed).IsFalse();

        parent.Inner.Unwind.SetResult();
        await disposal.WaitAsync(HangTimeout);
        await Assert.That(parent.IsDisposed).IsTrue();
    }

    // Cleanup does not wait for a fixture that is not disposed. A dependency that it still uses waits for it instead.
    [Test]
    [Arguments("constructor argument")]
    [Arguments("method argument")]
    public async Task CancellingTheRun_KeepsTheDependencyOfAnUndisposableFixture_UntilItHasStopped(string usedAs)
    {
        await using var engine = new EngineSlice();
        var fixture = new UndisposableUser();
        fixture.Dependency.Gate.SetResult();
        var test = engine.CreateTest(fixture);

        var consumer = usedAs == "constructor argument"
            ? engine.Lifecycle.InitializeObjectForExecutionAsync(fixture, test.Context)
            : engine.InitializeAsync(test);
        await fixture.Started.WaitAsync(HangTimeout);

        engine.Run.Cancel();
        await Assert.That(await CatchAsync(consumer)).IsAssignableTo<OperationCanceledException>();

        var cleanup = engine.CleanupAsync(test);
        await Assert.That(cleanup.IsCompleted).IsFalse();
        await Assert.That(fixture.Dependency.IsDisposed).IsFalse();

        fixture.Unwind.SetResult();
        await cleanup.WaitAsync(HangTimeout);
        await Assert.That(fixture.Dependency.IsDisposed).IsTrue();
    }

    [Test]
    public async Task CancellingTheRun_DoesNotKeepAFixture_UntilAnUnrelatedOneHasStopped()
    {
        await using var engine = new EngineSlice();
        var parent = new PlainParent();
        var unrelated = new PlainParent();
        unrelated.Inner.Unwind.SetResult();
        var test = engine.CreateTest(unrelated, parent);
        var consumer = engine.InitializeAsync(test);
        await parent.Inner.Started.WaitAsync(HangTimeout);

        engine.Run.Cancel();
        await Assert.That(await CatchAsync(consumer)).IsAssignableTo<OperationCanceledException>();

        await ObjectInitializer.WaitBeforeDisposalAsync(unrelated).AsTask().WaitAsync(HangTimeout);
        await Assert.That(ObjectInitializer.WaitBeforeDisposalAsync(parent).IsCompleted).IsFalse();
        parent.Inner.Unwind.SetResult();
    }

    // Tracking records which object holds the child. Reading the getter again when the run is cancelled
    // could miss it, and dispose the parent while the child is still running.
    [Test]
    public async Task CancellingTheRun_KeepsTheParent_WhoseGetterNoLongerReturnsTheRunningChild()
    {
        await using var engine = new EngineSlice();
        var parent = new HidingParent();
        var test = engine.CreateTest(parent);
        parent.Hide = true;

        var consumer = engine.InitializeAsync(test);
        await parent.Running().Started.WaitAsync(HangTimeout);

        engine.Run.Cancel();
        await Assert.That(await CatchAsync(consumer)).IsAssignableTo<OperationCanceledException>();

        var disposal = engine.CleanupAsync(test);
        await Assert.That(disposal.IsCompleted).IsFalse();
        await Assert.That(parent.IsDisposed).IsFalse();

        parent.Running().Unwind.SetResult();
        await disposal.WaitAsync(HangTimeout);
        await Assert.That(parent.IsDisposed).IsTrue();
    }

    // A Playwright fixture keeps its initialization itself, per attempt. When it can be cancelled, its
    // disposal still waits for that initialization, which the test stopped waiting for.
    [Test]
    public async Task CancellingTheRun_KeepsAnAttemptFixture_UntilItsInitializationHasReturned()
    {
        await using var engine = new EngineSlice();
        var fixture = new CancellableContextFixture { BrowserFixture = null! };
        var test = engine.CreateTest(fixture);

        var consumer = engine.InitializeAsync(test);
        await fixture.Started.WaitAsync(HangTimeout);

        engine.Run.Cancel();
        await Assert.That(await CatchAsync(consumer)).IsAssignableTo<OperationCanceledException>();

        var disposal = engine.CleanupAsync(test);
        await Assert.That(disposal.IsCompleted).IsFalse();
        await Assert.That(fixture.IsDisposed).IsFalse();

        fixture.Unwind.SetResult();
        await disposal.WaitAsync(HangTimeout);
        await Assert.That(fixture.IsDisposed).IsTrue();
    }

    // Disposal waits for what was started. It does not look for anything else, which could start it.
    [Test]
    public async Task DisposingAParent_StartsNothing()
    {
        await using var engine = new EngineSlice();
        var parent = new PlainParent();
        var test = engine.CreateTest(parent);
        var reads = parent.Reads;

        await engine.CleanupAsync(test).WaitAsync(HangTimeout);

        await Assert.That(parent.IsDisposed).IsTrue();
        await Assert.That(parent.Reads).IsEqualTo(reads);
        await Assert.That(parent.Inner.Started.IsCompleted).IsFalse();
    }

    [Test]
    public async Task CleanupThatBeginsBeforeAnEagerFixtureStarts_WaitsUntilItHasStopped()
    {
        await using var engine = new EngineSlice();
        var outer = await ResolveAsync<CancellableOuterFixture>(SharedType.Keyed, eager: true);
        var test = engine.CreateTest(outer);
        engine.Eager.Start([test]);
        await outer.Inner.Started.WaitAsync(HangTimeout);

        var cleanup = engine.CleanupAsync(test);
        await Assert.That(outer.Started.IsCompleted).IsFalse();

        outer.Inner.Gate.SetResult();
        await outer.Started.WaitAsync(HangTimeout);
        engine.Run.Cancel();
        await outer.Cancelled.WaitAsync(HangTimeout);
        await Assert.That(cleanup.IsCompleted).IsFalse();
        await Assert.That(outer.IsDisposed).IsFalse();

        outer.Unwind.SetResult();
        await cleanup.WaitAsync(HangTimeout);
        await Assert.That(outer.IsDisposed).IsTrue();
    }

    [Test]
    public async Task TestClassThatInitializesItself_IsDisposedOnceItHasStopped()
    {
        await using var engine = new EngineSlice();
        var instance = new CancellableFixture();
        var test = engine.CreateTest();
        test.Context.Metadata.TestDetails.ClassInstance = instance;
        var consumer = engine.InitializeAsync(test);
        await instance.Started.WaitAsync(HangTimeout);

        engine.Run.Cancel();
        await Assert.That(await CatchAsync(consumer)).IsAssignableTo<OperationCanceledException>();

        var disposal = TestExecutor.DisposeTestInstance(test);
        await Assert.That(disposal.IsCompleted).IsFalse();
        await Assert.That(instance.IsDisposed).IsFalse();

        instance.Unwind.SetResult();
        await disposal.WaitAsync(HangTimeout);
        await Assert.That(instance.IsDisposed).IsTrue();
    }

    // The scope disposes the fixture itself, so the tracker cannot hold that back.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ScopeOfADataRow_IsDisposedOnceItsFixtureHasStopped(bool nested)
    {
        await using var engine = new EngineSlice();
        var parent = new ParentFixture();
        var scopes = new DataRowScopeCollection();
        var scope = new Scope();
        scopes.RegisterObject(scopes.Register(scope), nested ? parent : parent.Inner);
        scopes.CaptureOwnership();
        var test = engine.CreateTest();
        var consumer = engine.Lifecycle.InitializeObjectForExecutionAsync(parent.Inner, test.Context);
        await parent.Inner.Started.WaitAsync(HangTimeout);

        engine.Run.Cancel();
        await Assert.That(await CatchAsync(consumer)).IsAssignableTo<OperationCanceledException>();

        var release = scopes.CompleteAsync().AsTask();
        await Assert.That(release.IsCompleted).IsFalse();
        await Assert.That(scope.IsDisposed).IsFalse();

        parent.Inner.Unwind.SetResult();
        await release.WaitAsync(HangTimeout);
        await Assert.That(scope.IsDisposed).IsTrue();
    }

    // Neither the tracker nor the scope's own pins know an object that has nothing to dispose, and the
    // root has no initialization to wait for. Only the ownership that was captured leads to the child.
    [Test]
    public async Task ScopeOfADataRow_IsDisposedOnceAnInitializerWithNothingToDisposeHasStopped()
    {
        await using var engine = new EngineSlice();
        var root = new PlainRoot();
        var scopes = new DataRowScopeCollection();
        var scope = new Scope();
        scopes.RegisterObject(scopes.Register(scope), root);
        scopes.CaptureOwnership();
        var test = engine.CreateTest();
        var consumer = engine.Lifecycle.InitializeObjectForExecutionAsync(root.Inner, test.Context);
        await root.Inner.Started.WaitAsync(HangTimeout);

        engine.Run.Cancel();
        await Assert.That(await CatchAsync(consumer)).IsAssignableTo<OperationCanceledException>();

        var release = scopes.CompleteAsync().AsTask();
        await Assert.That(release.IsCompleted).IsFalse();
        await Assert.That(scope.IsDisposed).IsFalse();

        root.Inner.Unwind.SetResult();
        await release.WaitAsync(HangTimeout);
        await Assert.That(scope.IsDisposed).IsTrue();
    }

    // A fixture outside the scope uses a service that the scope created for it. The service itself has
    // nothing to initialize.
    [Test]
    public async Task ScopeOfADataRow_IsDisposedOnceTheEagerFixtureThatUsesItsServiceHasStopped()
    {
        await using var engine = new EngineSlice();
        var fixture = await ResolveAsync<ServiceFixture>(SharedType.Keyed, eager: true);
        var scopes = new DataRowScopeCollection();
        var scope = new Scope();
        scopes.RegisterObject(scopes.Register(scope), fixture.Service);
        scopes.CaptureOwnership();
        var test = engine.CreateTest(fixture);
        engine.Eager.Start([test]);
        await fixture.Started.WaitAsync(HangTimeout);

        engine.Run.Cancel();
        await fixture.Cancelled.WaitAsync(HangTimeout);

        var release = scopes.CompleteAsync().AsTask();
        await Assert.That(release.IsCompleted).IsFalse();
        await Assert.That(scope.IsDisposed).IsFalse();

        fixture.Unwind.SetResult();
        await release.WaitAsync(HangTimeout);
        await Assert.That(scope.IsDisposed).IsTrue();
    }

    // Nothing can stop such an initializer, so cancelling the run must not depend on it.
    [Test]
    public async Task CancellingTheRun_DoesNotWaitForAnEagerFixtureThatTakesNoToken()
    {
        await using var engine = new EngineSlice();
        var fixture = await ResolveAsync<GatedFixture<Uncancellable>>(SharedType.Keyed, eager: true);
        var test = engine.CreateTest(fixture);
        engine.Eager.Start([test]);
        await fixture.Started.WaitAsync(HangTimeout);

        engine.Run.Cancel();

        await engine.Eager.WaitAsync().WaitAsync(HangTimeout);
        await engine.CleanupAsync(test).WaitAsync(HangTimeout);
        fixture.Gate.SetResult();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task CancellingTheRun_CancelsAFixtureThatATestStarted(bool constructorArgument)
    {
        await using var engine = new EngineSlice();
        var fixture = await ResolveAsync<CancellableFixture>(SharedType.Keyed, eager: false);
        fixture.Unwind.SetResult();
        var test = engine.CreateTest(fixture);

        var consumer = constructorArgument
            ? engine.Lifecycle.InitializeObjectForExecutionAsync(fixture, test.Context)
            : engine.InitializeAsync(test);
        await fixture.Started.WaitAsync(HangTimeout);
        await Assert.That(fixture.Cancelled.IsCompleted).IsFalse();

        engine.Run.Cancel();

        await fixture.Cancelled.WaitAsync(HangTimeout);
        await Assert.That(await CatchAsync(consumer)).IsAssignableTo<OperationCanceledException>();
    }

    [Test]
    public async Task CancellingTheRun_StopsATestThatWaitsForAConstructorArgument()
    {
        await using var engine = new EngineSlice();
        var fixture = await ResolveAsync<GatedFixture<Uncancellable>>(SharedType.Keyed, eager: false);
        var test = engine.CreateTest(fixture);
        var consumer = engine.Lifecycle.InitializeObjectForExecutionAsync(fixture, test.Context);
        await fixture.Started.WaitAsync(HangTimeout);

        engine.Run.Cancel();

        await Assert.That(await CatchAsync(consumer)).IsAssignableTo<OperationCanceledException>();
        fixture.Gate.SetResult();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task CancellingTheRun_DoesNotFailOrRetryTheTestThatStartsAConstructorArgument(bool cancellable)
    {
        await using var engine = new EngineSlice();
        var gated = await ResolveAsync<GatedFixture<Uncancellable>>(SharedType.Keyed, eager: false);
        var stopping = await ResolveAsync<CancellableFixture>(SharedType.Keyed, eager: false);
        stopping.Unwind.SetResult();
        object fixture = cancellable ? stopping : gated;
        var test = engine.CreateTest(fixture);
        test.Context.Metadata.TestDetails.RetryLimit = 3;
        var attempts = 0;

        var execution = RetryHelper.ExecuteWithRetry(test.Context, async () =>
        {
            attempts++;
            await engine.Lifecycle.InitializeObjectForExecutionAsync(fixture, test.Context);
        });
        await (cancellable ? stopping.Started : gated.Started).WaitAsync(HangTimeout);
        await Assert.That(test.HasRunInitializers).IsTrue();

        engine.Run.Cancel();

        await Assert.That(await CatchAsync(execution)).IsTypeOf<RunCanceledException>();
        await Assert.That(attempts).IsEqualTo(1);
        gated.Gate.SetResult();
    }

    [Test]
    public async Task CancellingTheRun_DoesNotHideThatAConstructorArgumentFailed()
    {
        await using var engine = new EngineSlice();
        var fixture = await ResolveAsync<GatedFixture<Uncancellable>>(SharedType.Keyed, eager: false);
        var failure = new InvalidOperationException("the fixture did not start");
        fixture.Gate.SetException(failure);
        engine.Run.Cancel();

        var consumer = engine.Lifecycle.InitializeObjectForExecutionAsync(fixture, engine.CreateTest(fixture).Context);

        await Assert.That(await CatchAsync(consumer)).IsSameReferenceAs(failure);
    }

    // Other tests can share the fixture, so it must outlive the test that started it.
    [Test]
    public async Task CancellingOneCaller_DoesNotCancelTheFixture()
    {
        await using var engine = new EngineSlice();
        using var caller = new CancellationTokenSource();
        var fixture = await ResolveAsync<CancellableFixture>(SharedType.Keyed, eager: false);
        fixture.Unwind.SetResult();
        var test = engine.CreateTest(fixture);
        var consumer = engine.Lifecycle.InitializeTestObjectsAsync(test.Context, caller.Token);
        await fixture.Started.WaitAsync(HangTimeout);

        caller.Cancel();

        await Assert.That(await CatchAsync(consumer)).IsAssignableTo<OperationCanceledException>();
        await Assert.That(fixture.Cancelled.IsCompleted).IsFalse();

        engine.Run.Cancel();
        await fixture.Cancelled.WaitAsync(HangTimeout);
    }

    [Test]
    public async Task TokenOverload_WinsOverTheOneWithoutParameters()
    {
        await using var engine = new EngineSlice();
        var fixture = await ResolveAsync<BothInitializers>(SharedType.Keyed, eager: false);

        await engine.InitializeAsync(engine.CreateTest(fixture)).WaitAsync(HangTimeout);

        await Assert.That(fixture.Calls).IsEquivalentTo(["token"]);
        await Assert.That(fixture.Token).IsEqualTo(engine.Run.Token);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Initialization_IsRecordedAndLogged(bool succeeds)
    {
        var messages = new ConcurrentQueue<string>();
        await using var engine = new EngineSlice(messages);
        var eager = await ResolveAsync<GatedFixture<Recorded>>(SharedType.Keyed, eager: true);
        var failure = succeeds ? null : new InvalidOperationException("the fixture did not start");
        var test = engine.CreateTest(eager);

        engine.Eager.Start([test]);
        await eager.Started.WaitAsync(HangTimeout);
        await Assert.That(engine.Session.FixtureInitializations).IsEmpty();

        if (failure is null)
        {
            eager.Gate.SetResult();
        }
        else
        {
            eager.Gate.SetException(failure);
        }

        await engine.Eager.WaitAsync().WaitAsync(HangTimeout);

        var initialization = engine.Session.FixtureInitializations.Single();
        await Assert.That(initialization.FixtureType).IsEqualTo(typeof(GatedFixture<Recorded>));
        await Assert.That(initialization.Shared).IsEqualTo(SharedType.Keyed);
        await Assert.That(initialization.IsEager).IsTrue();
        await Assert.That(initialization.Duration).IsGreaterThan(TimeSpan.Zero);
        await Assert.That(initialization.StartTime).IsNotDefault();
        await Assert.That(initialization.Exception).IsSameReferenceAs(failure);

        var outcome = succeeds ? "initialized in" : "failed to initialize after";
        var milliseconds = initialization.Duration.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture);
        await Assert.That(messages.Single()).IsEqualTo($"Fixture GatedFixture<Recorded> (Keyed) {outcome} {milliseconds} ms");
    }

    // Such a fixture caches its initialization itself.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task SharedAttemptFixture_IsRecordedOnce(bool succeeds)
    {
        await using var engine = new EngineSlice();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fixture = new GatedContextFixture(gate.Task) { BrowserFixture = null! };
        SharedFixtureRegistry.Register(fixture, SharedType.PerClass, eager: false);
        var tests = new[] { engine.CreateTest(), engine.CreateTest() };

        var consumers = tests.Select(test =>
            ((ITestAttemptInitializer) fixture).InitializeForTestAttemptAsync(test.Context, test, CancellationToken.None).AsTask()).ToArray();
        await Assert.That(engine.Session.FixtureInitializations).IsEmpty();
        var failure = succeeds ? null : new InvalidOperationException("the fixture did not start");
        if (failure is null)
        {
            gate.SetResult();
        }
        else
        {
            gate.SetException(failure);
        }

        foreach (var consumer in consumers)
        {
            await Assert.That(await CatchAsync(consumer)).IsSameReferenceAs(failure);
        }

        var initialization = engine.Session.FixtureInitializations.Single();
        await Assert.That(initialization.FixtureType).IsEqualTo(typeof(GatedContextFixture));
        await Assert.That(initialization.Shared).IsEqualTo(SharedType.PerClass);
        await Assert.That(initialization.IsEager).IsFalse();
        await Assert.That(initialization.Exception).IsSameReferenceAs(failure);
    }

    [Test]
    public async Task OnlySharedFixtures_AreRecorded()
    {
        await using var engine = new EngineSlice();
        var shared = await ResolveAsync<GatedFixture<Recorded>>(SharedType.Keyed, eager: false);
        var ownedByTest = await ResolveAsync<GatedFixture<Recorded>>(SharedType.None, eager: false);
        shared.Gate.SetResult();
        ownedByTest.Gate.SetResult();
        var test = engine.CreateTest(shared, ownedByTest);

        await engine.InitializeAsync(test).WaitAsync(HangTimeout);

        await Assert.That(ownedByTest.InitializeCount).IsEqualTo(1);
        var initialization = engine.Session.FixtureInitializations.Single();
        await Assert.That(initialization.IsEager).IsFalse();
        await Assert.That(initialization.Shared).IsEqualTo(SharedType.Keyed);
    }

    [Test]
    public async Task EveryClassDataSource_PassesOnEager()
    {
        SharedType[] shared = [SharedType.Keyed, SharedType.None, SharedType.Keyed, SharedType.Keyed, SharedType.Keyed];
        var keys = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid().ToString()).ToArray();
        IDataSourceAttribute[] sources =
        [
            new ClassDataSourceAttribute<Plain> { Shared = SharedType.Keyed, Key = keys[0], Eager = true },
            new ClassDataSourceAttribute(typeof(Plain), typeof(Plain)) { Shared = shared, Keys = keys, Eager = true },
            new ClassDataSourceAttribute<Plain, Plain> { Shared = shared, Keys = keys, Eager = true },
            new ClassDataSourceAttribute<Plain, Plain, Plain> { Shared = shared, Keys = keys, Eager = true },
            new ClassDataSourceAttribute<Plain, Plain, Plain, Plain> { Shared = shared, Keys = keys, Eager = true },
            new ClassDataSourceAttribute<Plain, Plain, Plain, Plain, Plain> { Shared = shared, Keys = keys, Eager = true },
        ];

        foreach (var source in sources)
        {
            var row = await GetRowAsync(source);
            await Assert.That(row.Select(x => SharedFixtureRegistry.IsEager(x!))).IsEquivalentTo(row.Select((_, i) => shared[i] != SharedType.None));
        }
    }

    // The analyzer rejects a struct as a type argument, which is copied for each test. This one is not.
    [Test]
    public async Task EagerStruct_IsSharedWhenItsTypeIsAnArgument()
    {
        var source = new ClassDataSourceAttribute(typeof(PlainStruct)) { Shared = [SharedType.PerClass], Eager = true };

        var fixture = (await GetRowAsync(source)).Single()!;

        await Assert.That(SharedFixtureRegistry.IsEager(fixture)).IsTrue();
        await Assert.That((await GetRowAsync(source)).Single()).IsSameReferenceAs(fixture);
    }

    private static async Task<T> ResolveAsync<T>(SharedType shared, bool eager, string? key = null)
    {
        // A key of its own keeps a fixture out of the other tests, which run at the same time.
        key ??= shared == SharedType.Keyed && typeof(T) != typeof(GatedFixture<EagerScopes>) ? Guid.NewGuid().ToString() : "key";
        var row = await GetRowAsync(new ClassDataSourceAttribute<T> { Shared = shared, Key = key, Eager = eager });
        return (T) row.Single()!;
    }

    private static async Task<object?[]> GetRowAsync(IDataSourceAttribute source)
    {
        var metadata = new DataGeneratorMetadata
        {
            TestBuilderContext = null!,
            MembersToGenerate = [],
            TestInformation = null,
            Type = DataGeneratorType.TestParameters,
            TestSessionId = nameof(SlowSharedFixtureTests),
            TestClassInstance = null,
            ClassInstanceArguments = null
        };

        await foreach (var factory in source.GetDataRowsAsync(metadata))
        {
            return (await factory())!;
        }

        throw new InvalidOperationException("The data source has no rows.");
    }

    private static async Task<Exception?> CatchAsync(Task task)
    {
        try
        {
            await task.WaitAsync(HangTimeout);
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    // Give each test that needs one a fixture type, and so shared instances, of its own.
    private sealed class EagerScopes;
    private sealed class LazyScopes;
    private sealed class Excluded;
    private sealed class Failing;
    private sealed class Uncancellable;
    private sealed class Recorded;
    private sealed class Plain;
    private struct PlainStruct;

    private sealed class GatedFixture<TMarker> : IAsyncInitializer, IDisposable
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _initializeCount;

        public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;

        public int InitializeCount => Volatile.Read(ref _initializeCount);

        public bool IsDisposed { get; private set; }

        public Task InitializeAsync()
        {
            Interlocked.Increment(ref _initializeCount);
            _started.TrySetResult();
            return Gate.Task;
        }

        public void Dispose() => IsDisposed = true;
    }

    private sealed class OuterFixture : IAsyncInitializer, IDisposable
    {
        public GatedFixture<OuterFixture> Inner { get; } = new();

        public bool? InnerWasReady { get; private set; }

        public bool IsDisposed { get; private set; }

        public Task InitializeAsync()
        {
            InnerWasReady = Inner.Gate.Task.IsCompletedSuccessfully && !Inner.IsDisposed && !IsDisposed;
            return Task.CompletedTask;
        }

        public void Dispose() => IsDisposed = true;
    }

    // Reaches Dependency first through Short, then again one level deeper through Long.Dependent.
    private sealed class DiamondFixture : IAsyncInitializer
    {
        public DiamondFixture()
        {
            Short = new ShortPath(new GatedFixture<DiamondFixture>());
            Long = new LongPath(new DependentFixture(Short.Dependency));
        }

        public ShortPath Short { get; }

        public LongPath Long { get; }

        public Task InitializeAsync() => Task.CompletedTask;
    }

    private sealed class ShortPath(GatedFixture<DiamondFixture> dependency) : IAsyncInitializer
    {
        public GatedFixture<DiamondFixture> Dependency { get; } = dependency;

        public Task InitializeAsync() => Task.CompletedTask;
    }

    private sealed class LongPath(DependentFixture dependent) : IAsyncInitializer
    {
        public DependentFixture Dependent { get; } = dependent;

        public Task InitializeAsync() => Task.CompletedTask;
    }

    private sealed class DependentFixture(GatedFixture<DiamondFixture> dependency) : IAsyncInitializer
    {
        public GatedFixture<DiamondFixture> Dependency { get; } = dependency;

        public bool? DependencyWasReady { get; private set; }

        public Task InitializeAsync()
        {
            DependencyWasReady = Dependency.Gate.Task.IsCompletedSuccessfully;
            return Task.CompletedTask;
        }
    }

    private class UndisposableFixture : ICancellableAsyncInitializer
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;

        public Task Cancelled => _cancelled.Task;

        public TaskCompletionSource Unwind { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task InitializeAsync(CancellationToken cancellationToken)
        {
            await using var registration = cancellationToken.Register(() => _cancelled.TrySetResult());
            _started.TrySetResult();
            await _cancelled.Task;
            await Unwind.Task;
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private class CancellableFixture : UndisposableFixture, IDisposable
    {
        public bool IsDisposed { get; private set; }

        public void Dispose() => IsDisposed = true;
    }

    private sealed class UndisposableUser : UndisposableFixture
    {
        public GatedFixture<UndisposableUser> Dependency { get; } = new();
    }

    private sealed class PlainParent : IDisposable
    {
        private readonly UndisposableFixture _inner = new();
        private int _reads;

        public int Reads => Volatile.Read(ref _reads);

        public UndisposableFixture Inner
        {
            get
            {
                Interlocked.Increment(ref _reads);
                return _inner;
            }
        }

        public bool IsDisposed { get; private set; }

        public void Dispose() => IsDisposed = true;
    }

    private sealed class HidingParent : IDisposable
    {
        private readonly UndisposableFixture _running = new();

        public bool Hide { get; set; }

        public UndisposableFixture? Inner => Hide ? null : _running;

        // A method, so that only Inner leads to the child.
        public UndisposableFixture Running() => _running;

        public bool IsDisposed { get; private set; }

        public void Dispose() => IsDisposed = true;
    }

    private sealed class CancellableContextFixture : ContextFixture, ICancellableAsyncInitializer
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;

        public TaskCompletionSource Unwind { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool IsDisposed { get; private set; }

        public override Task InitializeAsync() => throw new InvalidOperationException("The overload with a token should run.");

        public async Task InitializeAsync(CancellationToken cancellationToken)
        {
            _started.TrySetResult();
            await Unwind.Task;
        }

        public override ValueTask DisposeAsync()
        {
            IsDisposed = true;
            return default;
        }
    }

    private sealed class ServiceFixture : CancellableFixture
    {
        // Only a property that is injected leads to an object without an initializer.
        [ClassDataSource<Scope>]
        public Scope Service { get; set; } = new();
    }

    private sealed class PlainRoot
    {
        public UndisposableFixture Inner { get; } = new();
    }

    private sealed class CancellableOuterFixture : CancellableFixture
    {
        public GatedFixture<CancellableOuterFixture> Inner { get; } = new();
    }

    private sealed class ParentFixture : IAsyncInitializer, IDisposable
    {
        public CancellableFixture Inner { get; } = new();

        public bool IsDisposed { get; private set; }

        public Task InitializeAsync() => Task.CompletedTask;

        public void Dispose() => IsDisposed = true;
    }

    private sealed class Scope : IDisposable
    {
        public bool IsDisposed { get; private set; }

        public void Dispose() => IsDisposed = true;
    }

    private sealed class GatedContextFixture(Task gate) : ContextFixture
    {
        public override Task InitializeAsync() => gate;

        public override ValueTask DisposeAsync() => default;
    }

    private sealed class BothInitializers : IAsyncInitializer, ICancellableAsyncInitializer
    {
        public List<string> Calls { get; } = [];

        public CancellationToken Token { get; private set; }

        public Task InitializeAsync()
        {
            Calls.Add("no token");
            return Task.CompletedTask;
        }

        public Task InitializeAsync(CancellationToken cancellationToken)
        {
            Calls.Add("token");
            Token = cancellationToken;
            return Task.CompletedTask;
        }
    }

    private sealed class AttemptFixture : ITestAttemptInitializer
    {
        public int InitializeCount { get; private set; }

        public bool IsInitialized => InitializeCount > 0;

        public Task? CurrentInitialization => null;

        public Task InitializeAsync()
        {
            InitializeCount++;
            return Task.CompletedTask;
        }

        public ValueTask InitializeForTestAttemptAsync(TestContext context, AbstractExecutableTest? test, CancellationToken cancellationToken) => new(InitializeAsync());
    }

    /// <summary>
    /// The real fixture lifecycle, for tests that hold the given fixtures as arguments.
    /// </summary>
    private sealed class EngineSlice : IAsyncDisposable
    {
        private readonly ObjectTracker _tracker = new(new(), GlobalContext.Current.Disposer);
        private readonly List<AbstractExecutableTest> _tests = [];

        public EngineSlice(ConcurrentQueue<string>? messages = null)
        {
            var discovery = new TestDiscoveryContext(new BeforeTestDiscoveryContext { TestFilter = null }) { TestFilter = null };
            Session = new TestSessionContext(discovery)
            {
                Id = Guid.NewGuid().ToString(),
                TestFilter = null,
                RunCancellationToken = Run.Token,
                EngineLogger = messages is null ? null : ConstraintKeySchedulerTests.CreateRecordingLogger(message =>
                {
                    messages.Enqueue(message);
                    return Task.CompletedTask;
                })
            };

            var graphs = new ObjectGraphDiscoveryService();
            Lifecycle = new ObjectLifecycleService(new Lazy<PropertyInjector>(() => null!), graphs, _tracker, new MaxParallelismLimiter(() => 4));
            Eager = new EagerFixtureInitializer(Lifecycle, graphs, Session);
        }

        public CancellationTokenSource Run { get; } = new();

        public TestSessionContext Session { get; }

        public ObjectLifecycleService Lifecycle { get; }

        public EagerFixtureInitializer Eager { get; }

        public AbstractExecutableTest CreateTest(params object[] fixtures)
        {
            var test = TestRunnerTests.CreateTest(Guid.NewGuid().ToString(), session: Session);
            test.Context.InternalExecutableTest = test;
            test.Context.TestDetails = new TestDetails([])
            {
                TestId = test.TestId,
                TestName = test.TestId,
                ClassType = typeof(SlowSharedFixtureTests),
                ClassInstance = new object(),
                MethodName = test.TestId,
                MethodMetadata = test.Metadata.MethodMetadata,
                ReturnType = typeof(void),
                TestClassArguments = [],
                TestMethodArguments = fixtures,
                AttributesByType = new Dictionary<Type, IReadOnlyList<Attribute>>()
            };
            _tracker.TrackObjects(test.Context);
            _tests.Add(test);
            return test;
        }

        public Task InitializeAsync(AbstractExecutableTest test) => Lifecycle.InitializeTestObjectsAsync(test.Context, Run.Token);

        public async Task CleanupAsync(AbstractExecutableTest test)
        {
            _tests.Remove(test);
            await _tracker.UntrackObjects(test.Context);
            test.Context.RemoveFromRegistry();
        }

        public async ValueTask DisposeAsync()
        {
            await Run.CancelAsync();
            foreach (var test in _tests.ToArray())
            {
                await CleanupAsync(test).WaitAsync(HangTimeout);
            }

            Run.Dispose();
        }
    }
}

#endif
