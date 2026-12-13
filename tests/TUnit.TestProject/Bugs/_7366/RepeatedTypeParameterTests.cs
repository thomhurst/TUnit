using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7366;

// Values for a repeated bare T infer the type every other value converts to, in both modes and whatever the order:
// (1, 2L) and (2L, 1) both run on C<long>.
[EngineTest(ExpectedResult.Pass)]
[Arguments(1, 2L)]
[Arguments(3L, 4)]
public class RepeatedBareTypeParameter<T>(T first, T second)
{
    [Test]
    public async Task Run()
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(long));
        await Assert.That((object?)first).IsTypeOf<long>();
        await Assert.That((object?)second).IsTypeOf<long>();
    }
}

// A T[] value fixes T exactly; a bare value that converts to it joins: (short)2 and int[] infer int.
[EngineTest(ExpectedResult.Pass)]
[Arguments((short)2, new[] { 1 })]
public class ArrayFixesRepeatedTypeParameter<T>(T count, T[] values)
{
    [Test]
    public async Task Run()
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That((object?)count).IsEqualTo(2);
        await Assert.That(values.Length).IsEqualTo(1);
    }
}
