namespace TUnit.TestProject.Bugs._7390;

// Expected failure, no [EngineTest]: no source supplies T, so both modes should report one failed test
// (discovery failure) naming Rows rather than dropping the test silently.
[Arguments(42)]
public class TypeFreeClassRowWithUninferableMethodSource<T>(int number)
{
    public static IEnumerable<object[]> Rows() => [[1]];

    [Test]
    [MethodDataSource(nameof(Rows))]
    public void Run(T value)
    {
    }
}
