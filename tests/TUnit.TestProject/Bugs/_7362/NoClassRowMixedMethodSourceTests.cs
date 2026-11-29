using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7362;

// No class data source. Target from the issue: C<int>.Run(1) and C<int>.Run(2), 2 tests, same in both modes;
// [Arguments(1)] must not also run on C<object>.
[EngineTest(ExpectedResult.Pass)]
public class ProbeNoClassRowMixed<T>
{
    public static IEnumerable<object> Rows() => [2];

    [Test]
    [Arguments(1)]
    [MethodDataSource(nameof(Rows))]
    public async Task Run(T value)
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That((object?)value is 1 or 2).IsTrue();
    }
}
