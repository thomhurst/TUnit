using System.Diagnostics.CodeAnalysis;
using TUnit.Core.Executors;
using TUnit.Core.Interfaces;
using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.TestInstanceExecution;

[EngineTest(ExpectedResult.Pass)]
[TestExecutor<TestInstanceExecutorDispatcher>]
public class TestInstanceExecutorGeneratedTests : IAsyncInitializer, IAsyncDisposable
{
    private readonly TestInstanceExecutorState _state = TestInstanceExecutorState.Current;
    private TestInstanceExecutorPropertyDependency _dependency = null!;

    public TestInstanceExecutorGeneratedTests() => _state.CheckThread("fixture:constructor");

    [ClassDataSource<TestInstanceExecutorPropertyDependency>]
    public required TestInstanceExecutorPropertyDependency Dependency
    {
        get => _dependency;
        set
        {
            // Generated factories satisfy required members with default! during
            // construction. Count the actual non-null injection separately.
            _state.CheckThread(value is null ? "fixture:required-default" : "fixture:property");
            if (value is not null) value.DispatcherState = _state;
            _dependency = value!;
        }
    }

    public async Task InitializeAsync()
    {
        _state.CheckThread("fixture:initialize:start");
        await Task.Yield();
        _state.CheckThread("fixture:initialize:end");
        TestInstanceExecutorState.Require(Dependency.InitializationCount == 1, "Property data must initialize before the fixture.");
        TestInstanceExecutorState.Require(Dependency.Nested.InitializationCount == 1, "Nested property data must initialize before the fixture.");
    }

    [Test]
    [Arguments(17)]
    [Arguments(29)]
    public async Task ArgumentsAndTaskContinuationsStayOnTheInstanceThread(int argument)
    {
        _state.CheckThread("fixture:body:start");
        await Task.Yield();
        _state.CheckThread("fixture:body:end");
        await Assert.That(argument).IsGreaterThan(0);
        await Assert.That(Dependency.InitializationCount).IsEqualTo(1);
    }

    [Test]
    public async ValueTask ValueTaskContinuationsStayOnTheInstanceThread()
    {
        _state.CheckThread("fixture:body:start");
        await Task.Yield();
        _state.CheckThread("fixture:body:end");
        await Assert.That(_state.Instances.Single()).IsSameReferenceAs(this);
    }

    public async ValueTask DisposeAsync()
    {
        _state.CheckThread("fixture:dispose:start");
        await Task.Yield();
        _state.CheckThread("fixture:dispose:end");
    }
}

public class TestInstanceExecutorPropertyDependency : IAsyncInitializer, IAsyncDisposable
{
    internal TestInstanceExecutorState? DispatcherState { get; set; }

    private TestInstanceExecutorNestedDependency _nested = null!;
    public int InitializationCount { get; private set; }

    public ValueTask DisposeAsync()
    {
        // A registered data row can be released before its value was injected into a fixture.
        if (DispatcherState is not { } state) return default;
        return state.Dispatcher!.InvokeAsync(() =>
        {
            state.Record("dependency:dispose");
            return default(ValueTask);
        });
    }

    public TestInstanceExecutorPropertyDependency() => TestInstanceExecutorState.CheckOutsideDispatcher("property dependency constructor");

    [ClassDataSource<TestInstanceExecutorNestedDependency>]
    public required TestInstanceExecutorNestedDependency Nested
    {
        get => _nested;
        set
        {
            TestInstanceExecutorState.CheckOutsideDispatcher("nested dependency property setter");
            _nested = value;
        }
    }

    public async Task InitializeAsync()
    {
        TestInstanceExecutorState.CheckOutsideDispatcher("property dependency initialization");
        await Task.Yield();
        TestInstanceExecutorState.CheckOutsideDispatcher("property dependency continuation");
        InitializationCount++;
    }
}

public class TestInstanceExecutorNestedDependency : IAsyncInitializer
{
    public int InitializationCount { get; private set; }

    public async Task InitializeAsync()
    {
        TestInstanceExecutorState.CheckOutsideDispatcher("nested dependency initialization");
        await Task.Yield();
        TestInstanceExecutorState.CheckOutsideDispatcher("nested dependency continuation");
        InitializationCount++;
    }
}

[EngineTest(ExpectedResult.Pass)]
[TestExecutor<TestInstanceExecutorDispatcher>]
[ClassConstructor<TestInstanceExecutorFactory>]
public class TestInstanceExecutorCustomFactoryTests(string injected) : IAsyncDisposable
{
    private readonly TestInstanceExecutorState _state = TestInstanceExecutorState.Current;

    [Test]
    public async Task NativeFactoryResultAndReceiversArePreserved()
    {
        _state.CheckThread("fixture:body");
        await Assert.That(injected).IsEqualTo("native factory injection");
        await Assert.That(_state.FactoryResult).IsSameReferenceAs(this);
        await Assert.That(_state.Instances.Single()).IsSameReferenceAs(this);
        await Assert.That(_state.Count("factory:start")).IsEqualTo(1);
    }

    public async ValueTask DisposeAsync()
    {
        _state.CheckThread("fixture:dispose:start");
        await Task.Yield();
        _state.CheckThread("fixture:dispose:end");
    }
}

public class TestInstanceExecutorFactory : IClassConstructor, ITestStartEventReceiver, ITestEndEventReceiver
{
    public int Order => 0;

    public async Task<object> Create(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type,
        ClassConstructorMetadata metadata)
    {
        var state = TestInstanceExecutorState.Current;
        state.Factory = this;
        state.CheckThread("factory:create:start");
        await Task.Yield();
        state.CheckThread("factory:create:end");
        TestInstanceExecutorState.Require(type == typeof(TestInstanceExecutorCustomFactoryTests), "The native factory received the wrong type.");
        var result = new TestInstanceExecutorCustomFactoryTests("native factory injection");
        state.FactoryResult = result;

        (metadata.TestBuilderContext.Events.OnDispose ??= new()).Add(async (_, _) =>
        {
            await state.Dispatcher!.InvokeAsync(async () =>
            {
                state.CheckThread("factory:cleanup:start");
                await Task.Yield();
                state.CheckThread("factory:cleanup:end");
            });
        }, int.MaxValue);
        return result;
    }

    public ValueTask OnTestStart(TestContext context)
    {
        var state = TestInstanceExecutorState.For(context);
        TestInstanceExecutorState.Require(ReferenceEquals(state.Factory, this), "The original factory receiver was replaced.");
        state.Record("factory:start");
        return default;
    }

    public ValueTask OnTestEnd(TestContext context)
    {
        var state = TestInstanceExecutorState.For(context);
        TestInstanceExecutorState.Require(ReferenceEquals(state.Factory, this), "The original factory receiver was replaced.");
        state.Record("factory:end");
        return default;
    }
}

[EngineTest(ExpectedResult.Pass)]
[TestExecutor<TestInstanceExecutorDispatcher>]
[ClassDataSource<TestInstanceExecutorSharedDependency>(Shared = SharedType.PerClass)]
public class TestInstanceExecutorConstructorDataTests
{
    private readonly TestInstanceExecutorSharedDependency _dependency;

    public TestInstanceExecutorConstructorDataTests(TestInstanceExecutorSharedDependency dependency)
    {
        var state = TestInstanceExecutorState.Current;
        state.CheckThread("fixture:constructor");
        TestInstanceExecutorState.Require(dependency.InitializationCount == 1, "Constructor data must initialize before construction.");
        state.ConstructorArgument = _dependency = dependency;
    }

    [Test]
    [Arguments(1)]
    [Arguments(2)]
    public async Task SharedConstructorDataKeepsItsOwnInitialization(int row)
    {
        TestInstanceExecutorState.Current.CheckThread("fixture:body");
        await Assert.That(_dependency.InitializationCount).IsEqualTo(1);
        await Assert.That(row).IsGreaterThan(0);
    }
}

public class TestInstanceExecutorSharedDependency : IAsyncInitializer
{
    public int InitializationCount { get; private set; }

    public async Task InitializeAsync()
    {
        TestInstanceExecutorState.CheckOutsideDispatcher("shared constructor data initialization");
        await Task.Yield();
        TestInstanceExecutorState.CheckOutsideDispatcher("shared constructor data continuation");
        InitializationCount++;
    }
}

[EngineTest(ExpectedResult.Pass)]
[TestExecutor<TestInstanceExecutorDispatcher>]
public class TestInstanceExecutorRetryTests : IAsyncInitializer, IAsyncDisposable
{
    private readonly TestInstanceExecutorState _state = TestInstanceExecutorState.Current;

    public TestInstanceExecutorRetryTests() => _state.CheckThread("fixture:constructor");

    public async Task InitializeAsync()
    {
        _state.CheckThread("fixture:initialize:start");
        await Task.Yield();
        _state.CheckThread("fixture:initialize:end");
    }

    [Test]
    [Retry(1)]
    public async Task RetryCreatesAndDisposesASeparateInstance()
    {
        _state.CheckThread("fixture:body");
        // The first failure is intentional: this test verifies retry lifecycle ownership.
        if (_state.Count("fixture:body") == 1)
        {
            throw new InvalidOperationException("Intentional first-attempt body failure.");
        }
        await Assert.That(_state.Instances.Count).IsEqualTo(2);
        await Assert.That(_state.Count("fixture:dispose:end")).IsEqualTo(1);
    }

    public async ValueTask DisposeAsync()
    {
        _state.CheckThread("fixture:dispose:start");
        await Task.Yield();
        _state.CheckThread("fixture:dispose:end");
    }
}

public enum TestInstanceExecutorFailureStage
{
    Constructor,
    AfterConstruction,
    PropertySetter,
    PropertyGetter,
    Initializer
}

[EngineTest(ExpectedResult.Pass)]
[TestExecutor<TestInstanceExecutorDispatcher>]
[Arguments(TestInstanceExecutorFailureStage.Constructor)]
[Arguments(TestInstanceExecutorFailureStage.AfterConstruction)]
[Arguments(TestInstanceExecutorFailureStage.PropertySetter)]
[Arguments(TestInstanceExecutorFailureStage.PropertyGetter)]
[Arguments(TestInstanceExecutorFailureStage.Initializer)]
public class TestInstanceExecutorFailureRetryTests : IAsyncInitializer, IAsyncDisposable
{
    private readonly TestInstanceExecutorState _state = TestInstanceExecutorState.Current;
    private TestInstanceExecutorNestedDependency _dependency = null!;
    internal int DisposalCount { get; private set; }

    public TestInstanceExecutorFailureRetryTests(TestInstanceExecutorFailureStage stage)
    {
        _state.FailureStage = stage;
        _state.CheckThread("fixture:constructor");
        FailFirstAttempt(TestInstanceExecutorFailureStage.Constructor);
    }

    [ClassDataSource<TestInstanceExecutorNestedDependency>]
    public required TestInstanceExecutorNestedDependency Dependency
    {
        get
        {
            _state.CheckThread("fixture:get");
            FailFirstAttempt(TestInstanceExecutorFailureStage.PropertyGetter);
            return _dependency;
        }
        set
        {
            _state.CheckThread(value is null ? "fixture:required-default" : "fixture:property");
            if (value is not null)
            {
                FailFirstAttempt(TestInstanceExecutorFailureStage.PropertySetter);
            }
            _dependency = value!;
        }
    }

    public async Task InitializeAsync()
    {
        _state.CheckThread("fixture:initialize:start");
        await Task.Yield();
        _state.CheckThread("fixture:initialize:end");
        FailFirstAttempt(TestInstanceExecutorFailureStage.Initializer);
    }

    private void FailFirstAttempt(TestInstanceExecutorFailureStage stage)
    {
        // Each row deliberately fails one lifecycle phase, then verifies recovery.
        if (_state.FailureStage == stage && _state.Count("executor:create") == 1)
        {
            throw new InvalidOperationException($"Intentional first-attempt {stage} failure.");
        }
    }

    [Test]
    [Retry(1)]
    public async Task RetrySurvivesALifecycleFailure()
    {
        _state.CheckThread("fixture:body");
        await Assert.That(_state.Count("executor:create")).IsEqualTo(2);
        // Dependency is also an IAsyncInitializer. Only attempts that reach discovery should read it, once each.
        var firstAttemptRead = _state.FailureStage is TestInstanceExecutorFailureStage.PropertyGetter or TestInstanceExecutorFailureStage.Initializer;
        await Assert.That(_state.Count("fixture:get")).IsEqualTo(firstAttemptRead ? 2 : 1);
        if (_state.FailureStage is TestInstanceExecutorFailureStage.AfterConstruction or TestInstanceExecutorFailureStage.PropertyGetter)
        {
            var firstAttempt = (TestInstanceExecutorFailureRetryTests)_state.Instances.First();
            await Assert.That(firstAttempt.DisposalCount).IsEqualTo(1);
            await Assert.That(DisposalCount).IsEqualTo(0);
        }
        await Assert.That(Dependency.InitializationCount).IsEqualTo(1);
    }

    public async ValueTask DisposeAsync()
    {
        _state.CheckThread("fixture:dispose:start");
        await Task.Yield();
        _state.CheckThread("fixture:dispose:end");
        DisposalCount++;
    }
}

[TestExecutor<TestInstanceExecutorDispatcher>]
public class TestInstanceExecutorSkippedTests
{
    public TestInstanceExecutorSkippedTests() => throw new InvalidOperationException("A statically skipped test must not be constructed.");

    [Test]
    [Skip("Verifies that static skip does not create an execution environment.")]
    public void StaticSkipDoesNotConstructAnInstance() => throw new InvalidOperationException("A skipped body ran.");
}

[TestExecutor<TestInstanceExecutorDispatcher>]
public class TestInstanceExecutorSkippedDuringConstructionTests : IDisposable
{
    public TestInstanceExecutorSkippedDuringConstructionTests() =>
        new TestRegisteredContext(TestContext.Current!).SetSkipped("Skipped during construction.");

    [Test]
    public void NoRetry() => throw new InvalidOperationException("A skipped body ran.");

    [Test, Retry(1)]
    public void WithRetry() => throw new InvalidOperationException("A skipped body ran.");

    public void Dispose() => TestInstanceExecutorState.Current.CheckThread("fixture:dispose:end");
}

public class TestInstanceExecutorDefaultSkipDuringConstructionTests : IDisposable
{
    public TestInstanceExecutorDefaultSkipDuringConstructionTests() =>
        new TestRegisteredContext(TestContext.Current!).SetSkipped("Skipped during construction.");

    [Test]
    public void NoRetry() => throw new InvalidOperationException("A skipped body ran.");

    [Test, Retry(1)]
    public void WithRetry() => throw new InvalidOperationException("A skipped body ran.");

    public void Dispose() => TestContext.Current!.StateBag.Items.AddOrUpdate(nameof(Dispose), 1, (_, count) => (int)count! + 1);
}

[EngineTest(ExpectedResult.Pass)]
[TestInstanceExecutorSelection]
public class TestInstanceExecutorProgrammaticTests : IDisposable
{
    private readonly TestInstanceExecutorState _state = TestInstanceExecutorState.Current;

    public TestInstanceExecutorProgrammaticTests() => _state.CheckThread("fixture:constructor");

    [Test]
    public async Task SetTestExecutorEnablesInstanceExecution()
    {
        _state.CheckThread("fixture:body");
        await Assert.That(_state.Count("executor:create")).IsEqualTo(1);
    }

    public void Dispose() => _state.CheckThread("fixture:dispose:end");
}

public sealed class TestInstanceExecutorSelectionAttribute : Attribute, ITestRegisteredEventReceiver
{
    public int Order => 0;

    public ValueTask OnTestRegistered(TestRegisteredContext context)
    {
        context.SetTestExecutor(new TestInstanceExecutorDispatcher());
        return default;
    }
}

[EngineTest(ExpectedResult.Pass)]
public class TestInstanceExecutorVerificationTests
{
    [Test]
    [DependsOn<TestInstanceExecutorGeneratedTests>]
    public async Task GeneratedInstancesHaveExactlyOneCompleteLifecycle()
    {
        var states = TestInstanceExecutorState.ForClass<TestInstanceExecutorGeneratedTests>();
        await Assert.That(states.Length).IsEqualTo(3);
        foreach (var state in states)
        {
            await VerifyCompleted(state, 1);
            await Assert.That(state.Count("executor:properties")).IsEqualTo(1);
            await Assert.That(state.Count("executor:initialize")).IsEqualTo(1);
            await Assert.That(state.Count("executor:body")).IsEqualTo(1);
            await Assert.That(state.Count("fixture:constructor")).IsEqualTo(1);
            await Assert.That(state.Count("fixture:property")).IsEqualTo(1);
            await Assert.That(state.Count("dependency:dispose")).IsEqualTo(1);
            var events = state.Events.ToList();
            await Assert.That(events.IndexOf("dependency:dispose")).IsLessThan(events.IndexOf("registration:cleanup"));
            await Assert.That(state.Count("fixture:initialize:end")).IsEqualTo(1);
            await Assert.That(state.Count("fixture:body:end")).IsEqualTo(1);
            await Assert.That(state.Count("fixture:dispose:end")).IsEqualTo(1);
        }
    }

    [Test]
    [DependsOn<TestInstanceExecutorCustomFactoryTests>]
    public async Task NativeFactoryEventsFinishBeforeRegisteredCleanup()
    {
        var state = TestInstanceExecutorState.ForClass<TestInstanceExecutorCustomFactoryTests>().Single();
        await VerifyCompleted(state, 1);
        foreach (var phase in new[] { "factory:create:start", "factory:create:end", "factory:start", "factory:end", "factory:cleanup:start", "factory:cleanup:end" })
        {
            await Assert.That(state.Count(phase)).IsEqualTo(1);
        }
        var events = state.Events.ToList();
        await Assert.That(events.IndexOf("fixture:dispose:end")).IsLessThan(events.IndexOf("factory:cleanup:start"));
        await Assert.That(events.IndexOf("factory:cleanup:end")).IsLessThan(events.IndexOf("registration:cleanup"));
    }

    [Test]
    [DependsOn<TestInstanceExecutorConstructorDataTests>]
    public async Task ConstructorDataIsSharedWhileFixtureLifetimesAreSeparate()
    {
        var states = TestInstanceExecutorState.ForClass<TestInstanceExecutorConstructorDataTests>();
        await Assert.That(states.Length).IsEqualTo(2);
        await Assert.That(states[0].ConstructorArgument).IsSameReferenceAs(states[1].ConstructorArgument);
        foreach (var state in states)
        {
            await VerifyCompleted(state, 1);
        }
    }

    [Test]
    [DependsOn<TestInstanceExecutorRetryTests>]
    public async Task RetriedInstancesAreDisposedBeforeTheEnvironment()
    {
        var state = TestInstanceExecutorState.ForClass<TestInstanceExecutorRetryTests>().Single();
        await VerifyCompleted(state, 2);
        await Assert.That(state.Count("executor:properties")).IsEqualTo(2);
        await Assert.That(state.Count("executor:initialize")).IsEqualTo(2);
        await Assert.That(state.Count("executor:body")).IsEqualTo(2);
        await Assert.That(state.Count("fixture:initialize:end")).IsEqualTo(2);
        await Assert.That(state.Count("fixture:dispose:end")).IsEqualTo(2);
        await Assert.That(state.Instances.Distinct(ReferenceEqualityComparer.Instance).Count()).IsEqualTo(2);
    }

    [Test]
    [DependsOn<TestInstanceExecutorFailureRetryTests>]
    public async Task FailedLifecycleAttemptsReleaseEveryConstructedInstance()
    {
        var states = TestInstanceExecutorState.ForClass<TestInstanceExecutorFailureRetryTests>();
        await Assert.That(states.Length).IsEqualTo(5);
        foreach (var state in states)
        {
            var instances = state.FailureStage == TestInstanceExecutorFailureStage.Constructor ? 1 : 2;
            await VerifyCompleted(state, 2, instances);
            await Assert.That(state.Count("executor:properties")).IsEqualTo(
                state.FailureStage == TestInstanceExecutorFailureStage.AfterConstruction ? 1 : instances);
            await Assert.That(state.Count("executor:initialize")).IsEqualTo(
                state.FailureStage == TestInstanceExecutorFailureStage.Initializer ? 2 : 1);
            await Assert.That(state.Count("fixture:constructor")).IsEqualTo(2);
            await Assert.That(state.Count("fixture:dispose:end")).IsEqualTo(instances);
            foreach (var instance in state.Instances.Cast<TestInstanceExecutorFailureRetryTests>())
            {
                await Assert.That(instance.DisposalCount).IsEqualTo(1);
            }
            await Assert.That(state.Count("fixture:body")).IsEqualTo(1);
        }
    }

    [Test]
    [DependsOn<TestInstanceExecutorSkippedTests>(ProceedOnFailure = true)]
    public async Task SkippedTestsStillRunFinalRegistrationCleanup()
    {
        var state = TestInstanceExecutorState.ForClass<TestInstanceExecutorSkippedTests>().Single();
        await Assert.That(state.Count("executor:create")).IsEqualTo(0);
        await Assert.That(state.Instances.Count).IsEqualTo(0);
        await Assert.That(state.Dispatcher).IsNull();
        await Assert.That(state.Count("registration:cleanup")).IsEqualTo(1);
        await Assert.That(state.CleanupFinished).IsTrue();
    }

    [Test]
    [DependsOn<TestInstanceExecutorSkippedDuringConstructionTests>(ProceedOnFailure = true)]
    public async Task DisposeConstructedFixturesWhenSkippedWithOrWithoutRetry()
    {
        var states = TestInstanceExecutorState.ForClass<TestInstanceExecutorSkippedDuringConstructionTests>();
        await Assert.That(states.Length).IsEqualTo(2);
        foreach (var state in states)
        {
            await VerifyCompleted(state, 1);
            await Assert.That(state.Count("fixture:dispose:end")).IsEqualTo(1);
            await Assert.That(state.Count("executor:body")).IsEqualTo(0);
        }
    }

    [Test]
    [DependsOn<TestInstanceExecutorDefaultSkipDuringConstructionTests>(ProceedOnFailure = true)]
    public async Task OrdinaryConstructedFixturesAreDisposedWhenSkipped()
    {
        var tests = TestDiscoveryContext.Current!.AllTests.Where(context => context.Metadata.TestDetails.ClassType == typeof(TestInstanceExecutorDefaultSkipDuringConstructionTests)).ToArray();
        await Assert.That(tests.Length).IsEqualTo(2);
        foreach (var test in tests)
        {
            await Assert.That(test.Execution.Result?.State).IsEqualTo(TestState.Skipped);
            await Assert.That((int)test.StateBag.Items[nameof(IDisposable.Dispose)]!).IsEqualTo(1);
        }
    }

    [Test]
    [DependsOn<TestInstanceExecutorProgrammaticTests>]
    public async Task ProgrammaticallySelectedExecutorHasTheSameLifecycle()
    {
        var state = TestInstanceExecutorState.ForClass<TestInstanceExecutorProgrammaticTests>().Single();
        await VerifyCompleted(state, 1);
        await Assert.That(state.Count("fixture:dispose:end")).IsEqualTo(1);
    }

    [Test]
    [DependsOn<TestInstanceExecutorGenericTests<int>>]
    public async Task GenericMetadataHasExactlyOneCompleteLifecycle()
    {
        var state = TestInstanceExecutorState.ForClass<TestInstanceExecutorGenericTests<int>>().Single();
        await VerifyCompleted(state, 1);
        await Assert.That(state.Count("fixture:initialize:end")).IsEqualTo(1);
        await Assert.That(state.Count("fixture:dispose:end")).IsEqualTo(1);
    }

    private static async Task VerifyCompleted(TestInstanceExecutorState state, int attempts, int? instances = null)
    {
        var expectedInstances = instances ?? attempts;
        await Assert.That(state.Count("registration")).IsEqualTo(1);
        await Assert.That(state.Count("executor:create")).IsEqualTo(attempts);
        await Assert.That(state.Instances.Count).IsEqualTo(expectedInstances);
        await Assert.That(state.Count("executor:dispose")).IsEqualTo(expectedInstances);
        await Assert.That(state.Count("registration:cleanup")).IsEqualTo(1);
        await Assert.That(state.CleanupFinished).IsTrue();
        await Assert.That(state.Dispatcher!.Stopped).IsTrue();
        var events = state.Events.ToList();
        await Assert.That(events.LastIndexOf("executor:dispose")).IsLessThan(events.IndexOf("registration:cleanup"));
    }
}
