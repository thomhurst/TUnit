using Microsoft.CodeAnalysis;
using TUnit.Analyzers.Extensions;
using TUnit.Inference;

namespace TUnit.SourceGenerator.IncrementalTests;

/// <summary>
/// The shared unification rules through the Roslyn adapter used by the generator and analyzers. TUnit.UnitTests'
/// GenericTypeUnifierTests runs the same cases through the reflection adapter; keep the two in step so both
/// discovery modes and TUnit0001 infer identical types.
/// </summary>
public class GenericTypeUnifierTests
{
    private const string Source = """
        namespace Probe;
        public sealed class Shapes<T, U> { public sealed class Inner<V> { } }
        public sealed class ValueShapes<S> where S : struct { }
        public interface IRow<A, B, C> { }
        public sealed class Partial : IRow<System.Collections.Generic.List<int>, string, int> { }
        public sealed class Ambiguous : IRow<int, string, int>, IRow<long, string, int> { }
        public sealed class Agreeing : IRow<int, string, int>, IRow<int, string, long> { }
        public struct Value { }
        public sealed class Token { public static implicit operator Token(string value) => new(); }
        public sealed class Plain { }
        public sealed class Left { public static implicit operator Left(Right value) => new(); }
        public sealed class Right { public static implicit operator Right(Left value) => new(); }
        """;

    private static readonly Compilation Compilation = Fixture.CreateLibrary(Source);
    private static readonly RoslynTypeModel Model = new(Compilation);
    private static readonly INamedTypeSymbol ShapesType = Compilation.GetTypeByMetadataName("Probe.Shapes`2")!;
    private static readonly ITypeSymbol T = ShapesType.TypeParameters[0];
    private static readonly ITypeSymbol U = ShapesType.TypeParameters[1];

    private static ITypeSymbol Special(SpecialType type) => Compilation.GetSpecialType(type);
    private static ITypeSymbol Int => Special(SpecialType.System_Int32);
    private static ITypeSymbol Long => Special(SpecialType.System_Int64);
    private static ITypeSymbol Short => Special(SpecialType.System_Int16);
    private static ITypeSymbol Str => Special(SpecialType.System_String);

    private static INamedTypeSymbol Generic(string metadataName, params ITypeSymbol[] arguments)
        => Compilation.GetTypeByMetadataName(metadataName)!.Construct(arguments);

    private static IArrayTypeSymbol Array(ITypeSymbol element, int rank = 1) => Compilation.CreateArrayTypeSymbol(element, rank);

    private static Dictionary<ITypeSymbol, ITypeSymbol>? Infer(params (ITypeSymbol Parameter, ITypeSymbol? Argument)[] pairs)
    {
        var bindings = new GenericTypeUnifier.Bindings<ITypeSymbol>(Model.Comparer);
        foreach (var (parameter, argument) in pairs)
        {
            if (!GenericTypeUnifier.TryUnify(Model, parameter, argument, bindings))
            {
                return null;
            }
        }

        return GenericTypeUnifier.TryResolve(Model, bindings, out var resolved) ? resolved : null;
    }

    private static async Task AssertType(ITypeSymbol? actual, ITypeSymbol expected)
        => await Assert.That(SymbolEqualityComparer.Default.Equals(actual, expected)).IsTrue();

    [Test]
    [Arguments(SpecialType.System_Int32, SpecialType.System_Int64, SpecialType.System_Int64)]
    [Arguments(SpecialType.System_Int64, SpecialType.System_Int32, SpecialType.System_Int64)]
    [Arguments(SpecialType.System_Byte, SpecialType.System_Int16, SpecialType.System_Int16)]
    [Arguments(SpecialType.System_String, SpecialType.System_Object, SpecialType.System_Object)]
    public async Task Repeated_Parameter_Takes_The_Type_Others_Convert_To(SpecialType first, SpecialType second, SpecialType expected)
    {
        await AssertType(Infer((T, Special(first)), (T, Special(second)))![T], Special(expected));
    }

    [Test]
    public async Task Repeated_Parameter_Accepts_A_Nullable_Common_Type()
    {
        var nullableInt = Generic("System.Nullable`1", Int);
        await AssertType(Infer((T, Int), (T, nullableInt))![T], nullableInt);
    }

    [Test]
    [Arguments(SpecialType.System_Int32, SpecialType.System_String)]
    [Arguments(SpecialType.System_Int32, SpecialType.System_UInt32)]
    [Arguments(SpecialType.System_Int64, SpecialType.System_UInt64)]
    public async Task Repeated_Parameter_Without_A_Common_Type_Does_Not_Unify(SpecialType first, SpecialType second)
    {
        await Assert.That(Infer((T, Special(first)), (T, Special(second)))).IsNull();
    }

    [Test]
    public async Task Enums_Do_Not_Widen()
    {
        var dayOfWeek = Compilation.GetTypeByMetadataName("System.DayOfWeek")!;
        await Assert.That(Infer((T, Int), (T, dayOfWeek))).IsNull();
        await Assert.That(Model.HasImplicitConversion(dayOfWeek, Int)).IsFalse();
    }

    [Test]
    public async Task Exact_Bounds_From_Type_Arguments_Are_Not_Widened()
    {
        var listOfT = Generic("System.Collections.Generic.List`1", T);

        await AssertType(Infer((listOfT, Generic("System.Collections.Generic.List`1", Int)), (T, Short))![T], Int);
        await Assert.That(Infer((listOfT, Generic("System.Collections.Generic.List`1", Int)), (T, Long))).IsNull();
        await Assert.That(Infer((listOfT, Generic("System.Collections.Generic.List`1", Int)), (listOfT, Generic("System.Collections.Generic.List`1", Long)))).IsNull();
    }

    [Test]
    public async Task Tuple_Elements_Keep_The_Tuple_Bound()
    {
        var pair = Generic("System.ValueTuple`2", T, T);
        await AssertType(Infer((pair, Generic("System.ValueTuple`2", Int, Long)))![T], Long);
        await AssertType(Infer((pair, Generic("System.ValueTuple`2", Long, Int)))![T], Long);
        await AssertType(Infer((Generic("System.Tuple`2", T, T), Generic("System.Tuple`2", Int, Long)))![T], Long);
        await Assert.That(Infer((Generic("System.Collections.Generic.List`1", pair),
            Generic("System.Collections.Generic.List`1", Generic("System.ValueTuple`2", Int, Long))))).IsNull();
    }

    [Test]
    public async Task Arrays_Match_Element_And_Rank()
    {
        await AssertType(Infer((Array(T), Array(Int)))![T], Int);
        await AssertType(Infer((Array(Array(T)), Array(Array(Str))))![T], Str);
        await Assert.That(Infer((Array(T), Array(Int, 2)))).IsNull();
        await Assert.That(Infer((Array(T), Int))).IsNull();
        await Assert.That(Infer((Array(T), Array(Int)), (Array(T), Array(Long)))).IsNull();
    }

    [Test]
    public async Task Failed_Supertype_Restores_Existing_And_New_Bounds()
    {
        var bindings = new GenericTypeUnifier.Bindings<ITypeSymbol>(Model.Comparer);
        bindings.Add(T, Short);
        var nested = Generic("System.Collections.Generic.IEnumerable`1", T);
        var parameter = Generic("Probe.IRow`3", nested, U, Str);

        // The nested enumerable adds an exact bound to T and the second column binds U before the last fails.
        await Assert.That(GenericTypeUnifier.TryUnify(Model, parameter, Compilation.GetTypeByMetadataName("Probe.Partial")!, bindings,
            requireAssignableClosedParts: true)).IsFalse();
        await Assert.That(bindings.Contains(U)).IsFalse();
        await Assert.That(GenericTypeUnifier.TryResolve(Model, bindings, out var resolved)).IsTrue();
        await AssertType(resolved[T], Short);
    }

    [Test]
    public async Task Ambiguous_Supertypes_Restore_The_Original_Bounds()
    {
        var bindings = new GenericTypeUnifier.Bindings<ITypeSymbol>(Model.Comparer);
        bindings.Add(T, Short);
        var parameter = Generic("Probe.IRow`3", T, U, Int);

        await Assert.That(GenericTypeUnifier.TryUnify(Model, parameter, Compilation.GetTypeByMetadataName("Probe.Ambiguous")!, bindings)).IsFalse();
        await Assert.That(bindings.Contains(U)).IsFalse();
        await Assert.That(GenericTypeUnifier.TryResolve(Model, bindings, out var resolved)).IsTrue();
        await AssertType(resolved[T], Short);
    }

    [Test]
    public async Task Agreeing_Supertypes_Keep_The_Inferred_Bounds()
    {
        // The closed third column does not constrain inference.
        var parameter = Generic("Probe.IRow`3", T, U, Int);
        var resolved = Infer((T, Short), (parameter, Compilation.GetTypeByMetadataName("Probe.Agreeing")!));
        await AssertType(resolved![T], Int);
    }

    [Test]
    public async Task Constructed_Parameters_Match_Through_Supertypes()
    {
        var enumerableOfT = Generic("System.Collections.Generic.IEnumerable`1", T);
        await AssertType(Infer((enumerableOfT, Generic("System.Collections.Generic.List`1", Int)))![T], Int);
        await AssertType(Infer((enumerableOfT, Array(Str)))![T], Str);
        await Assert.That(Infer((enumerableOfT, Int))).IsNull();
    }

    [Test]
    public async Task Nullable_Parameter_Accepts_The_Underlying_Value()
    {
        var s = Compilation.GetTypeByMetadataName("Probe.ValueShapes`1")!.TypeParameters[0];
        var nullableS = Generic("System.Nullable`1", s);
        var value = Compilation.GetTypeByMetadataName("Probe.Value")!;
        await AssertType(Infer((nullableS, Int))![s], Int);
        await AssertType(Infer((nullableS, Generic("System.Nullable`1", Int)))![s], Int);
        await AssertType(Infer((nullableS, value))![s], value);
    }

    [Test]
    public async Task Several_Parameters_And_Nested_Generic_Types()
    {
        var resolved = Infer((Generic("System.Collections.Generic.Dictionary`2", T, U), Generic("System.Collections.Generic.Dictionary`2", Str, Int)));
        await AssertType(resolved![T], Str);
        await AssertType(resolved[U], Int);

        // Shapes<T, U>.Inner<V>: containing type arguments come first, as in reflection.
        var inner = ShapesType.GetTypeMembers("Inner").Single();
        var closedInner = ShapesType.Construct(Int, Str).GetTypeMembers("Inner").Single().Construct(Special(SpecialType.System_Boolean));
        var nested = Infer((inner, closedInner));
        await AssertType(nested![T], Int);
        await AssertType(nested[inner.TypeParameters[0]], Special(SpecialType.System_Boolean));
    }

    [Test]
    public async Task Null_Values_And_Closed_Parameters_Do_Not_Constrain()
    {
        await Assert.That(Infer((T, null))!.Count).IsEqualTo(0);
        await Assert.That(Infer((Str, Int))!.Count).IsEqualTo(0);

        var bindings = new GenericTypeUnifier.Bindings<ITypeSymbol>(Model.Comparer);
        await Assert.That(GenericTypeUnifier.TryUnify(Model, Str, Int, bindings, requireAssignableClosedParts: true)).IsFalse();
        await Assert.That(GenericTypeUnifier.TryUnify(Model, Long, Int, bindings, requireAssignableClosedParts: true)).IsTrue();
    }

    [Test]
    public async Task Tuple_Conversions_Are_Not_Implicit_At_Run_Time()
    {
        var intPair = Generic("System.ValueTuple`2", Int, Int);
        var longPair = Generic("System.ValueTuple`2", Long, Long);
        await Assert.That(Model.HasImplicitConversion(intPair, longPair)).IsFalse();
        await Assert.That(Model.HasImplicitConversion(intPair, Special(SpecialType.System_Object))).IsTrue();
    }

    [Test]
    [Arguments(SpecialType.System_Char, SpecialType.System_UInt16, true)]
    [Arguments(SpecialType.System_UInt16, SpecialType.System_Char, false)]
    [Arguments(SpecialType.System_Int32, SpecialType.System_IntPtr, true)]
    [Arguments(SpecialType.System_IntPtr, SpecialType.System_Int64, true)]
    [Arguments(SpecialType.System_UInt32, SpecialType.System_IntPtr, false)]
    [Arguments(SpecialType.System_UInt64, SpecialType.System_Single, true)]
    [Arguments(SpecialType.System_Single, SpecialType.System_Decimal, false)]
    [Arguments(SpecialType.System_Int32, SpecialType.System_Object, true)]
    public async Task Implicit_Conversions_Follow_The_CSharp_Rules(SpecialType from, SpecialType to, bool expected)
    {
        await Assert.That(Model.HasImplicitConversion(Special(from), Special(to))).IsEqualTo(expected);
    }

    // Candidates that convert to each other give no single common type, in either order (#7883 review).
    [Test]
    public async Task Mutually_Convertible_Candidates_Are_Ambiguous()
    {
        var left = Compilation.GetTypeByMetadataName("Probe.Left")!;
        var right = Compilation.GetTypeByMetadataName("Probe.Right")!;
        await Assert.That(GenericTypeUnifier.BestCommonType<ITypeSymbol>(Model, [left, right])).IsNull();
        await Assert.That(GenericTypeUnifier.BestCommonType<ITypeSymbol>(Model, [right, left])).IsNull();
        await Assert.That(GenericTypeUnifier.BestCommonType<ITypeSymbol>(Model, [left, left])).IsNotNull();
    }
}
