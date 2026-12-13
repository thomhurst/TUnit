namespace TUnit.TestProject.Bugs._7899;

// The empty class member's declared rows infer C<string>, but the only method row infers C<int>, so no method row runs
// on C<string>: both modes run Empty(1) alone (#7899). No class row supplies C<int>'s constructor value, which #7442
// reports in both modes, so no [EngineTest]; TUnit.Engine.Tests pins the count.
[MethodDataSource(nameof(Rows))]
public class EmptyDeclaredClassSource<T>(T value)
{
    public static IEnumerable<string> Rows() => [];

    [Test]
    [Arguments(1)]
    public void Empty(T arg) => _ = value;
}
