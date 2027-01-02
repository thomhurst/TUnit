using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._8139;

[EngineTest(ExpectedResult.Pass)]
public class GenericMethodMultiRowTestIds
{
    [Test]
    [Arguments("hello")]
    [Arguments(42)]
    [Arguments(true)]
    public async Task InferredGenericMethod<T>(T value)
    {
        var expectedIndex = value switch
        {
            string => 1,
            int => 2,
            bool => 3,
            _ => throw new InvalidOperationException($"Unexpected value: {value}"),
        };

        var expected = $"TUnit.TestProject.Bugs._8139.GenericMethodMultiRowTestIds.1.1.InferredGenericMethod<{value!.GetType().FullName}>(T).{expectedIndex}.1.0";
        await Assert.That(TestContext.Current!.Metadata.TestDetails.TestId).IsEqualTo(expected);
    }

    [Test]
    [GenerateGenericTest(typeof(int))]
    [Arguments(7)]
    public async Task ExplicitGenericMethod<T>(T value)
    {
        await Assert.That(value).IsEqualTo((T)(object)7);
        await Assert.That(TestContext.Current!.Metadata.TestDetails.TestId)
            .IsEqualTo("TUnit.TestProject.Bugs._8139.GenericMethodMultiRowTestIds.1.1.ExplicitGenericMethod<System.Int32>(System.Int32).1.1.0");
    }
}

[EngineTest(ExpectedResult.Pass)]
[Arguments(1)]
public class GenericArrayOverloadTestIds<T>(T value)
{
    [Test]
    [Arguments(new[] { 1, 2 })]
    public async Task Overloaded(T[] values)
    {
        await Assert.That(value).IsEqualTo((T)(object)1);
        await Assert.That(values.Length).IsEqualTo(2);
        await Assert.That(TestContext.Current!.Metadata.TestDetails.TestId)
            .IsEqualTo("TUnit.TestProject.Bugs._8139.GenericArrayOverloadTestIds<System.Int32>(System.Int32).1.1.Overloaded(System.Int32[]).1.1.0");
    }

    [Test]
    [Arguments("b")]
    public async Task Overloaded(object other)
    {
        await Assert.That(value).IsEqualTo((T)(object)1);
        await Assert.That(other).IsEqualTo("b");
        await Assert.That(TestContext.Current!.Metadata.TestDetails.TestId)
            .IsEqualTo("TUnit.TestProject.Bugs._8139.GenericArrayOverloadTestIds<System.Int32>(System.Int32).1.1.Overloaded(System.Object).1.1.0");
    }
}

[EngineTest(ExpectedResult.Pass)]
[Arguments(10)]
public class ByRefConstructorTestIds
{
    private readonly int _value;

    public ByRefConstructorTestIds(in int value)
    {
        _value = value;
    }

    [Test]
    public async Task Run()
    {
        await Assert.That(_value).IsEqualTo(10);
        await Assert.That(TestContext.Current!.Metadata.TestDetails.TestId)
            .IsEqualTo("TUnit.TestProject.Bugs._8139.ByRefConstructorTestIds(System.Int32&).1.1.Run.1.1.0");
    }
}
