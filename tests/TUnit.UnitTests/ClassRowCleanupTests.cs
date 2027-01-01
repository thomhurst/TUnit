using TUnit.Core;
using TUnit.Core.Interfaces;
using TUnit.Engine.Building;
using TUnit.Engine.Building.Interfaces;

namespace TUnit.UnitTests;

public class ClassRowCleanupTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task EmptyRefetchedConstructorStateDoesNotCaptureRejectedMethodState(bool removesInheritedKey)
    {
        var data = new object?[] { new object() };
        var row = new TestBuilder.UnclaimedClassRow(data, null, CreateContext());
        var first = CreateContext();
        await row.TakeOrFetchAsync(() => throw new InvalidOperationException("Must reuse first row"), first);
        row.ClaimCleanupTo(first);

        var rejected = CreateContext();
        if (removesInheritedKey)
            rejected.StateBag["removed-by-constructor"] = new object();
        await row.TakeOrFetchAsync(() =>
        {
            // Materialize an empty bag, including the case where the constructor removes its last key.
            rejected.StateBag.TryRemove("removed-by-constructor", out _);
            return Task.FromResult<object?[]?>(data);
        }, rejected);
        rejected.StateBag["method-row"] = new object();
        row.Return(data, null, rejected);

        var compatible = CreateContext();
        var methodValue = new object();
        compatible.StateBag["method-row"] = methodValue;
        compatible.StateBag["removed-by-constructor"] = new object();
        await row.TakeOrFetchAsync(() => throw new InvalidOperationException("Must reuse rejected constructor"), compatible);
        await Assert.That(compatible.StateBag["method-row"]).IsSameReferenceAs(methodValue);
        await Assert.That(compatible.StateBag.ContainsKey("removed-by-constructor")).IsEqualTo(!removesInheritedKey);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task RefetchedRejectedConstructorReplaysOnlyItsOwnStateChanges(bool initialState)
    {
        var enumeration = CreateContext();
        if (initialState)
            enumeration.StateBag["method-row"] = new object();
        var original = enumeration with { };
        enumeration.CopyStateBagTo(original);
        var data = new object?[] { new object() };
        var row = new TestBuilder.UnclaimedClassRow(data, null, original, enumeration);
        var first = CreateContext();
        await row.TakeOrFetchAsync(() => throw new InvalidOperationException("Must reuse first row"), first);
        row.ClaimCleanupTo(first);

        var rejected = CreateContext();
        rejected.StateBag["method-row"] = new object();
        rejected.StateBag["removed-by-constructor"] = new object();
        rejected.StateBag["changed-by-constructor"] = new object();
        var constructorValue = new object();
        await row.TakeOrFetchAsync(() =>
        {
            rejected.StateBag["added-by-constructor"] = constructorValue;
            rejected.StateBag["changed-by-constructor"] = constructorValue;
            rejected.StateBag.TryRemove("removed-by-constructor", out _);
            return Task.FromResult<object?[]?>(data);
        }, rejected);
        row.Return(data, null, rejected);

        var compatible = CreateContext();
        var methodValue = new object();
        compatible.StateBag["method-row"] = methodValue;
        compatible.StateBag["removed-by-constructor"] = new object();
        compatible.StateBag["changed-by-constructor"] = new object();
        await row.TakeOrFetchAsync(() => throw new InvalidOperationException("Must reuse rejected constructor"), compatible);
        await Assert.That(compatible.StateBag["method-row"]).IsSameReferenceAs(methodValue);
        await Assert.That(compatible.StateBag["added-by-constructor"]).IsSameReferenceAs(constructorValue);
        await Assert.That(compatible.StateBag["changed-by-constructor"]).IsSameReferenceAs(constructorValue);
        await Assert.That(compatible.StateBag.ContainsKey("removed-by-constructor")).IsFalse();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task RejectedMethodRowsRetainCleanupWithoutLifecycleSubscriptions(bool failedRow)
    {
        var original = CreateContext();
        var constructorDisposals = 0;
        var rejectedDisposals = 0;
        var scopeDisposals = 0;
        var constructorInitializations = 0;
        var constructorStarts = 0;
        var rejectedInitializations = 0;
        var rejectedLifecycleCalls = 0;
        original.RegisterForInitialization(new DiscoveryInitializer(() => constructorInitializations++));
        original.Events.OnTestStart += (_, _) => { constructorStarts++; return default; };
        original.Events.OnDispose += (_, _) => { constructorDisposals++; return default; };
        var data = new object?[] { new object() };
        var row = new TestBuilder.UnclaimedClassRow(data, null, original);
        // Two rejected method factories share the saved constructor, but register distinct cleanup.
        for (var i = 0; i < 2; i++)
        {
            var rejected = CreateContext();
            await row.TakeOrFetchAsync(() => throw new InvalidOperationException("Must reuse constructor"), rejected);
            var resource = new object();
            rejected.StateBag["rejected-resource"] = resource;
            rejected.Events.OnDispose += async (_, context) =>
            {
                await Assert.That(context.StateBag.Items["rejected-resource"]).IsSameReferenceAs(resource);
                rejectedDisposals++;
            };
            rejected.RegisterForInitialization(new DiscoveryInitializer(() => rejectedInitializations++));
            ValueTask RejectedLifecycle(object sender, TestContext context)
            {
                rejectedLifecycleCalls++;
                return default;
            }
            rejected.Events.OnTestRegistered += RejectedLifecycle;
            rejected.Events.OnTestStart += RejectedLifecycle;
            rejected.Events.OnTestEnd += RejectedLifecycle;
            rejected.Events.OnTestSkipped += RejectedLifecycle;
            rejected.Events.OnTestRetry += (_, _) => { rejectedLifecycleCalls++; return default; };
            (rejected.Events.DataRowScopes ??= new()).Register(new CallbackScope(() => { scopeDisposals++; return default; }));
            row.Return(data, null, rejected);
        }
        var owner = CreateContext();
        var ownerResource = new object();
        owner.StateBag["rejected-resource"] = ownerResource;
        if (failedRow)
            row.TransferCleanupTo(owner);
        else
            await row.TakeOrFetchAsync(() => throw new InvalidOperationException("Must reuse constructor"), owner);
        row.ClaimCleanupTo(owner);
        // Neither returning a rejected row nor taking the next one may release its class resource early.
        await Assert.That(constructorDisposals).IsEqualTo(0);
        await Assert.That(rejectedDisposals).IsEqualTo(0);
        var current = TestContext.Current!;
        var executableContext = new TestContext("Cleanup owner", current.ServiceProvider, current.ClassContext,
            owner, CancellationToken.None);
        executableContext.Metadata.TestDetails = current.TestDetails;
        try
        {
            foreach (var lifecycleEvent in new[]
                     {
                         owner.Events.OnInitialize, owner.Events.OnTestRegistered, owner.Events.OnTestStart,
                         owner.Events.OnTestEnd, owner.Events.OnTestSkipped
                     })
            {
                if (lifecycleEvent is { } handlers)
                    foreach (var handler in handlers.InvocationList)
                        await handler.InvokeAsync(executableContext, executableContext);
            }
            if (owner.Events.OnTestRetry is { } retries)
                foreach (var handler in retries.InvocationList)
                    await handler.InvokeAsync(executableContext, (executableContext, 1));
            await Assert.That(constructorInitializations).IsEqualTo(1);
            await Assert.That(constructorStarts).IsEqualTo(1);
            await Assert.That(rejectedInitializations).IsEqualTo(0);
            await Assert.That(rejectedLifecycleCalls).IsEqualTo(0);
            foreach (var handler in owner.Events.OnDispose!.InvocationList)
                await handler.InvokeAsync(executableContext, executableContext);
            await DisposeRow(owner);
            await Assert.That(executableContext.StateBag.Items["rejected-resource"]).IsSameReferenceAs(ownerResource);
        }
        finally
        {
            executableContext.RemoveFromRegistry();
            executableContext.Dispose();
        }
        await Assert.That(constructorDisposals).IsEqualTo(1);
        await Assert.That(rejectedDisposals).IsEqualTo(2);
        await Assert.That(scopeDisposals).IsEqualTo(2);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ConstructorReplayPreservesMutableReferencesAndLaterEnumerationWrites(bool refetch)
    {
        var enumeration = CreateContext();
        var mutated = new List<int>();
        var replaced = new List<int>();
        enumeration.StateBag["mutable"] = mutated;
        enumeration.StateBag["replace"] = replaced;
        enumeration.StateBag["remove"] = new List<int>();
        var original = enumeration.CreateChild(null);
        var constructorValue = new List<int> { 2 };
        var data = new object?[] { new object() };
        void RunConstructor(TestBuilderContext context)
        {
            ((List<int>)context.StateBag["mutable"]!).Add(1);
            context.StateBag["replace"] = constructorValue;
            context.StateBag.TryRemove("remove", out _);
        }
        if (!refetch)
            RunConstructor(original);
        var row = new TestBuilder.UnclaimedClassRow(data, null, original, enumeration);
        if (refetch)
        {
            var first = CreateContext();
            await row.TakeOrFetchAsync(() => throw new InvalidOperationException("Must reuse first row"), first);
            row.ClaimCleanupTo(first);
            var fetched = enumeration.CreateChild(null);
            await row.TakeOrFetchAsync(() =>
            {
                RunConstructor(fetched);
                return Task.FromResult<object?[]?>(data);
            }, fetched);
            row.Return(data, null, fetched);
            // A saved replay must not read a factory's dictionary again after capture.
            fetched.StateBag["replace"] = new object();
        }

        for (var repeat = 0; repeat < 3; repeat++)
        {
            var target = enumeration.CreateChild(null);
            var methodValue = new object();
            if (repeat == 1)
                target.StateBag["mutable"] = methodValue;
            else if (repeat == 2)
                target.StateBag.TryRemove("mutable", out _);
            target.StateBag["replace"] = methodValue;
            target.StateBag["remove"] = methodValue;
            await row.TakeOrFetchAsync(() => throw new InvalidOperationException("Must reuse rejected row"), target);
            await Assert.That(target.StateBag["replace"]).IsSameReferenceAs(constructorValue);
            await Assert.That(target.StateBag.ContainsKey("remove")).IsFalse();
            await Assert.That(target.StateBag.ContainsKey("mutable")).IsEqualTo(repeat != 2);
            if (repeat != 2)
                await Assert.That(target.StateBag["mutable"]).IsSameReferenceAs(repeat == 0 ? mutated : methodValue);
            row.Return(data, null, target);
        }
        await Assert.That(mutated.Count).IsEqualTo(1);
        await Assert.That(replaced.Count).IsEqualTo(0);
    }

    [Test]
    public async Task RowLifetimeRestoresAccessorAfterCleanupFailure()
    {
        var source = CreateContext();
        var factory = source.CreateChild(null);
        var accessor = new TestBuilderContextAccessor(factory);
        factory.Events.OnDispose += (_, _) => throw new InvalidOperationException("Cleanup failure");
        var row = new TestBuilder.UnclaimedClassRow([], null, factory);
        var failures = 0;
        using (var lifetime = new TestBuilder.RowContextLifetime(accessor, source, row))
        {
            var cleanupErrors = await lifetime.ReleaseAsync(CreateCleanupContext);
            failures = cleanupErrors!.Count;
        }
        await Assert.That(failures).IsEqualTo(1);
        await Assert.That(accessor.Current).IsSameReferenceAs(source);
        await Assert.That(TestBuilderContext.Current).IsSameReferenceAs(source);
    }

    [Test]
    public async Task RowLifetimeTransfersFailureCleanupBeforeRestoringAccessorOnException()
    {
        var source = CreateContext();
        var factory = source.CreateChild(null);
        var accessor = new TestBuilderContextAccessor(factory);
        var callbacks = 0;
        factory.Events.OnDispose += (_, _) => { callbacks++; return default; };
        var row = new TestBuilder.UnclaimedClassRow([], null, factory, factory.CreateChild(null));
        var failed = CreateContext();
        try
        {
            using var lifetime = new TestBuilder.RowContextLifetime(accessor, source, row);
            accessor.Current = factory.CreateChild(null);
            lifetime.TransferCleanupToCurrent();
            failed = lifetime.ClaimFailureContext();
            throw new InvalidOperationException("Temporary instance disposal failure");
        }
        catch (InvalidOperationException)
        {
            await Assert.That(accessor.Current).IsSameReferenceAs(source);
            await Assert.That(TestBuilderContext.Current).IsSameReferenceAs(source);
        }
        using var context = CreateCleanupContext(failed);
        context.RemoveFromRegistry();
        foreach (var callback in failed.Events.OnDispose!.InvocationList)
            await callback.InvokeAsync(context, context);
        await Assert.That(callbacks).IsEqualTo(1);
        await Assert.That(await row.ReleaseAsync(CreateCleanupContext)).IsNull();
    }

    [Test]
    [NotInParallel]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ManyRejectedRowsCreateOnlyOneCleanupContextPerOwner(bool claimed)
    {
        const int rejectedRows = 64;
        var original = CreateContext();
        var classCalls = 0;
        original.Events.OnDispose += (_, _) => { classCalls++; return default; };
        var data = new object?[] { new object() };
        var row = new TestBuilder.UnclaimedClassRow(data, null, original);
        var calls = new int[rejectedRows];
        for (var i = 0; i < rejectedRows; i++)
        {
            var index = i;
            var rejected = CreateContext();
            await row.TakeOrFetchAsync(() => throw new InvalidOperationException("Must reuse constructor"), rejected);
            rejected.StateBag["row"] = i;
            rejected.Events.OnDispose += async (_, context) =>
            {
                await Assert.That(context.StateBag.Items["row"]).IsEqualTo(index);
                calls[index]++;
            };
            row.Return(data, null, rejected);
        }
        var owner = CreateContext();
        using var start = CreateCleanupContext(owner);
        var startId = start.IsolationUniqueId;
        start.RemoveFromRegistry();
        if (claimed)
        {
            await row.TakeOrFetchAsync(() => throw new InvalidOperationException("Must reuse constructor"), owner);
            row.ClaimCleanupTo(owner);
            foreach (var callback in owner.Events.OnDispose!.InvocationList)
                await callback.InvokeAsync(start, start);
        }
        else
            await row.ReleaseAsync(CreateCleanupContext);
        using var end = CreateCleanupContext(owner);
        end.RemoveFromRegistry();
        // The exclusive test sees every temporary allocation through the monotonic context ID.
        // Nested re-wrapping would create N(N+1)/2 contexts while still invoking each callback once.
        await Assert.That(end.IsolationUniqueId - startId).IsEqualTo(rejectedRows + (claimed ? 1 : 2));
        await Assert.That(classCalls).IsEqualTo(1);
        await Assert.That(calls.All(count => count == 1)).IsTrue();
        await Assert.That(await row.ReleaseAsync(CreateCleanupContext)).IsNull();
    }

    [Test]
    public async Task InstanceConstructorSubscriptionsReachExecutableRow()
    {
        var current = TestContext.Current!;
        var builder = (ITestBuilder)current.ServiceProvider.GetService(typeof(ITestBuilder))!;
        var metadata = new TestMetadata<ClassRowCleanupTests>
        {
            TestClassType = typeof(ClassRowCleanupTests),
            TestMethodName = nameof(InstanceConstructorSubscriptionsReachExecutableRow),
            TestName = "Lazy constructor event sharing regression",
            FilePath = "Unknown",
            LineNumber = 0,
            AttributeFactory = () => [new ClassConstructorAttribute<LateEventConstructor>()],
            MethodMetadata = current.TestDetails.MethodMetadata,
            DataSources = [],
            ClassDataSources = [],
            PropertyDataSources = [],
            InstanceFactory = (_, _) => new ClassRowCleanupTests(),
            InvokeTypedTest = (_, _, _) => ValueTask.CompletedTask
        };
        var tests = new List<AbstractExecutableTest>();
        try
        {
            tests.AddRange(await builder.BuildTestsFromMetadataAsync(metadata, new TestBuildingContext(false, null)));
            await Assert.That(tests.Count).IsEqualTo(1);
            var executable = tests[0];
            await executable.CreateInstanceAsync();
            await Assert.That(executable.Context.InternalEventsIfCreated?.OnDispose).IsNotNull();
            foreach (var invocation in executable.Context.InternalEvents.OnDispose!.InvocationList)
                await invocation.InvokeAsync(this, executable.Context);
            await Assert.That(executable.Context.StateBag.Items["constructor-disposals"]).IsEqualTo(1);
        }
        finally
        {
            foreach (var test in tests)
            {
                test.Context.RemoveFromRegistry();
                test.Context.Dispose();
            }
        }
    }

    public sealed class LateEventConstructor : TUnit.Core.Interfaces.IClassConstructor
    {
        public Task<object> Create(
            [System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicConstructors)] Type type,
            ClassConstructorMetadata metadata)
        {
            metadata.TestBuilderContext.Events.OnDispose += (_, context) =>
            {
                context.StateBag.Items["constructor-disposals"] = 1;
                return default;
            };
            return Task.FromResult<object>(new ClassRowCleanupTests());
        }
    }

    [Test]
    public async Task ClaimedRowDoesNotTransferCleanupToLaterSkippedTest()
    {
        var original = CreateContext();
        var disposals = 0;
        (original.Events.DataRowScopes ??= new()).Register(new CallbackScope(() =>
        {
            disposals++;
            return default;
        }));
        var row = new TestBuilder.UnclaimedClassRow([new object()], null, original);
        var runnable = CreateContext();
        await row.TakeOrFetchAsync(() => throw new InvalidOperationException("Must use saved row"), runnable);
        row.ClaimCleanupTo(runnable);

        var skipped = CreateContext();
        row.TransferCleanupTo(skipped);
        await DisposeRow(skipped);
        await Assert.That(disposals).IsEqualTo(0);
        await DisposeRow(runnable);
        await Assert.That(disposals).IsEqualTo(1);
    }

    [Test]
    public async Task UnclaimedRowTransfersCleanupToSkippedTest()
    {
        var original = CreateContext();
        var disposals = 0;
        (original.Events.DataRowScopes ??= new()).Register(new CallbackScope(() =>
        {
            disposals++;
            return default;
        }));
        var row = new TestBuilder.UnclaimedClassRow([new object()], null, original);
        var skipped = CreateContext();
        row.TransferCleanupTo(skipped);
        await DisposeRow(skipped);
        await Assert.That(disposals).IsEqualTo(1);
    }

    [Test]
    public async Task LentRowKeepsScopeUntilSessionCleanupEvenWhenNextFactoryThrows()
    {
        var original = CreateContext();
        var disposals = 0;
        (original.Events.DataRowScopes ??= new()).Register(new CallbackScope(() =>
        {
            disposals++;
            return default;
        }));
        var row = new TestBuilder.UnclaimedClassRow([new object()], null, original);
        var session = CreateContext();
        row.LendToTemporaryInstance(session);
        var failed = CreateContext();
        await Assert.That(async () => await row.TakeOrFetchAsync(
                () => throw new InvalidOperationException("Factory failure"), failed))
            .Throws<InvalidOperationException>();

        await DisposeRow(failed);
        await Assert.That(disposals).IsEqualTo(0);
        var later = CreateContext();
        row.TransferCleanupTo(later);
        await DisposeRow(later);
        await Assert.That(disposals).IsEqualTo(0);
        await DisposeRow(session);
        await Assert.That(disposals).IsEqualTo(1);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task EnumerationFailureOnlyDisposesUnclaimedClassScope(bool claimed)
    {
        var enumeration = CreateContext();
        var disposals = 0;
        (enumeration.Events.DataRowScopes ??= new()).Register(new CallbackScope(() =>
        {
            disposals++;
            return default;
        }));
        var row = new TestBuilder.UnclaimedClassRow([new object()], null, enumeration);
        var runnable = CreateContext();
        if (claimed)
        {
            await row.TakeOrFetchAsync(() => throw new InvalidOperationException("Must use saved row"), runnable);
            row.ClaimCleanupTo(runnable);
        }

        // MoveNext throws after yielding a row (or before yielding any rows).
        var failed = row.CreateFailureContext(enumeration);
        await DisposeRow(failed);
        await Assert.That(disposals).IsEqualTo(claimed ? 0 : 1);
        await DisposeRow(runnable);
        await Assert.That(disposals).IsEqualTo(1);
    }

    [Test]
    public async Task ClassEnumerationFailurePreservesSeparateFactoryCleanup()
    {
        var enumeration = CreateContext();
        var row = new TestBuilder.UnclaimedClassRow([new object()], null, enumeration);
        var factoryContext = CreateContext();
        var disposals = 0;
        (factoryContext.Events.DataRowScopes ??= new()).Register(new CallbackScope(() =>
        {
            disposals++;
            return default;
        }));

        var failed = row.CreateFailureContext(factoryContext);
        await DisposeRow(failed);
        await Assert.That(disposals).IsEqualTo(1);
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    public async Task ClassIteratorFailureDoesNotDisposeRunnableScope(bool laterSource, bool emptyMethodSource)
    {
        var current = TestContext.Current!;
        var builder = (ITestBuilder)current.ServiceProvider.GetService(typeof(ITestBuilder))!;
        var source = new ThrowingClassSource { ThrowAfterRow = !laterSource };
        var metadata = new TestMetadata<ClassRowCleanupTests>
        {
            TestClassType = typeof(ClassRowCleanupTests),
            TestMethodName = nameof(ClassIteratorFailureDoesNotDisposeRunnableScope),
            TestName = "Class iterator failure regression",
            FilePath = "Unknown",
            LineNumber = 0,
            AttributeFactory = () => [],
            MethodMetadata = current.TestDetails.MethodMetadata,
            DataSources = emptyMethodSource ? [new EmptySource()] : [],
            ClassDataSources = laterSource ? [source, new ThrowingIteratorSource()] : [source],
            PropertyDataSources = [],
            InstanceFactory = (_, _) => new ClassRowCleanupTests(),
            InvokeTypedTest = (_, _, _) => ValueTask.CompletedTask
        };

        var tests = (await builder.BuildTestsFromMetadataAsync(metadata, new TestBuildingContext(false, null))).ToArray();
        try
        {
            await Assert.That(tests.Length).IsEqualTo(emptyMethodSource ? 1 : 2);
            await Assert.That(tests[^1].Result!.Exception!.Message).IsEqualTo("Class iterator failure");
            await DisposeTestRow(tests[^1].Context);
            await Assert.That(source.Disposals).IsEqualTo(emptyMethodSource ? 1 : 0);
            if (!emptyMethodSource)
            {
                await DisposeTestRow(tests[0].Context);
            }
            await Assert.That(source.Disposals).IsEqualTo(1);
        }
        finally
        {
            foreach (var test in tests)
            {
                test.Context.RemoveFromRegistry();
                test.Context.Dispose();
            }
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task NonRunnableRowsPreservePublicCallbacksAndState(bool factoryThrows)
    {
        var current = TestContext.Current!;
        var builder = (ITestBuilder)current.ServiceProvider.GetService(typeof(ITestBuilder))!;
        var source = new PublicCleanupSource { FactoryThrows = factoryThrows };
        var metadata = new TestMetadata<ClassRowCleanupTests>
        {
            TestClassType = typeof(ClassRowCleanupTests),
            TestMethodName = nameof(NonRunnableRowsPreservePublicCallbacksAndState),
            TestName = "Non-runnable row callbacks regression",
            FilePath = "Unknown",
            LineNumber = 0,
            AttributeFactory = () => [],
            MethodMetadata = current.TestDetails.MethodMetadata,
            DataSources = factoryThrows ? [] : [new EmptySource { SkipIfEmpty = true }],
            ClassDataSources = [source],
            PropertyDataSources = [],
            InstanceFactory = (_, _) => new ClassRowCleanupTests(),
            InvokeTypedTest = (_, _, _) => ValueTask.CompletedTask
        };
        var tests = (await builder.BuildTestsFromMetadataAsync(metadata, new TestBuildingContext(false, null))).ToArray();
        try
        {
            await Assert.That(tests.Length).IsEqualTo(1);
            var context = tests[0].Context;
            await Assert.That(context.StateBag["resource"]).IsSameReferenceAs(source.Resource);
            var events = context.InternalEvents;
            foreach (var callback in new[] { events.OnTestRegistered, events.OnTestSkipped, events.OnTestEnd, events.OnDispose })
            {
                await Assert.That(callback).IsNotNull();
                foreach (var handler in callback!.InvocationList)
                {
                    await handler.InvokeAsync(context, context);
                }
            }
            await Assert.That(source.Callbacks).IsEqualTo(4);
        }
        finally
        {
            foreach (var test in tests)
            {
                test.Context.RemoveFromRegistry();
                test.Context.Dispose();
            }
        }
    }

    [Test]
    public async Task CleanupOwnerCanOnlyBeClaimedOnce()
    {
        var original = CreateContext();
        var disposals = 0;
        (original.Events.DataRowScopes ??= new()).Register(new CallbackScope(() =>
        {
            disposals++;
            return default;
        }));
        var cleanup = RowCleanupOwner.Capture(original)!;
        var first = CreateContext();
        var second = CreateContext();
        cleanup.ClaimTo(first);
        cleanup.ClaimTo(second);
        await cleanup.ReleaseAsync(_ => throw new InvalidOperationException("Claimed rows cannot release here"));
        await DisposeRow(second);
        await Assert.That(disposals).IsEqualTo(0);
        await DisposeRow(first);
        await DisposeRow(first);
        await Assert.That(disposals).IsEqualTo(1);
    }

    [Test]
    public async Task UnclaimedRejectedRowsReleaseEveryCleanupOnceEvenWhenCallbacksThrow()
    {
        var original = CreateContext();
        var classDisposals = 0;
        var methodDisposals = 0;
        var callbacks = 0;
        (original.Events.DataRowScopes ??= new()).Register(new CallbackScope(() =>
        {
            classDisposals++;
            return default;
        }));
        var data = new object?[] { new object() };
        var row = new TestBuilder.UnclaimedClassRow(data, null, original);
        for (var i = 0; i < 2; i++)
        {
            var rejected = CreateContext();
            await row.TakeOrFetchAsync(() => throw new InvalidOperationException("Must reuse class row"), rejected);
            var resource = new object();
            rejected.StateBag["resource"] = resource;
            rejected.Events.OnDispose += async (_, context) =>
            {
                await Assert.That(context.StateBag.Items["resource"]).IsSameReferenceAs(resource);
                callbacks++;
                throw new InvalidOperationException("Cleanup failure");
            };
            (rejected.Events.DataRowScopes ??= new()).Register(new CallbackScope(() =>
            {
                methodDisposals++;
                return default;
            }));
            row.Return(data, null, rejected);
        }
        var errors = await row.ReleaseAsync(CreateCleanupContext);
        await Assert.That(errors!.Count).IsEqualTo(2);
        await Assert.That(await row.ReleaseAsync(CreateCleanupContext)).IsNull();
        await Assert.That(classDisposals).IsEqualTo(1);
        await Assert.That(methodDisposals).IsEqualTo(2);
        await Assert.That(callbacks).IsEqualTo(2);
        var later = CreateContext();
        row.ClaimCleanupTo(later);
        await DisposeRow(later);
        await Assert.That(classDisposals).IsEqualTo(1);
    }

    [Test]
    public async Task EmptyMethodSourceWithoutSkipReleasesUnclaimedClassCallbacks()
    {
        var current = TestContext.Current!;
        var builder = (ITestBuilder)current.ServiceProvider.GetService(typeof(ITestBuilder))!;
        var source = new PublicCleanupSource();
        var metadata = new TestMetadata<ClassRowCleanupTests>
        {
            TestClassType = typeof(ClassRowCleanupTests),
            TestMethodName = nameof(EmptyMethodSourceWithoutSkipReleasesUnclaimedClassCallbacks),
            TestName = "Unclaimed row cleanup regression",
            FilePath = "Unknown",
            LineNumber = 0,
            AttributeFactory = () => [],
            MethodMetadata = current.TestDetails.MethodMetadata,
            DataSources = [new EmptySource()],
            ClassDataSources = [source],
            PropertyDataSources = [],
            InstanceFactory = (_, _) => new ClassRowCleanupTests(),
            InvokeTypedTest = (_, _, _) => ValueTask.CompletedTask
        };
        var tests = (await builder.BuildTestsFromMetadataAsync(metadata, new TestBuildingContext(false, null))).ToArray();
        await Assert.That(current.ClassContext.Tests.Any(test => test.TestDetails.TestName == metadata.TestName)).IsFalse();
        await Assert.That(tests.Length).IsEqualTo(0);
        await Assert.That(source.Callbacks).IsEqualTo(1);
    }

    [Test]
    public async Task UnclaimedCleanupFailuresHaveDistinctClassRowIds()
    {
        var current = TestContext.Current!;
        var builder = (ITestBuilder)current.ServiceProvider.GetService(typeof(ITestBuilder))!;
        var metadata = new TestMetadata<ClassRowCleanupTests>
        {
            TestClassType = typeof(ClassRowCleanupTests),
            TestMethodName = nameof(UnclaimedCleanupFailuresHaveDistinctClassRowIds),
            TestName = "Unclaimed cleanup failure IDs",
            FilePath = "Unknown",
            LineNumber = 0,
            AttributeFactory = () => [],
            MethodMetadata = current.TestDetails.MethodMetadata,
            DataSources = [new EmptySource()],
            ClassDataSources = [new FailingCleanupSource(), new FailingCleanupSource()],
            PropertyDataSources = [],
            InstanceFactory = (_, _) => new ClassRowCleanupTests(),
            InvokeTypedTest = (_, _, _) => ValueTask.CompletedTask
        };
        var tests = (await builder.BuildTestsFromMetadataAsync(metadata, new TestBuildingContext(false, null))).ToArray();
        try
        {
            await Assert.That(tests.Length).IsEqualTo(4);
            await Assert.That(tests.Select(test => test.Context.TestDetails.TestId).Distinct().Count()).IsEqualTo(4);
        }
        finally
        {
            foreach (var test in tests)
            {
                test.Context.RemoveFromRegistry();
                test.Context.Dispose();
            }
        }
    }

    private sealed class FailingCleanupSource : Attribute, IDataSourceAttribute
    {
        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }

        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata metadata)
        {
            await Task.CompletedTask;
            for (var i = 0; i < 2; i++)
            {
                yield return () =>
                {
                    metadata.TestBuilderContext.Current.Events.OnDispose += (_, _) =>
                        throw new InvalidOperationException("Class row cleanup failed");
                    return Task.FromResult<object?[]?>([new object()]);
                };
            }
        }
    }

    private static TestContext CreateCleanupContext(TestBuilderContext builderContext)
    {
        var current = TestContext.Current!;
        var context = new TestContext("Unclaimed cleanup", current.ServiceProvider, current.ClassContext,
            builderContext, CancellationToken.None);
        context.Metadata.TestDetails = current.TestDetails;
        return context;
    }

    private sealed class PublicCleanupSource : Attribute, IDataSourceAttribute
    {
        public readonly object Resource = new();
        public int Callbacks;
        public bool FactoryThrows;
        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }
        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata metadata)
        {
            await Task.CompletedTask;
            yield return () =>
            {
                var context = metadata.TestBuilderContext.Current;
                context.StateBag["resource"] = Resource;
                ValueTask Callback(object sender, TestContext testContext)
                {
                    if (!ReferenceEquals(testContext.StateBag["resource"], Resource))
                    {
                        throw new InvalidOperationException("Cleanup lost its owning state");
                    }
                    Callbacks++;
                    return default;
                }
                context.Events.OnTestRegistered += Callback;
                context.Events.OnTestSkipped += Callback;
                context.Events.OnTestEnd += Callback;
                context.Events.OnDispose += Callback;
                if (FactoryThrows) throw new InvalidOperationException("Factory failure");
                return Task.FromResult<object?[]?>([Resource]);
            };
        }
    }

    [Test]
    public async Task ConcurrentTemporaryRowsKeepEverySessionCleanup()
    {
        var session = CreateContext();
        session.Events = new(); // Match the eagerly initialized global session context.
        var contexts = Enumerable.Range(0, 512).Select(_ => CreateContext()).ToArray();
        var disposals = 0;
        foreach (var context in contexts)
        {
            (context.Events.DataRowScopes ??= new()).Register(new CallbackScope(() =>
            {
                Interlocked.Increment(ref disposals);
                return default;
            }));
        }
        Parallel.ForEach(contexts, context =>
            new TestBuilder.UnclaimedClassRow([new object()], null, context).LendToTemporaryInstance(session));
        await DisposeRow(session);
        await Assert.That(disposals).IsEqualTo(contexts.Length);
    }

    private sealed class EmptySource : Attribute, IDataSourceAttribute
    {
        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }
        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata metadata)
        {
            await Task.CompletedTask;
            yield break;
        }
    }

    private sealed class ThrowingClassSource : Attribute, IDataSourceAttribute
    {
        public int Disposals;
        public bool ThrowAfterRow = true;
        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }

        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata metadata)
        {
            await Task.CompletedTask;
            yield return () =>
            {
                (metadata.TestBuilderContext.Current.Events.DataRowScopes ??= new()).Register(new CallbackScope(() =>
                {
                    Disposals++;
                    return default;
                }));
                return Task.FromResult<object?[]?>([new object()]);
            };
            if (ThrowAfterRow)
            {
                throw new InvalidOperationException("Class iterator failure");
            }
        }
    }

    [Test]
    public async Task ConstructorFactoryStateIsIsolatedAcrossRepeats()
    {
        var current = TestContext.Current!;
        var builder = (ITestBuilder)current.ServiceProvider.GetService(typeof(ITestBuilder))!;
        var source = new StatefulConstructorSource();
        var metadata = new TestMetadata<ClassRowCleanupTests>
        {
            TestClassType = typeof(ClassRowCleanupTests),
            TestMethodName = nameof(ConstructorFactoryStateIsIsolatedAcrossRepeats),
            TestName = "Constructor factory state regression",
            FilePath = "Unknown",
            LineNumber = 0,
            AttributeFactory = () => [],
            MethodMetadata = current.TestDetails.MethodMetadata,
            RepeatCount = 2,
            DataSources = [],
            ClassDataSources = [source],
            PropertyDataSources = [],
            InstanceFactory = (_, _) => new ClassRowCleanupTests(),
            InvokeTypedTest = (_, _, _) => ValueTask.CompletedTask
        };
        var tests = new List<AbstractExecutableTest>();
        try
        {
            tests.AddRange(await builder.BuildTestsFromMetadataAsync(metadata, new TestBuildingContext(false, null)));
            await Assert.That(tests.Count).IsEqualTo(3);
            await Assert.That(source.Resources.Count).IsEqualTo(3);
            for (var i = 0; i < tests.Count; i++)
            {
                await Assert.That(tests[i].Result?.Exception).IsNull();
                await Assert.That(ReferenceEquals(tests[i].Context.StateBag.Items["resource"], source.Resources[i])).IsTrue();
            }
        }
        finally
        {
            foreach (var test in tests)
            {
                test.Context.RemoveFromRegistry();
                test.Context.Dispose();
            }
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ClassAndMethodEnumerationStateSurvivesFactories(bool classEnumeration)
    {
        var current = TestContext.Current!;
        var builder = (ITestBuilder)current.ServiceProvider.GetService(typeof(ITestBuilder))!;
        var metadata = new TestMetadata<ClassRowCleanupTests>
        {
            TestClassType = typeof(ClassRowCleanupTests),
            TestMethodName = nameof(ClassAndMethodEnumerationStateSurvivesFactories),
            TestName = "Enumeration state regression",
            FilePath = "Unknown",
            LineNumber = 0,
            AttributeFactory = () => [],
            MethodMetadata = current.TestDetails.MethodMetadata,
            RepeatCount = 1,
            DataSources = [new EnumerationStateSource(false)],
            ClassDataSources = [new EnumerationStateSource(true, classEnumeration)],
            PropertyDataSources = [],
            InstanceFactory = (_, _) => new ClassRowCleanupTests(),
            InvokeTypedTest = (_, _, _) => ValueTask.CompletedTask
        };
        var tests = new List<AbstractExecutableTest>();
        try
        {
            tests.AddRange(await builder.BuildTestsFromMetadataAsync(metadata, new TestBuildingContext(false, null)));

            await Assert.That(tests.Count).IsEqualTo(4);
            foreach (var test in tests)
            {
                await Assert.That(test.Result?.Exception).IsNull();
                await Assert.That(test.Context.StateBag.ContainsKey("removed-by-method")).IsFalse();
                await Assert.That(test.Context.StateBag.ContainsKey("removed")).IsFalse();
                await Assert.That(test.Context.StateBag.ContainsKey("removed-after-method-update")).IsFalse();
                await Assert.That(test.Context.StateBag.Items["method-overwrite"]).IsEqualTo(test.Context.StateBag.Items["method-enumeration"]);
                await Assert.That(test.Context.StateBag.Items["overwritten"]).IsEqualTo(test.Context.StateBag.Items["class-factory"]);
                if (classEnumeration)
                {
                    await Assert.That(test.Context.StateBag.Items["class-enumeration"]).IsEqualTo(test.Context.StateBag.Items["class-factory"]);
                }
                await Assert.That(test.Context.StateBag.Items["method-enumeration"]).IsEqualTo(test.Context.StateBag.Items["method-factory"]);
            }
        }
        finally
        {
            foreach (var test in tests)
            {
                test.Context.RemoveFromRegistry();
                test.Context.Dispose();
            }
        }
    }

    private sealed class EnumerationStateSource(bool constructor, bool enumerationState = true) : Attribute, IDataSourceAttribute
    {
        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }

        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata metadata)
        {
            await Task.CompletedTask;
            var prefix = constructor ? "class" : "method";
            for (var i = 0; i < (constructor ? 2 : 1); i++)
            {
                var value = new object();
                if (enumerationState)
                {
                    metadata.TestBuilderContext.Current.StateBag[prefix + "-enumeration"] = value;
                }
                metadata.TestBuilderContext.Current.StateBag["method-overwrite"] = value;
                metadata.TestBuilderContext.Current.StateBag["removed-after-method-update"] = value;
                if (constructor)
                {
                    metadata.TestBuilderContext.Current.StateBag["overwritten"] = new object();
                    metadata.TestBuilderContext.Current.StateBag["removed"] = new object();
                    metadata.TestBuilderContext.Current.StateBag["removed-by-method"] = new object();
                }
                else
                {
                    metadata.TestBuilderContext.Current.StateBag.TryRemove("removed-by-method", out _);
                }
                yield return () =>
                {
                    var state = metadata.TestBuilderContext.Current.StateBag;
                    if (enumerationState && !ReferenceEquals(state[prefix + "-enumeration"], value))
                    {
                        throw new InvalidOperationException("Enumeration state belongs to another row");
                    }
                    if (!state.TryAdd(prefix + "-factory", value))
                    {
                        throw new InvalidOperationException("Factory state leaked into enumeration");
                    }
                    if (constructor)
                    {
                        state["overwritten"] = value;
                        state.TryRemove("removed", out _);
                        state.TryRemove("removed-after-method-update", out _);
                    }
                    return Task.FromResult<object?[]?>([value]);
                };
                if (metadata.TestBuilderContext.Current.StateBag.ContainsKey(prefix + "-factory"))
                {
                    throw new InvalidOperationException("Factory state leaked when enumeration resumed");
                }
            }
        }
    }

    private sealed class StatefulConstructorSource : Attribute, IDataSourceAttribute
    {
        public readonly List<object> Resources = [];
        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }

        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata metadata)
        {
            await Task.CompletedTask;
            yield return () =>
            {
                var resource = new object();
                if (!metadata.TestBuilderContext.Current.StateBag.TryAdd("resource", resource))
                {
                    throw new InvalidOperationException("Constructor factory inherited another row's resource");
                }
                Resources.Add(resource);
                return Task.FromResult<object?[]?>([resource]);
            };
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ThrowingMethodSourcesFailIndependentlyAndLeaveLaterRowsRunnable(bool yieldBeforeThrow)
    {
        var current = TestContext.Current!;
        var builder = (ITestBuilder)current.ServiceProvider.GetService(typeof(ITestBuilder))!;
        var source = new ThrowingClassSource { ThrowAfterRow = false };
        var metadata = new TestMetadata<ClassRowCleanupTests>
        {
            TestClassType = typeof(ClassRowCleanupTests),
            TestMethodName = nameof(ThrowingMethodSourcesFailIndependentlyAndLeaveLaterRowsRunnable),
            TestName = "Independent method source failures",
            FilePath = "Unknown",
            LineNumber = 0,
            AttributeFactory = () => [],
            MethodMetadata = current.TestDetails.MethodMetadata,
            DataSources = [new ThrowingIteratorSource("first", yieldBeforeThrow), new ThrowingIteratorSource("second"), new ArgumentsAttribute()],
            ClassDataSources = [source],
            PropertyDataSources = [],
            InstanceFactory = (_, _) => new ClassRowCleanupTests(),
            InvokeTypedTest = (_, _, _) => ValueTask.CompletedTask
        };

        var tests = (await builder.BuildTestsFromMetadataAsync(metadata, new TestBuildingContext(false, null))).ToArray();
        try
        {
            await Assert.That(tests.Length).IsEqualTo(yieldBeforeThrow ? 4 : 3);
            await Assert.That(tests.Select(t => t.Context.TestDetails.TestId).Distinct().Count()).IsEqualTo(tests.Length);
            await Assert.That(tests[^3].Result!.Exception!.Message).IsEqualTo("first");
            await Assert.That(tests[^2].Result!.Exception!.Message).IsEqualTo("second");
            await Assert.That(tests[^1].Result?.Exception).IsNull();

            await DisposeTestRow(tests[^3].Context);
            await DisposeTestRow(tests[^2].Context);
            // A row yielded before the throw owns the first constructor scope.
            await Assert.That(source.Disposals).IsEqualTo(yieldBeforeThrow ? 0 : 1);
            if (yieldBeforeThrow)
            {
                await Assert.That(tests[0].Result?.Exception).IsNull();
                await DisposeTestRow(tests[0].Context);
                await Assert.That(source.Disposals).IsEqualTo(1);
            }
            await DisposeTestRow(tests[^1].Context);
            await Assert.That(source.Disposals).IsEqualTo(2);
        }
        finally
        {
            foreach (var test in tests)
            {
                test.Context.RemoveFromRegistry();
                test.Context.Dispose();
            }
        }
    }

    [Test]
    public async Task ConstructorRefetchFailureIsReportedOnceAndNotAgainstMethodSources()
    {
        var fetches = 0;
        var tests = await BuildRowsAsync(
            new DelegateSource(_ => ++fetches == 1 ? [new object()] : throw new InvalidOperationException("constructor")),
            new ArgumentsAttribute(), new ArgumentsAttribute(), new ArgumentsAttribute());
        try
        {
            await Assert.That(tests.Length).IsEqualTo(2);
            await Assert.That(tests[0].Result?.Exception).IsNull();
            await Assert.That(tests[1].Result!.Exception!.Message).IsEqualTo("constructor");
        }
        finally
        {
            Release(tests);
        }
    }

    [Test]
    public async Task FailedMethodSourceKeepsItsOwnDisposeCallback()
    {
        var disposals = 0;
        var tests = await BuildRowsAsync(
            new DelegateSource(context =>
            {
                context.Events.OnTestStart += (_, _) => default;
                return [new object()];
            }),
            new DelegateSource(_ => [], context =>
            {
                context.Events.OnDispose += (_, _) => { disposals++; return default; };
                throw new InvalidOperationException("source");
            }));
        try
        {
            var events = tests.Single().Context.InternalEventsIfCreated!;
            await Assert.That(events.OnTestStart).IsNotNull();
            foreach (var callback in events.OnDispose!.InvocationList)
            {
                await callback.InvokeAsync(tests[0].Context, tests[0].Context);
            }
            await Assert.That(disposals).IsEqualTo(1);
        }
        finally
        {
            Release(tests);
        }
    }

    [Test]
    [Arguments("enumeration")]
    [Arguments("factory")]
    [Arguments("initializer")]
    public async Task FailedMethodSourceTracksTheObjectsFetchedForIt(string failure)
    {
        var constructorArguments = new List<object>();
        var methodArgument = new DiscoveryInitializer(() => throw new InvalidOperationException(failure));
        var tests = await BuildRowsAsync(
            new DelegateSource(_ =>
            {
                constructorArguments.Add(new object());
                return [constructorArguments[^1]];
            }),
            new DelegateSource(
                _ => failure == "factory" ? throw new InvalidOperationException(failure) : [methodArgument],
                _ =>
                {
                    if (failure == "enumeration") throw new InvalidOperationException(failure);
                }),
            new ArgumentsAttribute());
        try
        {
            await Assert.That(tests.Length).IsEqualTo(2);
            await Assert.That(tests[0].Result!.Exception!.Message).IsEqualTo(failure);
            var tracked = tests[0].Context.TestDetails.UnreceivedDataRowObjects;
            object[] expected = failure == "initializer" ? [constructorArguments[0], methodArgument] : [constructorArguments[0]];
            await Assert.That(tracked.SequenceEqual(expected)).IsTrue();

            // The next source gets a constructor argument of its own.
            await Assert.That(tests[1].Result?.Exception).IsNull();
            await Assert.That(constructorArguments.Count).IsEqualTo(2);
            await Assert.That(tests[1].Context.TestDetails.TestClassArguments.Single()).IsSameReferenceAs(constructorArguments[1]);
        }
        finally
        {
            Release(tests);
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task EnumeratorDisposalFailureDoesNotStopLaterSources(bool enumerationFails)
    {
        var tests = await BuildRowsAsync(new DelegateSource(_ => [new object()]),
            new ThrowingDisposalSource(enumerationFails), new ArgumentsAttribute());
        try
        {
            await Assert.That(tests.Length).IsEqualTo(2);
            await Assert.That(tests[0].Result!.Exception!.Message).IsEqualTo(enumerationFails ? "enumeration" : "disposal");
            await Assert.That(tests[1].Result?.Exception).IsNull();
        }
        finally
        {
            Release(tests);
        }
    }

    [Test]
    public async Task WrappedRowFactoryFailureDoesNotStopLaterSources()
    {
        var tests = await BuildRowsAsync(new DelegateSource(_ => [new object()]),
            new DelegateSource(_ => [new TestDataRow<Func<int>>(() => throw new InvalidOperationException("wrapped"))]),
            new ArgumentsAttribute());
        try
        {
            await Assert.That(tests.Length).IsEqualTo(2);
            await Assert.That(tests[0].Result!.Exception!.ToString()).Contains("wrapped");
            await Assert.That(tests[1].Result?.Exception).IsNull();
        }
        finally
        {
            Release(tests);
        }
    }

    [Test]
    public async Task SourceAfterAFailedOneSeesClassRowStateButNotTheFailedSourcesState()
    {
        TestBuilderContextAccessor? accessor = null;
        bool? sawReady = null;
        bool? sawFailed = null;
        var tests = await BuildRowsAsync(
            new DelegateSource(_ => [new DiscoveryInitializer(() => accessor!.Current.StateBag["ready"] = true)], onMetadata: metadata => accessor = metadata.TestBuilderContext),
            new DelegateSource(_ => [], context =>
            {
                context.StateBag["failed"] = true;
                throw new InvalidOperationException("source");
            }),
            new DelegateSource(_ => [], context =>
            {
                sawReady = context.StateBag.ContainsKey("ready");
                sawFailed = context.StateBag.ContainsKey("failed");
            }));
        try
        {
            await Assert.That(tests.Length).IsEqualTo(2);
            await Assert.That(sawReady).IsEqualTo(true);
            await Assert.That(sawFailed).IsEqualTo(false);
        }
        finally
        {
            Release(tests);
        }
    }

    private static async Task<AbstractExecutableTest[]> BuildRowsAsync(IDataSourceAttribute classSource, params IDataSourceAttribute[] methodSources)
    {
        var current = TestContext.Current!;
        var builder = (ITestBuilder)current.ServiceProvider.GetService(typeof(ITestBuilder))!;
        var metadata = new TestMetadata<ClassRowCleanupTests>
        {
            TestClassType = typeof(ClassRowCleanupTests),
            TestMethodName = current.TestDetails.MethodName,
            TestName = "Rows of " + current.TestDetails.MethodName,
            FilePath = "Unknown",
            LineNumber = 0,
            AttributeFactory = () => [],
            MethodMetadata = current.TestDetails.MethodMetadata,
            DataSources = methodSources,
            ClassDataSources = [classSource],
            PropertyDataSources = [],
            InstanceFactory = (_, _) => new ClassRowCleanupTests(),
            InvokeTypedTest = (_, _, _) => ValueTask.CompletedTask
        };
        return (await builder.BuildTestsFromMetadataAsync(metadata, new TestBuildingContext(false, null))).ToArray();
    }

    private static void Release(AbstractExecutableTest[] tests)
    {
        foreach (var test in tests)
        {
            test.Context.RemoveFromRegistry();
            test.Context.Dispose();
        }
    }

    private sealed class ThrowingDisposalSource(bool enumerationFails) : Attribute, IDataSourceAttribute, IAsyncEnumerable<Func<Task<object?[]?>>>, IAsyncEnumerator<Func<Task<object?[]?>>>
    {
        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }
        public Func<Task<object?[]?>> Current => throw new InvalidOperationException("No rows");
        public IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata metadata) => this;
        public IAsyncEnumerator<Func<Task<object?[]?>>> GetAsyncEnumerator(CancellationToken cancellationToken = default) => this;
        public ValueTask<bool> MoveNextAsync() => enumerationFails ? throw new InvalidOperationException("enumeration") : new(false);
        public ValueTask DisposeAsync() => throw new InvalidOperationException("disposal");
    }

    private sealed class DelegateSource(
        Func<TestBuilderContext, object?[]> factory,
        Action<TestBuilderContext>? enumerate = null,
        Action<DataGeneratorMetadata>? onMetadata = null) : Attribute, IDataSourceAttribute
    {
        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }

        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata metadata)
        {
            await Task.CompletedTask;
            onMetadata?.Invoke(metadata);
            enumerate?.Invoke(metadata.TestBuilderContext.Current);
            yield return () => Task.FromResult<object?[]?>(factory(metadata.TestBuilderContext.Current));
        }
    }

    private sealed class ThrowingIteratorSource(string message = "Class iterator failure", bool yieldBeforeThrow = false) : Attribute, IDataSourceAttribute
    {
        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }

        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata metadata)
        {
            await Task.CompletedTask;
            if (yieldBeforeThrow)
            {
                yield return () => Task.FromResult<object?[]?>([]);
            }
            throw new InvalidOperationException(message);
        }
    }

    private static async Task DisposeTestRow(TestContext context)
    {
        if (context.InternalEventsIfCreated?.DataRowScopes is { } scopes &&
            await scopes.CompleteAsync() is { } exceptions)
        {
            throw new AggregateException(exceptions);
        }
    }

    private static TestBuilderContext CreateContext() => new()
    {
        TestMetadata = TestContext.Current!.TestDetails.MethodMetadata
    };

    private static async Task DisposeRow(TestBuilderContext context)
    {
        if (context.EventsIfCreated?.DataRowScopes is { } scopes &&
            await scopes.CompleteAsync() is { } exceptions)
        {
            throw new AggregateException(exceptions);
        }
    }

    private sealed class DiscoveryInitializer(Action initialize) : IAsyncDiscoveryInitializer
    {
        public Task InitializeAsync()
        {
            initialize();
            return Task.CompletedTask;
        }
    }

    private sealed class CallbackScope(Func<ValueTask> dispose) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => dispose();
    }
}
