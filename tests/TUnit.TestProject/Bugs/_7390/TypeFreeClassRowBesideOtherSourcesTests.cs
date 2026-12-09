using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7390;

// Cases ported from the #7337 branch (_7209 fixtures named in the issue), plus the P1 and the uninferable variant.


// A type-free class row beside another class data source: the method row infers C<int>, and the instance
// comes from both class sources (number = 42, then 43), not from the other source alone. Same in both modes.
[EngineTest(ExpectedResult.Pass)]
[Arguments(42)]
[MethodDataSource(typeof(TypeFreeClassRowSources), nameof(TypeFreeClassRowSources.FortyThree))]
public class TypeFreeClassRowBesideOtherSource<T>(int number)
{
    [Test]
    [Arguments(1)]
    public async Task Run(T value)
    {
        await Assert.That(number is 42 or 43).IsTrue();
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That((object?)value).IsEqualTo(1);
    }
}

// A method source that infers no class type argument runs on the instantiation the method row infers, as
// it does with any other class row: C<int> runs Run(1) and Run(2). Same in both modes.
[EngineTest(ExpectedResult.Pass)]
[Arguments(42)]
public class TypeFreeClassRowWithUninferredMethodSource<T>(int number)
{
    [Test]
    [Arguments(1)]
    [MethodDataSource(typeof(TypeFreeClassRowSources), nameof(TypeFreeClassRowSources.Two))]
    public async Task Run(T value)
    {
        await Assert.That(number).IsEqualTo(42);
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That((object?)value is 1 or 2).IsTrue();
    }
}

// A [MethodDataSource] member of the test class infers T from its declared type, as without a class row: C<int>
// runs Run(5), built from the class row (number = 42). Same in both modes.
[EngineTest(ExpectedResult.Pass)]
[Arguments(42)]
public class TypeFreeClassRowWithInferringMethodSource<T>(int number)
{
    public static IEnumerable<int> Rows() => [5];

    [Test]
    [MethodDataSource(nameof(Rows))]
    public async Task Run(T value)
    {
        await Assert.That(number).IsEqualTo(42);
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That((object?)value).IsEqualTo(5);
    }
}

// Beside only a type-free class row, a method row that infers types breaking the class's constraints fails, as
// without a class row: [Arguments(null)] infers object, which is not a struct. [Arguments(1)] runs on C<int>.
// Expected failure on the failing row, so no [EngineTest].
[Arguments(42)]
public class TypeFreeClassRowConstraintViolation<T>(int number) where T : struct
{
    [Test]
    [Arguments(1)]
    [Arguments(null)]
    public async Task Run(T value)
    {
        await Assert.That(number).IsEqualTo(42);
        await Assert.That((object?)value).IsEqualTo(1);
    }
}

// A [MethodDataSource] member of the test class beside a method row that infers T runs on the instantiation the row
// infers, not on one inferred from its own declared type: C<int> runs Run(1) and Run(2), never C<object>. Same in
// both modes.
[EngineTest(ExpectedResult.Pass)]
[Arguments(42)]
public class TypeFreeClassRowWithInferringRowAndMethodSource<T>(int number)
{
    public static IEnumerable<object> Rows() => [2];

    [Test]
    [Arguments(1)]
    [MethodDataSource(nameof(Rows))]
    public async Task Run(T value)
    {
        await Assert.That(number).IsEqualTo(42);
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That((object?)value is 1 or 2).IsTrue();
    }
}

// The engine supplies the CancellationToken, so the row's values bind to the other parameters: T is int, which
// satisfies the struct constraint, and the null goes to object, not to T. Same in both modes.
[EngineTest(ExpectedResult.Pass)]
[Arguments(42)]
public class TypeFreeClassRowWithCancellationToken<T>(int number) where T : struct
{
    [Test]
    [Arguments(1, null)]
    public async Task Run(CancellationToken token, T value, object? other)
    {
        await Assert.That(number).IsEqualTo(42);
        await Assert.That((object)value).IsEqualTo(1);
        await Assert.That(other).IsNull();
    }
}

// A typed data source infers T from its declared type, as without a class row: ClassDataSource<int> runs on C<int>,
// built from the class row (number = 42). Same in both modes.
[EngineTest(ExpectedResult.Pass)]
[Arguments(42)]
public class TypeFreeClassRowWithTypedMethodSource<T>(int number)
{
    [Test]
    [ClassDataSource<int>]
    public async Task Run(T value)
    {
        await Assert.That(number).IsEqualTo(42);
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That((object?)value).IsEqualTo(0);
    }
}

// A typed data source infers T from its declared type even when no method parameter uses T: ClassDataSource<int> runs
// on C<int>, built from the class row (number = 42), as the source generator infers it. Same in both modes.
[EngineTest(ExpectedResult.Pass)]
[Arguments(42)]
public class TypeFreeClassRowWithTypedSourceAndNonGenericParameter<T>(int number)
{
    [Test]
    [ClassDataSource<int>]
    public async Task Run(int value)
    {
        await Assert.That(number).IsEqualTo(42);
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(value).IsEqualTo(0);
    }
}

// Beside only a type-free class row, a parameter attribute that infers T (Matrix<int> implements IInfersType<int>)
// supplies the instantiation, as in the source generator: both matrix values run on C<int>, each instance built from
// the class row (number = 42). Same in both modes.
[EngineTest(ExpectedResult.Pass)]
[Arguments(42)]
public class TypeFreeClassRowWithInferringParameterAttribute<T>(int number)
{
    [Test]
    [MatrixDataSource]
    public async Task Run([Matrix<int>(1, 2)] T value)
    {
        await Assert.That(number).IsEqualTo(42);
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That((object?)value).IsNotNull();
    }
}

// Beside only a type-free class row, a method row whose parameter contains T, not only T itself, still reports the
// types that break the class's constraints: new int[] { 1 } for T[] infers int, which is not a class. Run(["a"])
// runs on C<string>. No [EngineTest]: TUnit.Engine.Tests targets it by name, because it has a failing row.
[Arguments(42)]
public class TypeFreeClassRowArrayConstraintViolation<T>(int number) where T : class
{
    [Test]
    [Arguments(new object[] { new[] { "a" } })]
    [Arguments(new object[] { new[] { 1 } })]
    public async Task Run(T[] values)
    {
        await Assert.That(number).IsEqualTo(42);
        await Assert.That(typeof(T)).IsEqualTo(typeof(string));
        await Assert.That(values.Length).IsEqualTo(1);
    }
}

// A typed data source infers T beside a method row that infers another type, and each runs on its own instantiation:
// [Arguments(1L)] on C<long> and ClassDataSource<int> on C<int>, each built from the class row (number = 42). Same in
// both modes.
[EngineTest(ExpectedResult.Pass)]
[Arguments(42)]
public class TypeFreeClassRowWithInferringRowAndTypedSource<T>(int number)
{
    [Test]
    [Arguments(1L)]
    [ClassDataSource<int>]
    public async Task Run(T value)
    {
        // C<long> runs its literal row alone and C<int> the typed source alone: neither leaks onto the other.
        await Assert.That(number).IsEqualTo(42);
        await Assert.That((object?)value).IsEqualTo(typeof(T) == typeof(long) ? 1L : (object)0);
        await Assert.That(typeof(T) == typeof(long) || typeof(T) == typeof(int)).IsTrue();
    }
}

// Two method data sources, one declaring int rows and one object rows: only Ints() infers a class (C<int>), and Objects()
// says nothing about T, so it joins C<int>. C<int> runs Run(1) and Run(2), and no C<object> runs. Same in both modes.
[EngineTest(ExpectedResult.Pass)]
[Arguments(42)]
public class TypeFreeClassRowWithTwoInferringMethodSources<T>(int number)
{
    [Test]
    [MethodDataSource(nameof(Ints))]
    [MethodDataSource(nameof(Objects))]
    public async Task Run(T value)
    {
        await Assert.That(number).IsEqualTo(42);
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That((object?)value is 1 or 2).IsTrue();
    }

    public static IEnumerable<int> Ints() => [1];

    public static IEnumerable<object> Objects() => [2];
}

// A parameter attribute infers T beside a typed data source that infers another type, and both instantiations run:
// ClassDataSource<long> infers C<long>, which runs only that source (Run(0)), and Matrix<int> infers C<int>, which runs
// every method data source (Run(0), Run(1) and Run(2)), each built from the class row (number = 42), as in the source
// generator. Same in both modes.
[EngineTest(ExpectedResult.Pass)]
[Arguments(42)]
public class TypeFreeClassRowWithTypedSourceAndInferringParameterAttribute<T>(int number)
{
    [Test]
    [ClassDataSource<long>]
    [MatrixDataSource]
    public async Task Run([Matrix<int>(1, 2)] T value)
    {
        await Assert.That(number).IsEqualTo(42);
        await Assert.That(typeof(T)).IsEqualTo(value is long ? typeof(long) : typeof(int));
        await Assert.That((object?)value is 0L or 0 or 1 or 2).IsTrue();
    }
}

// Two typed data sources that infer different types: each instantiation runs only the source that infers it, as in
// the source generator, so C<int> runs ClassDataSource<int> and C<long> runs ClassDataSource<long>. Same in both modes.
[EngineTest(ExpectedResult.Pass)]
[Arguments(42)]
public class TypeFreeClassRowWithTwoTypedSources<T>(int number)
{
    [Test]
    [ClassDataSource<int>]
    [ClassDataSource<long>]
    public async Task Run(T value)
    {
        await Assert.That(number).IsEqualTo(42);
        await Assert.That(value!.GetType()).IsEqualTo(typeof(T));
    }
}

// A class data source that yields no rows supplies no class type argument either, so beside it and a type-free
// class row the method's [MethodDataSource] member still infers T: C<int> runs Run(1), built from the class row
// (number = 42), and the empty source adds a skipped test, as in the source generator. Same in both modes.
[EngineTest(ExpectedResult.Pass)]
[Arguments(42)]
[MethodDataSource(typeof(TypeFreeClassRowSources), nameof(TypeFreeClassRowSources.None), SkipIfEmpty = true)]
public class TypeFreeClassRowBesideEmptySourceWithInferringMethodSource<T>(int number)
{
    public static IEnumerable<int> Rows() => [1];

    [Test]
    [MethodDataSource(nameof(Rows))]
    public async Task Run(T value)
    {
        await Assert.That(number).IsEqualTo(42);
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That((object?)value).IsEqualTo(1);
    }
}

// A type-free class row beside a class data source whose row also goes to no type parameter: that row's long value
// infers no C<long>, so the method's [MethodDataSource] member still infers T, as in the source generator. C<int> runs
// Run(1), built from both class sources (number = 42, then 43). Same in both modes.
[EngineTest(ExpectedResult.Pass)]
[Arguments(42)]
[MethodDataSource(typeof(TypeFreeClassRowSources), nameof(TypeFreeClassRowSources.FortyThreeLong))]
public class TypeFreeClassRowBesideInferringSourceWithInferringMethodSource<T>(long number)
{
    public static IEnumerable<int> Rows() => [1];

    [Test]
    [MethodDataSource(nameof(Rows))]
    public async Task Run(T value)
    {
        await Assert.That(number is 42 or 43).IsTrue();
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That((object?)value).IsEqualTo(1);
    }
}

// With several public constructors, both modes bind the class row to the first one, as reflection's GetConstructors()


// [GenerateGenericTest] does not stop a typed data source from inferring T beside a type-free class row: C<long> comes
// from [GenerateGenericTest] and C<int> from ClassDataSource<int>, each running the source and built from the class row
// (number = 42). Same in both modes; reflection used to run only C<long>.
[EngineTest(ExpectedResult.Pass)]
[GenerateGenericTest(typeof(long))]
[Arguments(42)]
public class TypeFreeClassRowWithGenerateGenericTestAndTypedSource<T>(int number)
{
    [Test]
    [ClassDataSource<int>]
    public async Task Run(T value)
    {
        await Assert.That(number).IsEqualTo(42);
        await Assert.That(typeof(T) == typeof(int) || typeof(T) == typeof(long)).IsTrue();
        await Assert.That(Convert.ToInt64(value)).IsEqualTo(0L);
    }
}

// A [GenerateGenericTest] type that breaks the class's constraints fails, but does not stop a typed data source from
// inferring T beside a type-free class row: C<string> fails the 'struct' constraint, and ClassDataSource<int> still runs
// on C<int>, built from the class row (number = 42). Same in both modes; reflection used to drop C<int>.
// Expected failure on the failing row, so no [EngineTest].
[GenerateGenericTest(typeof(string))]
[Arguments(42)]
public class TypeFreeClassRowWithInvalidGenerateGenericTestAndTypedSource<T>(int number) where T : struct
{
    [Test]
    [ClassDataSource<int>]
    public async Task Run(T value)
    {
        await Assert.That(number).IsEqualTo(42);
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That((object?)value).IsEqualTo(0);
    }
}

// The same with a [MethodDataSource] member of the test class: C<long> from [GenerateGenericTest] and C<int> from the
// member's declared type, each built from the class row (number = 42). Same in both modes.
[EngineTest(ExpectedResult.Pass)]
[GenerateGenericTest(typeof(long))]
[Arguments(42)]
public class TypeFreeClassRowWithGenerateGenericTestAndMethodSource<T>(int number)
{
    public static IEnumerable<int> Values() => [5];

    [Test]
    [MethodDataSource(nameof(Values))]
    public async Task Run(T value)
    {
        await Assert.That(number).IsEqualTo(42);
        await Assert.That(typeof(T) == typeof(int) || typeof(T) == typeof(long)).IsTrue();
        await Assert.That(Convert.ToInt64(value)).IsEqualTo(5L);
    }
}


// A typed data source on a generic method whose type arguments cover the class type parameter and the method's
// (ClassDataSource<int, long> on Run<U>(T, U)) closes both: C<int>.Run<long>, built from the class row (number = 42).
// Same in both modes.
[EngineTest(ExpectedResult.Pass)]
[Arguments(42)]
public class TypeFreeClassRowWithCombinedTypedSource<T>(int number)
{
    [Test]
    [ClassDataSource<int, long>]
    public async Task Run<U>(T value, U other)
    {
        await Assert.That(number).IsEqualTo(42);
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(typeof(U)).IsEqualTo(typeof(long));
    }
}

public static class TypeFreeClassRowSources
{
    public static IEnumerable<int> None() => [];

    public static IEnumerable<int> FortyThree() => [43];

    public static IEnumerable<int> Two() => [2];

    public static IEnumerable<long> FortyThreeLong() => [43L];
}

// Codex P1: two typed sources whose class type is the same but method type differs. Expected C<int>.Run<long> and
// C<int>.Run<short>, 2 tests, each built from the class row (number = 42). Same in both modes.
[EngineTest(ExpectedResult.Pass)]
[Arguments(42)]
public class TypeFreeClassRowWithTwoCombinedTypedSources<T>(int number)
{
    [Test]
    [ClassDataSource<int, long>]
    [ClassDataSource<int, short>]
    public async Task Run<U>(T value, U other)
    {
        await Assert.That(number).IsEqualTo(42);
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(typeof(U) == typeof(long) || typeof(U) == typeof(short)).IsTrue();
    }
}
