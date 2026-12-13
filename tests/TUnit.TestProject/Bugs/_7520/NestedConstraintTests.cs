using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7520;

// A type parameter inferred from inside a tuple's array element that meets its constraint runs in both modes.
// (string[] for the same parameter is rejected by TUnit0001, see SharedRowBindingTests.)
[EngineTest(ExpectedResult.Pass)]
public class NestedConstraintTests
{
    public static (int, int[]) Row() => (1, [2, 3]);

    [Test, MethodDataSource(nameof(Row))]
    public async Task Test<T>((int, T[]) row) where T : struct
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(row.Item2.Length).IsEqualTo(2);
    }
}
