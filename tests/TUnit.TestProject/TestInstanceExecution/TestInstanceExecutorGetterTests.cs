using TUnit.Core.Executors;
using TUnit.Core.Interfaces;
using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.TestInstanceExecution;

[EngineTest(ExpectedResult.Pass)]
public class TestInstanceExecutorLeafTests
{
    private string? _caption;
    private int _number;
    private int? _optionalNumber;

    [MethodDataSource(nameof(CaptionValue))]
    public required string Caption
    {
        get => throw new InvalidOperationException("Dependency discovery read an injected string.");
        set => _caption = value;
    }

    [MethodDataSource(nameof(NumberValue))]
    public required int Number
    {
        get => throw new InvalidOperationException("Dependency discovery read an injected integer.");
        set => _number = value;
    }

    [MethodDataSource(nameof(OptionalNumberValue))]
    public required int? OptionalNumber
    {
        get => throw new InvalidOperationException("Dependency discovery read an injected nullable integer.");
        set => _optionalNumber = value;
    }

    public static string CaptionValue() => "injected";
    public static int NumberValue() => 23;
    public static int? OptionalNumberValue() => 42;

    [Test]
    public async Task InertValuesAreAssignedWithoutReadingThemBack()
    {
        await Assert.That(_caption).IsEqualTo("injected");
        await Assert.That(_number).IsEqualTo(23);
        await Assert.That(_optionalNumber).IsEqualTo(42);
    }
}

public abstract class GetterFixtureBase
{
    protected readonly GetterDependency Actual = new();

    public IAsyncInitializer Child
    {
        get
        {
            TestInstanceExecutorState.Current.CheckThread("getter:child");
            return Actual;
        }
    }
}

[EngineTest(ExpectedResult.Pass)]
[TestExecutor<TestInstanceExecutorDispatcher>]
public class TestInstanceExecutorGetterTests : GetterFixtureBase
{
    private object? _assigned;
    private static object? _shared;

    [MethodDataSource(nameof(Value))]
    public static object? Shared
    {
        get
        {
            TestInstanceExecutorState.CheckOutsideDispatcher("static getter");
            TestInstanceExecutorState.Current.Record("getter:static");
            return _shared;
        }
        set => _shared = value;
    }

    public IAsyncInitializer? Optional
    {
        get
        {
            TestInstanceExecutorState.Current.CheckThread("getter:optional");
            return null;
        }
    }

    [MethodDataSource(nameof(Value))]
    public required object Service
    {
        get
        {
            TestInstanceExecutorState.Current.CheckThread("getter:service");
            return Actual;
        }
        set => _assigned = value;
    }

    public static object Value() => new object();

    [Test]
    public async Task ReadsActualDependenciesOnTheFixtureThreadOnly()
    {
        var state = TestInstanceExecutorState.Current;
        await Assert.That(_assigned).IsNotNull();
        await Assert.That(ReferenceEquals(Actual, _assigned)).IsFalse();
        await Assert.That(Actual.Initializations).IsEqualTo(1);
        await Assert.That(Actual.Leaf.Initializations).IsEqualTo(1);
        var events = state.Events.ToArray();
        await Assert.That(state.Count("getter:service")).IsEqualTo(1);
        await Assert.That(state.Count("getter:child")).IsEqualTo(1);
        await Assert.That(state.Count("getter:optional")).IsEqualTo(1);
        await Assert.That(state.Count("getter:static")).IsEqualTo(1);
        await Assert.That(state.Count("getter:nested")).IsEqualTo(1);
        await Assert.That(Array.IndexOf(events, "getter:service")).IsLessThan(Array.IndexOf(events, "getter:nested"));
        await Assert.That(Array.IndexOf(events, "getter:nested")).IsLessThan(Array.IndexOf(events, "getter:child"));
    }
}

public class GetterDependency : IAsyncInitializer
{
    internal readonly GetterLeaf Leaf = new();
    public int Initializations { get; private set; }

    public IAsyncInitializer Nested
    {
        get
        {
            TestInstanceExecutorState.CheckOutsideDispatcher("nested getter");
            TestInstanceExecutorState.Current.Record("getter:nested");
            return Leaf;
        }
    }

    public Task InitializeAsync()
    {
        TestInstanceExecutorState.CheckOutsideDispatcher("dependency initialization");
        TestInstanceExecutorState.Require(Leaf.Initializations == 1, "The child must initialize first.");
        Initializations++;
        return Task.CompletedTask;
    }
}

public class GetterLeaf : IAsyncInitializer
{
    public int Initializations { get; private set; }

    public Task InitializeAsync()
    {
        TestInstanceExecutorState.CheckOutsideDispatcher("leaf initialization");
        Initializations++;
        return Task.CompletedTask;
    }
}
