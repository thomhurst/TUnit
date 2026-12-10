using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7490;

[Arguments(42)]
public abstract class ReproBase;

// Issue reproduction: the inherited row infers T = int. 1 test with value = 42 in both modes.
[EngineTest(ExpectedResult.Pass)]
public class Derived<T>(T value) : ReproBase
{
    [Test]
    public async Task Test()
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That((object?)value).IsEqualTo(42);
    }
}
