using TUnit.Core.Helpers;
using TUnit.Inference;

namespace TUnit.UnitTests;

/// <summary>
/// The shared declared-row reading (<see cref="DeclaredRowInference"/>) through the reflection adapter. The generator
/// runs the same code through RoslynTypeModel; the TUnit.TestProject fixtures under Bugs/_7224 and Bugs/_7597 pin both
/// modes end to end (#7224, #7597).
/// </summary>
public class DeclaredRowInferenceTests
{
    private sealed class Shapes<T>
    {
        public static void Single(T value) { }
        public static void Pair(T first, T second) { }
        public static void LabelThenValue(string label, T value) { }
        public static void Params(params T[] values) { }
        public static void FirstThenArrays(T first, IEnumerable<T>[] rest) { }
        public static void OptionalSecond(string label, T value = default!) { }
        public static void WholeTuple(Tuple<T> value) { }
        public static void Enumerable(IEnumerable<T> values) { }
    }

    private static readonly Type T = typeof(Shapes<>).GetGenericArguments()[0];

    private static Type? Infer(string method, Type rowType, bool wrapperRemoved = false, bool spreadsReferenceArray = false)
    {
        var parameters = typeof(Shapes<>).GetMethod(method)!.GetParameters();
        var inferred = DeclaredRowInference.Infer(ReflectionTypeModel.Instance,
            TUnit.Engine.Discovery.ReflectionGenericTypeResolver.DescribeDataParameters(parameters),
            new DeclaredRowInference.DeclaredRow<Type>(rowType, wrapperRemoved, spreadsReferenceArray), [T],
            static type => type == typeof(object) || type.ContainsGenericParameters);
        return DeclaredRowInference.IsComplete(inferred) ? inferred![0] : null;
    }

    [Test]
    public async Task Scalar_Row_Binds_To_The_First_Parameter()
        => await Assert.That(Infer(nameof(Shapes<int>.Single), typeof(int))).IsEqualTo(typeof(int));

    [Test]
    public async Task Tuple_Row_Spreads_Across_Parameters()
        => await Assert.That(Infer(nameof(Shapes<int>.LabelThenValue), typeof((string, int)))).IsEqualTo(typeof(int));

    [Test]
    public async Task Tuple_Row_Stays_Whole_For_A_Sole_Tuple_Parameter()
        => await Assert.That(Infer(nameof(Shapes<int>.WholeTuple), typeof(Tuple<int>))).IsEqualTo(typeof(int));

    [Test]
    public async Task Bare_Singleton_Tuple_Exposes_Its_TestDataRow()
        => await Assert.That(Infer(nameof(Shapes<int>.Single), typeof(ValueTuple<TestDataRow<int>>))).IsEqualTo(typeof(int));

    [Test]
    public async Task Singleton_Tuple_Inside_A_Removed_Wrapper_Reaches_The_Test_As_Is()
        => await Assert.That(Infer(nameof(Shapes<int>.Single), typeof(ValueTuple<TestDataRow<int>>), wrapperRemoved: true))
            .IsEqualTo(typeof(TestDataRow<int>));

    [Test]
    public async Task Declared_Object_Infers_Nothing()
        => await Assert.That(Infer(nameof(Shapes<int>.Single), typeof(object))).IsNull();

    [Test]
    public async Task Supertype_Binds_A_Constructed_Parameter()
        => await Assert.That(Infer(nameof(Shapes<int>.Enumerable), typeof(List<int>))).IsEqualTo(typeof(int));

    [Test]
    [Arguments(nameof(Shapes<int>.Pair))]
    [Arguments(nameof(Shapes<int>.LabelThenValue))]
    [Arguments(nameof(Shapes<int>.Params))]
    [Arguments(nameof(Shapes<int>.FirstThenArrays))]
    [Arguments(nameof(Shapes<int>.OptionalSecond))]
    public async Task Spread_Reference_Array_Infers_Its_Element_Type(string method)
    {
        // A TestDataRow<string[]> spreads into an unknown number of strings: each length the parameters accept is a
        // reading, and loose values bind to a trailing collection as elements, never as the whole collection.
        await Assert.That(Infer(method, typeof(string), wrapperRemoved: true, spreadsReferenceArray: true)).IsEqualTo(typeof(string));
    }

    [Test]
    public async Task Spread_Reference_Array_Selects_A_Constructor_Through_Its_Required_Parameters_Only()
    {
        // (T first, T[] rest) on a class with explicit types: the required prefix infers T, the optional tail does not.
        var constructors = new[]
        {
            TUnit.Engine.Discovery.ReflectionGenericTypeResolver.DescribeDataParameters(
                typeof(Shapes<>).GetMethod(nameof(Shapes<int>.OptionalSecond))!.GetParameters())
        };
        var result = DeclaredRowInference.Select(ReflectionTypeModel.Instance, constructors,
            new DeclaredRowInference.DeclaredRow<Type>(typeof(string), wrapperRemoved: true, spreadsReferenceArray: true), [T],
            static type => type == typeof(object));
        await Assert.That(result.ConstructorIndex).IsEqualTo(0);
        await Assert.That(result.IsComplete).IsFalse();
    }
}
