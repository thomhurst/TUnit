using System.Collections.Concurrent;
using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7545;

[Arguments(42)]
[Arguments("base")]
public abstract class ArgumentsBase;

[Arguments(43)]
public abstract class IntermediateBase : ArgumentsBase;

// Rows on two ancestors plus the class: C<int> gets 42 and 43, C<string> "base", C<bool> true.
// Test: 4 tests. GenericMethod: each class row x (7, "method") = 8 tests. 12 tests in both modes.
[EngineTest(ExpectedResult.Pass)]
[Arguments(true)]
public class MultipleAncestorArguments<T>(T value) : IntermediateBase
{
    private static readonly ConcurrentBag<string> Seen = [];

    [Test]
    public async Task Test()
    {
        await Verify();
        Seen.Add($"Test:{value}");
    }

    [Test]
    [Arguments(7)]
    [Arguments("method")]
    public async Task GenericMethod<TMethod>(TMethod methodValue)
    {
        await Verify();
        await Assert.That((object?)methodValue is 7 or "method").IsTrue();
        Seen.Add($"GenericMethod:{value}:{methodValue}");
    }

    private async Task Verify()
    {
        await Assert.That(value!.GetType()).IsEqualTo(typeof(T));
        await Assert.That((object?)value is 42 or 43 or "base" or true).IsTrue();
    }

    [After(Class)]
    public static async Task AllRowsRan()
    {
        string[] expected = typeof(T) == typeof(int)
            ? ["GenericMethod:42:7", "GenericMethod:42:method", "GenericMethod:43:7", "GenericMethod:43:method", "Test:42", "Test:43"]
            : typeof(T) == typeof(string)
                ? ["GenericMethod:base:7", "GenericMethod:base:method", "Test:base"]
                : ["GenericMethod:True:7", "GenericMethod:True:method", "Test:True"];
        await Assert.That(Seen.OrderBy(s => s, StringComparer.Ordinal).ToArray()).IsEquivalentTo(expected);
    }
}

[Arguments(5)]
public abstract class SameLiteralBase;

// Identical literal on the class and its base: both rows are kept (no de-duplication), 2 tests on C<int>.
[EngineTest(ExpectedResult.Pass)]
[Arguments(5)]
public class SameLiteralOnDerivedAndBase<T>(T value) : SameLiteralBase
{
    private static int _runs;

    [Test]
    public async Task Test()
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That((object?)value).IsEqualTo(5);
        Interlocked.Increment(ref _runs);
    }

    [After(Class)]
    public static async Task BothRowsRan() => await Assert.That(_runs).IsEqualTo(2);
}
