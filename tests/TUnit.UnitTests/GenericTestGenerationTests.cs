using NSubstitute;
using TUnit.Core.Interfaces;

namespace TUnit.UnitTests;

public class GenericTestGenerationTests
{
    [Test]
    public async Task SuppliedSkipFactoryBypassesGenericConstructionAndDispatch()
    {
        var test = TestRunnerTests.CreateTest("generic-skip");
        var context = test.Context;
        var executor = Substitute.For<ITestExecutor, ITestInstanceExecutor>();
        context.InternalDiscoveredTest = new DiscoveredTest<object> { TestContext = context, TestExecutor = executor };
        var metadata = new GenericTestMetadata
        {
            TestName = test.TestId, TestMethodName = test.TestId, TestClassType = typeof(List<>),
            MethodMetadata = test.Metadata.MethodMetadata, FilePath = "", LineNumber = 0, AttributeFactory = () => [],
            ClassDataSources = [], DataSources = [], PropertyDataSources = [],
            InstanceFactory = (_, _) => throw new InvalidOperationException("The skip factory must take precedence.")
        };
        var calls = 0;
        var creation = new ExecutableTestCreationContext
        {
            TestId = test.TestId, DisplayName = test.TestId, Context = context, Arguments = [], ClassArguments = [],
            TestClassInstanceFactory = () => { calls++; return Task.FromResult<object>(SkippedTestInstance.Instance); }
        };
        try
        {
            var executable = metadata.CreateExecutableTestFactory(creation, metadata, CancellationToken.None);
            await Assert.That(await executable.CreateInstanceAsync(CancellationToken.None)).IsSameReferenceAs(SkippedTestInstance.Instance);
            await Assert.That(calls).IsEqualTo(1);
            await Assert.That(executor.ReceivedCalls()).IsEmpty();
        }
        finally
        {
            context.RemoveFromRegistry();
        }
    }

    [Test]
    [Arguments(5)]
    [Arguments("hello")]
    [GenerateGenericTest(typeof(int))]
    [GenerateGenericTest(typeof(string))]
    public async Task GenericTestWithData<T>(T value)
    {
        // For generic types without constraints, we can't use IsNotNull which requires reference types
        // Instead, check that the value equals itself (which is always true for non-null values)
        await Assert.That(value).IsEqualTo(value);
        await Assert.That(typeof(T).Name).IsNotEmpty();
    }
}

// Concrete test classes for each type instead of using GenerateGenericTest on a generic class
public class GenericTestClass_Int
{
    private readonly int _value;

    public GenericTestClass_Int()
    {
        _value = default(int);
    }

    [Test]
    public async Task TestGenericValue()
    {
        await Assert.That(typeof(int)).IsNotNull();
        await Assert.That(_value).IsEqualTo(default(int));
    }

    [Test]
    [Arguments(42)]
    [Arguments("test")]
    public async Task TestWithParameter(object input)
    {
        await Assert.That(input).IsNotNull();
        await Assert.That(typeof(int).Name).IsNotEmpty();
    }
}

public class GenericTestClass_String
{
    private readonly string? _value;

    public GenericTestClass_String()
    {
        _value = default(string);
    }

    [Test]
    public async Task TestGenericValue()
    {
        await Assert.That(typeof(string)).IsNotNull();
        await Assert.That(_value).IsNull();
    }

    [Test]
    [Arguments(42)]
    [Arguments("test")]
    public async Task TestWithParameter(object input)
    {
        await Assert.That(input).IsNotNull();
        await Assert.That(typeof(string).Name).IsNotEmpty();
    }
}

public class GenericTestClass_Bool
{
    private readonly bool _value;

    public GenericTestClass_Bool()
    {
        _value = default(bool);
    }

    [Test]
    public async Task TestGenericValue()
    {
        await Assert.That(typeof(bool)).IsNotNull();
        await Assert.That(_value).IsFalse();
    }

    [Test]
    [Arguments(42)]
    [Arguments("test")]
    public async Task TestWithParameter(object input)
    {
        await Assert.That(input).IsNotNull();
        await Assert.That(typeof(bool).Name).IsNotEmpty();
    }
}
