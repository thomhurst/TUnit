using TUnit.Core.Helpers;
using TUnit.Inference;

namespace TUnit.UnitTests;

/// <summary>
/// The shared unification rules (<see cref="GenericTypeUnifier"/>) through the reflection adapter. The generator
/// and analyzers run the same algorithm through RoslynTypeModel; TUnit.SourceGenerator.IncrementalTests pins the
/// same cases there so both adapters infer identical types.
/// </summary>
public class GenericTypeUnifierTests
{
    private sealed class Shapes<T, U>
    {
        public sealed class Inner<V>;
    }

    private interface IRow<A, B, C>;
    private sealed class Partial : IRow<List<int>, string, int>;
    private sealed class Ambiguous : IRow<int, string, int>, IRow<long, string, int>;
    private sealed class Agreeing : IRow<int, string, int>, IRow<int, string, long>;

    private struct Value;

    private interface ITag<TTag>;

    private sealed class TwoTags : ITag<int>, ITag<string>;

    private sealed class ValueShapes<S> where S : struct;

    private static readonly Type[] TypeParameters = typeof(Shapes<,>).GetGenericArguments();
    private static readonly Type T = TypeParameters[0];
    private static readonly Type U = TypeParameters[1];

    private static Dictionary<Type, Type>? Infer(params (Type Parameter, Type? Argument)[] pairs)
    {
        var model = ReflectionTypeModel.Instance;
        var bindings = new GenericTypeUnifier.Bindings<Type>(model.Comparer);
        foreach (var (parameter, argument) in pairs)
        {
            if (!GenericTypeUnifier.TryUnify(model, parameter, argument, bindings))
            {
                return null;
            }
        }

        return GenericTypeUnifier.TryResolve(model, bindings, out var resolved) ? resolved : null;
    }

    [Test]
    public async Task Bare_Parameter_Takes_The_Value_Type()
    {
        var resolved = Infer((T, typeof(int)));
        await Assert.That(resolved![T]).IsEqualTo(typeof(int));
    }

    [Test]
    [Arguments(typeof(int), typeof(long), typeof(long))]
    [Arguments(typeof(long), typeof(int), typeof(long))]
    [Arguments(typeof(byte), typeof(short), typeof(short))]
    [Arguments(typeof(string), typeof(object), typeof(object))]
    [Arguments(typeof(int), typeof(int?), typeof(int?))]
    public async Task Repeated_Parameter_Takes_The_Type_Others_Convert_To(Type first, Type second, Type expected)
    {
        var resolved = Infer((T, first), (T, second));
        await Assert.That(resolved![T]).IsEqualTo(expected);
    }

    [Test]
    [Arguments(typeof(int), typeof(string))]
    [Arguments(typeof(int), typeof(uint))]
    [Arguments(typeof(long), typeof(ulong))]
    [Arguments(typeof(int), typeof(DayOfWeek))]
    public async Task Repeated_Parameter_Without_A_Common_Type_Does_Not_Unify(Type first, Type second)
    {
        await Assert.That(Infer((T, first), (T, second))).IsNull();
    }

    [Test]
    public async Task Exact_Bounds_From_Type_Arguments_Are_Not_Widened()
    {
        var listOfT = typeof(List<>).MakeGenericType(T);

        // List<int> fixes T = int; a short converts to int, a long does not.
        await Assert.That(Infer((listOfT, typeof(List<int>)), (T, typeof(short)))![T]).IsEqualTo(typeof(int));
        await Assert.That(Infer((listOfT, typeof(List<int>)), (T, typeof(long)))).IsNull();
        await Assert.That(Infer((listOfT, typeof(List<int>)), (listOfT, typeof(List<long>)))).IsNull();
    }

    [Test]
    public async Task Tuple_Elements_Keep_The_Tuple_Bound()
    {
        var pair = typeof(ValueTuple<,>).MakeGenericType(T, T);
        // A tuple row's elements are columns converted one by one, so they widen like bare values (#7481)
        await Assert.That(Infer((pair, typeof((int, long))))![T]).IsEqualTo(typeof(long));
        await Assert.That(Infer((pair, typeof((long, int))))![T]).IsEqualTo(typeof(long));
        await Assert.That(Infer((typeof(Tuple<,>).MakeGenericType(T, T), typeof(Tuple<int, long>)))![T]).IsEqualTo(typeof(long));
        // Inside an invariant type argument the tuple's elements are exact
        await Assert.That(Infer((typeof(List<>).MakeGenericType(pair), typeof(List<(int, long)>)))).IsNull();
    }

    [Test]
    public async Task Arrays_Match_Element_And_Rank()
    {
        await Assert.That(Infer((T.MakeArrayType(), typeof(int[])))![T]).IsEqualTo(typeof(int));
        await Assert.That(Infer((T.MakeArrayType().MakeArrayType(), typeof(string[][])))![T]).IsEqualTo(typeof(string));
        await Assert.That(Infer((T.MakeArrayType(), typeof(int[,])))).IsNull();
        await Assert.That(Infer((T.MakeArrayType(), typeof(int)))).IsNull();
        // Array elements are exact bounds.
        await Assert.That(Infer((T.MakeArrayType(), typeof(int[])), (T.MakeArrayType(), typeof(long[])))).IsNull();
    }

    [Test]
    public async Task Failed_Supertype_Restores_Existing_And_New_Bounds()
    {
        var model = ReflectionTypeModel.Instance;
        var bindings = new GenericTypeUnifier.Bindings<Type>(model.Comparer);
        bindings.Add(T, typeof(short));
        var nested = typeof(IEnumerable<>).MakeGenericType(T);
        var parameter = typeof(IRow<,,>).MakeGenericType(nested, U, typeof(string));

        // The nested enumerable adds an exact bound to T and the second column binds U before the last fails.
        await Assert.That(GenericTypeUnifier.TryUnify(model, parameter, typeof(Partial), bindings,
            requireAssignableClosedParts: true)).IsFalse();
        await Assert.That(bindings.Contains(U)).IsFalse();
        await Assert.That(GenericTypeUnifier.TryResolve(model, bindings, out var resolved)).IsTrue();
        await Assert.That(resolved[T]).IsEqualTo(typeof(short));
    }

    [Test]
    public async Task Ambiguous_Supertypes_Restore_The_Original_Bounds()
    {
        var model = ReflectionTypeModel.Instance;
        var bindings = new GenericTypeUnifier.Bindings<Type>(model.Comparer);
        bindings.Add(T, typeof(short));
        var parameter = typeof(IRow<,,>).MakeGenericType(T, U, typeof(int));

        await Assert.That(GenericTypeUnifier.TryUnify(model, parameter, typeof(Ambiguous), bindings)).IsFalse();
        await Assert.That(bindings.Contains(U)).IsFalse();
        await Assert.That(GenericTypeUnifier.TryResolve(model, bindings, out var resolved)).IsTrue();
        await Assert.That(resolved[T]).IsEqualTo(typeof(short));
    }

    [Test]
    public async Task Agreeing_Supertypes_Keep_The_Inferred_Bounds()
    {
        // The closed third column does not constrain inference.
        var parameter = typeof(IRow<,,>).MakeGenericType(T, U, typeof(int));
        var resolved = Infer((T, typeof(short)), (parameter, typeof(Agreeing)));
        await Assert.That(resolved![T]).IsEqualTo(typeof(int));
    }

    [Test]
    public async Task Constructed_Parameters_Match_Through_Supertypes()
    {
        var enumerableOfT = typeof(IEnumerable<>).MakeGenericType(T);
        await Assert.That(Infer((enumerableOfT, typeof(List<int>)))![T]).IsEqualTo(typeof(int));
        await Assert.That(Infer((enumerableOfT, typeof(string[])))![T]).IsEqualTo(typeof(string));
        await Assert.That(Infer((enumerableOfT, typeof(int)))).IsNull();
    }

    [Test]
    public async Task Nullable_Parameter_Accepts_The_Underlying_Value()
    {
        var s = typeof(ValueShapes<>).GetGenericArguments()[0];
        var nullableS = typeof(Nullable<>).MakeGenericType(s);
        await Assert.That(Infer((nullableS, typeof(int)))![s]).IsEqualTo(typeof(int));
        await Assert.That(Infer((nullableS, typeof(int?)))![s]).IsEqualTo(typeof(int));
        await Assert.That(Infer((nullableS, typeof(Value)))![s]).IsEqualTo(typeof(Value));
    }

    [Test]
    public async Task Several_Parameters_And_Nested_Generic_Types()
    {
        var dictionary = typeof(Dictionary<,>).MakeGenericType(T, U);
        var resolved = Infer((dictionary, typeof(Dictionary<string, int>)));
        await Assert.That(resolved![T]).IsEqualTo(typeof(string));
        await Assert.That(resolved[U]).IsEqualTo(typeof(int));

        // Outer<T, U>.Inner<V>: reflection reports the containing type's arguments first.
        var inner = typeof(Shapes<,>.Inner<>);
        var v = inner.GetGenericArguments()[2];
        var nested = Infer((inner, typeof(Shapes<int, string>.Inner<bool>)));
        await Assert.That(nested![inner.GetGenericArguments()[0]]).IsEqualTo(typeof(int));
        await Assert.That(nested[v]).IsEqualTo(typeof(bool));
    }

    [Test]
    public async Task Null_Values_And_Closed_Parameters_Do_Not_Constrain()
    {
        await Assert.That(Infer((T, null))!.Count).IsEqualTo(0);
        await Assert.That(Infer((typeof(string), typeof(int)))!.Count).IsEqualTo(0);

        var model = ReflectionTypeModel.Instance;
        var bindings = new GenericTypeUnifier.Bindings<Type>(model.Comparer);
        await Assert.That(GenericTypeUnifier.TryUnify(model, typeof(string), typeof(int), bindings, requireAssignableClosedParts: true)).IsFalse();
        await Assert.That(GenericTypeUnifier.TryUnify(model, typeof(long), typeof(int), bindings, requireAssignableClosedParts: true)).IsTrue();
    }

    [Test]
    public async Task Only_Target_Parameters_Are_Bound()
    {
        var model = ReflectionTypeModel.Instance;
        var bindings = new GenericTypeUnifier.Bindings<Type>(model.Comparer);
        var dictionary = typeof(Dictionary<,>).MakeGenericType(T, U);

        await Assert.That(GenericTypeUnifier.TryUnify(model, dictionary, typeof(Dictionary<string, int>), bindings, isTarget: t => t == T)).IsTrue();
        await Assert.That(GenericTypeUnifier.TryResolve(model, bindings, out var resolved)).IsTrue();
        await Assert.That(resolved.Count).IsEqualTo(1);
        await Assert.That(resolved[T]).IsEqualTo(typeof(string));
    }

    [Test]
    [Arguments(typeof(char), typeof(ushort), true)]
    [Arguments(typeof(ushort), typeof(char), false)]
    [Arguments(typeof(int), typeof(nint), true)]
    [Arguments(typeof(nint), typeof(long), true)]
    [Arguments(typeof(uint), typeof(nint), false)]
    [Arguments(typeof(ulong), typeof(float), true)]
    [Arguments(typeof(float), typeof(decimal), false)]
    [Arguments(typeof(int), typeof(long?), true)]
    [Arguments(typeof(int?), typeof(long), false)]
    [Arguments(typeof(DayOfWeek), typeof(int), false)]
    [Arguments(typeof(int), typeof(object), true)]
    [Arguments(typeof(int), typeof(IComparable), true)]
    public async Task Implicit_Conversions_Follow_The_CSharp_Rules(Type from, Type to, bool expected)
    {
        await Assert.That(ReflectionTypeModel.Instance.HasImplicitConversion(from, to)).IsEqualTo(expected);
    }

    [Test]
    public async Task Supertypes_That_Disagree_Do_Not_Unify()
    {
        // TwoTags implements ITag<int> and ITag<string>; the result must not depend on enumeration order.
        await Assert.That(Infer((typeof(ITag<>).MakeGenericType(T), typeof(TwoTags)))).IsNull();
    }
}
