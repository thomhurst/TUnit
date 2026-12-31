using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._8211;

// Class-level data sources stay isolated between the test methods of one class (#8211).
// Each method's tests get their own source instances and argument values, in both
// source-generated and reflection modes, so one method cannot change another's inputs.
// The second method in each class depends on the first, so the check does not rely on
// which method happens to run first.

// A mutable array passed as a class argument: the first method mutates its copy, and
// the second must still see the original value.
[EngineTest(ExpectedResult.Pass)]
[Arguments(new[] { 1 })]
public class ClassArgumentsArrayIsolationTests(int[] values)
{
    [Test]
    public async Task First_Mutates_Its_Array()
    {
        await Assert.That(values[0]).IsEqualTo(1);
        values[0] = 99;
    }

    [Test]
    [DependsOn(nameof(First_Mutates_Its_Array))]
    public async Task Second_Sees_Original_Array()
    {
        await Assert.That(values[0]).IsEqualTo(1);
    }
}

// A class-level source that yields its rows only once per instance, like a source backed
// by a one-shot reader. Each method needs its own instance to receive a row.
public class YieldsOnceAttribute : DataSourceGeneratorAttribute<int>
{
    private int _enumerations;

    protected override IEnumerable<Func<int>> GenerateDataSources(DataGeneratorMetadata dataGeneratorMetadata)
    {
        if (Interlocked.Increment(ref _enumerations) > 1)
        {
            yield break;
        }

        yield return () => 1;
    }
}

[EngineTest(ExpectedResult.Pass)]
[YieldsOnce]
public class StatefulClassDataSourceIsolationTests(int value)
{
    [Test]
    public async Task First_Receives_A_Row()
    {
        await Assert.That(value).IsEqualTo(1);
    }

    [Test]
    [DependsOn(nameof(First_Receives_A_Row))]
    public async Task Second_Receives_A_Row()
    {
        await Assert.That(value).IsEqualTo(1);
    }
}
