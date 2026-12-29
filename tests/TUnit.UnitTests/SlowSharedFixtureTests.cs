#if NET

using System.Collections.Concurrent;
using System.Globalization;
using TUnit.Core;
using TUnit.Core.Enums;
using TUnit.Core.Interfaces;
using TUnit.Core.Tracking;
using TUnit.Engine.Scheduling;
using TUnit.Engine.Services;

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

    private sealed class CancellableFixture : ICancellableAsyncInitializer, IDisposable
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;

        public Task Cancelled => _cancelled.Task;

        public TaskCompletionSource Unwind { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool IsDisposed { get; private set; }

        public async Task InitializeAsync(CancellationToken cancellationToken)
        {
            await using var registration = cancellationToken.Register(() => _cancelled.TrySetResult());
            _started.TrySetResult();
            await _cancelled.Task;
            await Unwind.Task;
            cancellationToken.ThrowIfCancellationRequested();
        }

        public void Dispose() => IsDisposed = true;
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

        public Task InitializeAsync()
        {
            InitializeCount++;
            return Task.CompletedTask;
        }

        public ValueTask InitializeForTestAttemptAsync(TestContext context, CancellationToken cancellationToken) => new(InitializeAsync());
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
