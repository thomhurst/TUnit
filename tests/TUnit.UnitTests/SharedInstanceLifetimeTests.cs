using TUnit.Core;
using TUnit.Core.Discovery;
using TUnit.Core.Interfaces;
using TUnit.Core.Tracking;

namespace TUnit.UnitTests;

/// <summary>
/// A shared instance whose last holder has ended is disposed and evicted, so a later request
/// creates a new instance instead of receiving the disposed one. A running test that fetches a
/// shared instance through <see cref="SharedDataSources"/> holds it until the test ends (#7204).
/// </summary>
public class SharedInstanceLifetimeTests
{
    [Test]
    public async Task Disposed_Shared_Instance_Is_Not_Handed_Out_Again()
    {
        var key = NewKey();
        var (tracker, discoverer) = CreateTracker();
        var holder = CreateContext();

        var first = Fetch(key);
        discoverer.Discover = context => Add(context, first);
        tracker.TrackObjects(holder);

        await tracker.UntrackObjects(holder);
        await Assert.That(first.IsDisposed).IsTrue();

        var second = Fetch(key);
        await Assert.That(second).IsNotSameReferenceAs(first);
        await Assert.That(second.IsDisposed).IsFalse();
    }

    [Test]
    public async Task Running_Test_Holds_Instance_It_Fetches_Until_It_Ends()
    {
        var key = NewKey();
        var (tracker, discoverer) = CreateTracker();
        var holder = CreateContext();
        var running = CreateContext();

        var instance = Fetch(key);
        discoverer.Discover = context => Add(context, instance);
        tracker.TrackObjects(holder);

        running.StartHoldingSharedReferences();
        using (running.MakeCurrent())
        {
            await Assert.That(SharedDataSources.GetOrCreate<SharedDisposable>(SharedType.Keyed, key: key)).IsSameReferenceAs(instance);
        }

        await tracker.UntrackObjects(holder);
        await Assert.That(instance.IsDisposed).IsFalse();

        running.StopHoldingSharedReferences();
        await tracker.UntrackObjects(running);
        await Assert.That(instance.IsDisposed).IsTrue();
    }

    [Test]
    public async Task Running_Test_Gets_A_New_Instance_After_The_Last_Holder_Disposed_It()
    {
        var key = NewKey();
        var (tracker, discoverer) = CreateTracker();
        var holder = CreateContext();
        var running = CreateContext();

        var disposed = Fetch(key);
        discoverer.Discover = context => Add(context, disposed);
        tracker.TrackObjects(holder);
        await tracker.UntrackObjects(holder);

        running.StartHoldingSharedReferences();
        SharedDisposable fetched;
        using (running.MakeCurrent())
        {
            fetched = SharedDataSources.GetOrCreate<SharedDisposable>(SharedType.Keyed, key: key);
        }

        await Assert.That(fetched).IsNotSameReferenceAs(disposed);
        await Assert.That(fetched.IsDisposed).IsFalse();

        running.StopHoldingSharedReferences();
        await tracker.UntrackObjects(running);
        await Assert.That(fetched.IsDisposed).IsTrue();
    }

    [Test]
    public async Task Fetching_An_Instance_The_Test_Already_Holds_Does_Not_Count_It_Twice()
    {
        var key = NewKey();
        var (tracker, discoverer) = CreateTracker();
        var running = CreateContext();

        var instance = Fetch(key);
        discoverer.Discover = context => Add(context, instance);
        tracker.TrackObjects(running);

        running.StartHoldingSharedReferences();
        using (running.MakeCurrent())
        {
            SharedDataSources.GetOrCreate<SharedDisposable>(SharedType.Keyed, key: key);
            SharedDataSources.GetOrCreate<SharedDisposable>(SharedType.Keyed, key: key);
        }

        running.StopHoldingSharedReferences();
        await tracker.UntrackObjects(running);
        await Assert.That(instance.IsDisposed).IsTrue();
    }

    [Test]
    public async Task Fetching_Outside_The_Running_Window_Does_Not_Hold()
    {
        var key = NewKey();
        var registering = CreateContext();
        var ended = CreateContext();
        ended.StartHoldingSharedReferences();
        ended.StopHoldingSharedReferences();

        using (registering.MakeCurrent())
        {
            SharedDataSources.GetOrCreate<SharedDisposable>(SharedType.Keyed, key: key);
        }

        using (ended.MakeCurrent())
        {
            SharedDataSources.GetOrCreate<SharedDisposable>(SharedType.Keyed, key: key);
        }

        await Assert.That(registering.TrackedObjectsIfCreated?.Count ?? 0).IsEqualTo(0);
        await Assert.That(registering.HeldSharedInstancesIfCreated?.Count ?? 0).IsEqualTo(0);
        await Assert.That(ended.TrackedObjectsIfCreated?.Count ?? 0).IsEqualTo(0);
        await Assert.That(ended.HeldSharedInstancesIfCreated?.Count ?? 0).IsEqualTo(0);
    }

    [Test]
    public async Task Held_Instances_Are_Kept_Out_Of_The_Tracked_Objects()
    {
        // The engine initializes everything in TrackedObjects, and an initializer can fetch another
        // shared instance while that walk runs. Held instances must not be initialized or change
        // the set the walk reads.
        var key = NewKey();
        var (tracker, _) = CreateTracker();
        var running = CreateContext();

        running.StartHoldingSharedReferences();
        SharedDisposable instance;
        using (running.MakeCurrent())
        {
            instance = SharedDataSources.GetOrCreate<SharedDisposable>(SharedType.Keyed, key: key);
        }

        await Assert.That(running.TrackedObjectsIfCreated?.Count ?? 0).IsEqualTo(0);
        await Assert.That(running.HeldSharedInstances).Contains(instance);

        running.StopHoldingSharedReferences();
        await tracker.UntrackObjects(running);
        await Assert.That(instance.IsDisposed).IsTrue();
    }

    [Test]
    public async Task Instance_Cached_Under_Several_Keys_Is_Evicted_From_All_Of_Them()
    {
        var firstKey = NewKey();
        var secondKey = NewKey();
        var (tracker, discoverer) = CreateTracker();
        var holder = CreateContext();
        var running = CreateContext();

        var shared = new SharedDisposable();
        using (CreateContext().MakeCurrent())
        {
            SharedDataSources.GetOrCreate(SharedType.Keyed, (Type?) null, firstKey, () => shared);
            SharedDataSources.GetOrCreate(SharedType.Keyed, (Type?) null, secondKey, () => shared);
        }

        discoverer.Discover = context => Add(context, shared);
        tracker.TrackObjects(holder);
        await tracker.UntrackObjects(holder);
        await Assert.That(shared.IsDisposed).IsTrue();

        running.StartHoldingSharedReferences();
        var fetched = await Task.Run(() =>
        {
            using (running.MakeCurrent())
            {
                return (
                    First: SharedDataSources.GetOrCreate(SharedType.Keyed, (Type?) null, firstKey, () => new SharedDisposable()),
                    Second: SharedDataSources.GetOrCreate(SharedType.Keyed, (Type?) null, secondKey, () => new SharedDisposable()));
            }
        }).WaitAsync(TimeSpan.FromSeconds(30));

        await Assert.That(fetched.First).IsNotSameReferenceAs(shared);
        await Assert.That(fetched.First.IsDisposed).IsFalse();
        await Assert.That(fetched.Second).IsNotSameReferenceAs(shared);
        await Assert.That(fetched.Second.IsDisposed).IsFalse();

        running.StopHoldingSharedReferences();
        await tracker.UntrackObjects(running);
    }

    [Test]
    public async Task Instance_Held_Again_After_Its_Count_Reached_Zero_Is_Disposed_Once()
    {
        // The last holder's count reaches zero; before it retires the instance, a running test
        // holds the instance, ends, and retires and disposes it. The first holder must not then
        // dispose it a second time.
        var key = NewKey();
        var (tracker, discoverer) = CreateTracker();
        var holder = CreateContext();
        var running = CreateContext();

        var instance = Fetch(key);
        discoverer.Discover = context => Add(context, instance);
        tracker.TrackObjects(holder);

        // Raised synchronously when the count reaches zero, before the holder retires the instance.
        ObjectTracker.OnDisposed(instance, () =>
        {
            running.StartHoldingSharedReferences();
            using (running.MakeCurrent())
            {
                SharedDataSources.GetOrCreate<SharedDisposable>(SharedType.Keyed, key: key);
            }

            running.StopHoldingSharedReferences();
            var untracking = tracker.UntrackObjects(running);
            if (!untracking.IsCompleted)
            {
                throw new InvalidOperationException("Expected synchronous disposal.");
            }
        });

        await tracker.UntrackObjects(holder);

        await Assert.That(instance.DisposeCount).IsEqualTo(1);
    }

    [Test]
    public async Task Concurrent_Fetches_In_One_Test_Hold_The_Instance_Once()
    {
        var key = NewKey();
        var (tracker, _) = CreateTracker();
        var running = CreateContext();

        running.StartHoldingSharedReferences();
        var fetched = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(() =>
        {
            using (running.MakeCurrent())
            {
                return SharedDataSources.GetOrCreate<SharedDisposable>(SharedType.Keyed, key: key);
            }
        })));

        var instance = fetched[0];
        await Assert.That(fetched.All(x => ReferenceEquals(x, instance))).IsTrue();

        running.StopHoldingSharedReferences();
        await tracker.UntrackObjects(running);
        await Assert.That(instance.IsDisposed).IsTrue();
    }

    [Test]
    public async Task Test_Registered_While_The_Last_Holder_Ends_Keeps_The_Instance()
    {
        // #7263: a test built and registered while other tests run receives a cached instance, and
        // the instance's last holder ends before registration counts it.
        var key = NewKey();
        var (tracker, discoverer) = CreateTracker();
        var holder = CreateContext();
        var registering = CreateContext();

        var instance = Fetch(key);
        discoverer.Discover = context => Add(context, instance);
        tracker.TrackObjects(holder);

        await using (var holds = tracker.BeginRegistrationScope())
        {
            await Assert.That(Fetch(key)).IsSameReferenceAs(instance);

            await tracker.UntrackObjects(holder);
            await Assert.That(instance.IsDisposed).IsFalse();

            tracker.TrackObjects(registering);
        }

        await Assert.That(instance.IsDisposed).IsFalse();

        await tracker.UntrackObjects(registering);
        await Assert.That(instance.DisposeCount).IsEqualTo(1);
    }

    [Test]
    public async Task Test_Registered_Between_The_Count_Reaching_Zero_And_Retirement_Keeps_The_Instance()
    {
        // The registering test fetches the instance after the last holder's count reaches zero but
        // before that holder retires it. The hold must stop the retirement.
        var key = NewKey();
        var (tracker, discoverer) = CreateTracker();
        var holder = CreateContext();
        var registering = CreateContext();

        var instance = Fetch(key);
        discoverer.Discover = context => Add(context, instance);
        tracker.TrackObjects(holder);

        await using (var holds = tracker.BeginRegistrationScope())
        {
            SharedDisposable? fetched = null;

            // Raised synchronously when the count reaches zero, before the holder retires the instance.
            ObjectTracker.OnDisposed(instance, () => fetched = Fetch(key));

            await tracker.UntrackObjects(holder);

            await Assert.That(fetched).IsSameReferenceAs(instance);
            await Assert.That(instance.IsDisposed).IsFalse();

            tracker.TrackObjects(registering);
        }

        await Assert.That(instance.IsDisposed).IsFalse();
        await Assert.That(Fetch(key)).IsSameReferenceAs(instance);

        await tracker.UntrackObjects(registering);
        await Assert.That(instance.DisposeCount).IsEqualTo(1);
    }

    [Test]
    public async Task Registration_Fetching_A_Retired_Instance_Gets_A_New_One()
    {
        var key = NewKey();
        var (tracker, discoverer) = CreateTracker();
        var holder = CreateContext();

        var disposed = Fetch(key);
        discoverer.Discover = context => Add(context, disposed);
        tracker.TrackObjects(holder);
        await tracker.UntrackObjects(holder);

        SharedDisposable fetched;
        await using (var holds = tracker.BeginRegistrationScope())
        {
            fetched = Fetch(key);
        }

        await Assert.That(fetched).IsNotSameReferenceAs(disposed);

        // No registered test kept it, so releasing the hold disposed it.
        await Assert.That(fetched.DisposeCount).IsEqualTo(1);
    }

    [Test]
    public async Task Registration_Hold_Is_Refused_For_An_Instance_Retired_After_It_Was_Fetched()
    {
        // GetOrCreate fetches and then holds. When the instance is retired in between, the hold must be
        // refused, which makes GetOrCreate fetch again; the cache then creates a new instance.
        var key = NewKey();
        var (tracker, discoverer) = CreateTracker();
        var holder = CreateContext();

        var retired = Fetch(key);
        discoverer.Discover = context => Add(context, retired);
        tracker.TrackObjects(holder);

        SharedDisposable refetched;
        await using (var holds = tracker.BeginRegistrationScope())
        {
            await tracker.UntrackObjects(holder);
            await Assert.That(retired.IsDisposed).IsTrue();

            await Assert.That(ObjectTracker.TryHoldForRegistration(retired)).IsFalse();
            await Assert.That(holds.Instances.Count).IsEqualTo(0);

            refetched = Fetch(key);
            await Assert.That(refetched).IsNotSameReferenceAs(retired);
            await Assert.That(holds.Instances.Contains(refetched)).IsTrue();
            await Assert.That(refetched.IsDisposed).IsFalse();
        }

        await Assert.That(refetched.DisposeCount).IsEqualTo(1);
    }

    [Test]
    public async Task Fetches_After_Holds_Are_Released_Are_Not_Held()
    {
        var key = NewKey();
        var (tracker, _) = CreateTracker();

        var holds = tracker.BeginRegistrationScope();
        await holds.DisposeAsync();

        var instance = Fetch(key);

        // Invoked immediately only for an object that is not tracked.
        var untracked = false;
        ObjectTracker.OnDisposed(instance, () => untracked = true);

        await Assert.That(holds.Instances.Count).IsEqualTo(0);
        await Assert.That(untracked).IsTrue();
        await Assert.That(instance.IsDisposed).IsFalse();
    }

    [Test]
    public async Task Registration_Scope_Releases_Unregistered_Instance_When_Building_Throws()
    {
        var key = NewKey();
        var (tracker, _) = CreateTracker();
        SharedDisposable? fetched = null;
        var expected = new InvalidOperationException("Registration failed");

        try
        {
            await using var scope = tracker.BeginRegistrationScope().ConfigureAwait(false);
            fetched = Fetch(key);
            throw expected;
        }
        catch (InvalidOperationException exception) when (ReferenceEquals(exception, expected))
        {
        }

        await Assert.That(fetched!.DisposeCount).IsEqualTo(1);
    }

    private static string NewKey() => $"{nameof(SharedInstanceLifetimeTests)}-{Guid.NewGuid():N}";

    // Fetched by a test that is not running yet, as a data source does at registration.
    private static SharedDisposable Fetch(string key)
    {
        using (CreateContext().MakeCurrent())
        {
            return SharedDataSources.GetOrCreate<SharedDisposable>(SharedType.Keyed, key: key);
        }
    }

    private static (ObjectTracker Tracker, FakeDiscoverer Discoverer) CreateTracker()
    {
        var discoverer = new FakeDiscoverer();
        return (new ObjectTracker(new TrackableObjectGraphProvider(discoverer), GlobalContext.Current.Disposer), discoverer);
    }

    private static SortedList<int, HashSet<object>> Add(TestContext context, object obj)
    {
        var tracked = context.TrackedObjects;
        if (!tracked.TryGetValue(0, out var bucket))
        {
            bucket = new HashSet<object>(TUnit.Core.Helpers.ReferenceEqualityComparer<object>.Instance);
            tracked[0] = bucket;
        }

        bucket.Add(obj);
        return tracked;
    }

    private static TestContext CreateContext()
    {
        var currentContext = TestContext.Current!;
        return new TestContext(nameof(SharedInstanceLifetimeTests), currentContext.ServiceProvider, currentContext.ClassContext,
            new TestBuilderContext { TestMetadata = currentContext.TestDetails.MethodMetadata }, CancellationToken.None);
    }

    public sealed class SharedDisposable : IDisposable
    {
        private int _disposeCount;

        public int DisposeCount => Volatile.Read(ref _disposeCount);

        public bool IsDisposed => DisposeCount > 0;

        public void Dispose() => Interlocked.Increment(ref _disposeCount);
    }

    private sealed class FakeDiscoverer : IObjectGraphDiscoverer
    {
        public Func<TestContext, SortedList<int, HashSet<object>>> Discover { get; set; } = context => context.TrackedObjects;

        public SortedList<int, HashSet<object>> DiscoverAndTrackObjects(TestContext testContext, CancellationToken cancellationToken = default)
            => Discover(testContext);

        public Func<TestContext, SortedList<int, HashSet<object>>> TrackRoots { get; set; } = context => context.TrackedObjects;

        public SortedList<int, HashSet<object>> TrackRootObjects(TestContext testContext)
            => TrackRoots(testContext);

        public ObjectGraph DiscoverObjectGraph(TestContext testContext, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public ObjectGraph DiscoverNestedObjectGraph(object rootObject, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }
}
