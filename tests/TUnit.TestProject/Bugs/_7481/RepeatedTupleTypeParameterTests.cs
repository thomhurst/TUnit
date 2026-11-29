using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7481;

// A tuple row's elements infer a repeated T like separate values: (int, long) and (long, int) both run on long, in
// both modes, and the preserved tuple is converted to (long, long) for the call.
[EngineTest(ExpectedResult.Pass)]
public class RepeatedTupleTypeParameterTests
{
    public static (int, long) IntThenLong() => (1, 2L);

    public static (long, int) LongThenInt() => (3L, 4);

    [Test]
    [MethodDataSource(nameof(IntThenLong))]
    [MethodDataSource(nameof(LongThenInt))]
    public async Task Test<T>((T, T) row)
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(long));
        await Assert.That((object?)row.Item1).IsTypeOf<long>();
        await Assert.That((object?)row.Item2).IsTypeOf<long>();
    }
}
