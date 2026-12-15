using System.Diagnostics.CodeAnalysis;
using TUnit.Core.Executors;
using TUnit.Core.Extensions;
using TUnit.Core.Interfaces;
using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.TestInstanceExecution;

[EngineTest(ExpectedResult.Pass)]
[TestExecutor<TestInstanceExecutorDispatcher>]
[GenerateGenericTest(typeof(int))]
[Arguments(42)]
public class TestInstanceExecutorGenericTests<T> : IAsyncInitializer, IAsyncDisposable
{
    private readonly TestInstanceExecutorState _state = TestInstanceExecutorState.Current;
    private readonly T _value;

    public TestInstanceExecutorGenericTests(T value)
    {
        _state.CheckThread("fixture:constructor");
        _value = value;
    }

    public async ValueTask InitializeAsync(CancellationToken cancellationToken)
    {
        _state.CheckThread("fixture:initialize:start");
        await Task.Yield();
        _state.CheckThread("fixture:initialize:end");
    }

    [Test]
    [GenerateGenericTest(typeof(string))]
    [Arguments("generic method")]
    public async Task GenericClassAndMethodUseTheSelectedExecutor<TValue>(TValue methodValue)
    {
        _state.CheckThread("fixture:body:start");
        await Task.Yield();
        _state.CheckThread("fixture:body:end");
        await Assert.That(_value).IsEqualTo((T)(object)42);
        await Assert.That(methodValue).IsEqualTo((TValue)(object)"generic method");
        await Assert.That(_state.Count("executor:create")).IsEqualTo(1);
        await Assert.That(_state.Count("fixture:initialize:end")).IsEqualTo(1);
    }

    public async ValueTask DisposeAsync()
    {
        _state.CheckThread("fixture:dispose:start");
        await Task.Yield();
        _state.CheckThread("fixture:dispose:end");
    }
}

[EngineTest(ExpectedResult.Pass)]
public class TestInstanceExecutorDynamicTests
{
    [Test]
    [DynamicCodeOnly]
    [RequiresUnreferencedCode("Exercises the runtime dynamic-test API, which requires reflection.")]
    public async Task RuntimeDynamicMetadataUsesTheSelectedExecutor()
    {
        await TestContext.Current!.AddDynamicTest(new DynamicTest<TestInstanceExecutorDynamicConsumer>
        {
            TestMethod = instance => instance.RuntimeInstanceFactoryRunsExactlyOnce(),
            Attributes =
            [
                new TestExecutorAttribute<TestInstanceExecutorDispatcher>(),
                new EngineTest(ExpectedResult.Pass)
            ]
        });
    }
}

// Deliberately has no [Test]: the only instance comes from runtime dynamic metadata.
public class TestInstanceExecutorDynamicConsumer : IAsyncDisposable
{
    private readonly TestInstanceExecutorState _state = TestInstanceExecutorState.Current;

    [ClassDataSource<TestInstanceExecutorNestedDependency>]
    public TestInstanceExecutorNestedDependency? Dependency
    {
        get;
        set
        {
            _state.CheckThread("fixture:property");
            field = value;
        }
    }

    public TestInstanceExecutorDynamicConsumer()
    {
        _state.CheckThread("fixture:constructor");
    }

    public async Task RuntimeInstanceFactoryRunsExactlyOnce()
    {
        _state.CheckThread("fixture:body:start");
        await Task.Yield();
        _state.CheckThread("fixture:body:end");
        await Assert.That(_state.Count("fixture:constructor")).IsEqualTo(1);
        await Assert.That(_state.Count("executor:properties")).IsEqualTo(1);
        await Assert.That(_state.Count("fixture:property")).IsEqualTo(1);
        await Assert.That(Dependency?.InitializationCount).IsEqualTo(1);
        await Assert.That(_state.Count("executor:create")).IsEqualTo(1);
        await Assert.That(_state.Instances.Single()).IsSameReferenceAs(this);
    }

    public async ValueTask DisposeAsync()
    {
        _state.CheckThread("fixture:dispose:start");
        await Task.Yield();
        _state.CheckThread("fixture:dispose:end");
    }
}
