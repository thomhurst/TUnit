using TUnit.Core.Helpers;

namespace TUnit.UnitTests;

/// <summary>
/// The constructor fit check generated factories and reflection mode share (ConstructorSelector, CastHelper.MayCast):
/// it passes a constructor over only when the argument binder could never accept the row (#7883 review).
/// </summary>
public class ConstructorSelectionTests
{
    public sealed class Plain;

    // A custom IConvertible converts to any target through its own ToType, as Convert.ChangeType calls it.
    public sealed class CustomConvertible : IConvertible
    {
        public TypeCode GetTypeCode() => TypeCode.Object;
        public object ToType(Type conversionType, IFormatProvider? provider) => new Plain();
        public bool ToBoolean(IFormatProvider? provider) => throw new InvalidCastException();
        public byte ToByte(IFormatProvider? provider) => throw new InvalidCastException();
        public char ToChar(IFormatProvider? provider) => throw new InvalidCastException();
        public DateTime ToDateTime(IFormatProvider? provider) => throw new InvalidCastException();
        public decimal ToDecimal(IFormatProvider? provider) => throw new InvalidCastException();
        public double ToDouble(IFormatProvider? provider) => throw new InvalidCastException();
        public short ToInt16(IFormatProvider? provider) => throw new InvalidCastException();
        public int ToInt32(IFormatProvider? provider) => throw new InvalidCastException();
        public long ToInt64(IFormatProvider? provider) => throw new InvalidCastException();
        public sbyte ToSByte(IFormatProvider? provider) => throw new InvalidCastException();
        public float ToSingle(IFormatProvider? provider) => throw new InvalidCastException();
        public string ToString(IFormatProvider? provider) => "custom";
        public ushort ToUInt16(IFormatProvider? provider) => throw new InvalidCastException();
        public uint ToUInt32(IFormatProvider? provider) => throw new InvalidCastException();
        public ulong ToUInt64(IFormatProvider? provider) => throw new InvalidCastException();
    }

    [Test]
    [Arguments(typeof(string[]), typeof(int[]), true)]
    [Arguments(typeof(int[]), typeof(long[]), true)]
    [Arguments(typeof(List<int>), typeof(int), true)]
    [Arguments(typeof(string), typeof(Guid), true)]
    [Arguments(typeof(string), typeof(int), true)]
    [Arguments(typeof(string), typeof(Plain), false)]
    [Arguments(typeof(Plain), typeof(int), false)]
    [Arguments(typeof(long), typeof(int), true)]
    [Arguments(typeof(int), typeof(DayOfWeek), true)]
    [Arguments(typeof(object[]), typeof(Plain[]), true)]
    [Arguments(typeof(CustomConvertible), typeof(Plain), true)]
    [Arguments(typeof(int?), typeof(short), true)]
    [Arguments(typeof((int, string)), typeof((long, string)), true)]
    [Arguments(typeof((int, string)), typeof((Plain, string)), false)]
    public async Task MayCast_Follows_The_Binder(Type from, Type to, bool expected)
    {
        await Assert.That(CastHelper.MayCast(from, to)).IsEqualTo(expected);
    }

    [Test]
    public async Task Exact_Pass_Accepts_Only_Implicit_Conversions()
    {
        await Assert.That(ConstructorSelector.Fits([1, "2"], 2, false, exact: true, typeof(int), typeof(int))).IsFalse();
        await Assert.That(ConstructorSelector.Fits([1, "2"], 2, false, exact: false, typeof(int), typeof(int))).IsTrue();
        await Assert.That(ConstructorSelector.Fits([1, "2"], 2, false, exact: true, typeof(int), typeof(string))).IsTrue();
    }

    [Test]
    public async Task Trailing_Collections_Take_Loose_Values()
    {
        await Assert.That(ConstructorSelector.Fits([1, 2], 0, true, exact: true, typeof(IEnumerable<int>))).IsTrue();
        await Assert.That(ConstructorSelector.Fits([new[] { 1 }, new[] { 2 }], 0, true, exact: true, typeof(int[][]))).IsTrue();
        await Assert.That(ConstructorSelector.Fits([new[] { 1 }], 0, true, exact: true, typeof(int[]))).IsTrue();
    }

    [Test]
    public async Task Retained_Tuples_Are_Described_By_Their_Payload()
    {
        var retained = new TupleArgument(typeof((int, int)), [1, 2]);
        await Assert.That(ConstructorSelector.Fits([retained], 1, false, exact: true, typeof((int, int)))).IsTrue();
    }

    [Test]
    public async Task A_Whole_Collection_Value_Fits_A_Params_Collection()
    {
        await Assert.That(ConstructorSelector.Fits([new List<int> { 1, 2 }], 0, true, exact: true, typeof(IEnumerable<int>))).IsTrue();
        // A single array that is not the params array type is one element of it.
        await Assert.That(ConstructorSelector.Fits([1, new[] { 2 }], 1, true, exact: true, typeof(int), typeof(object[]))).IsTrue();
    }

    public static IEnumerable<Func<(object Value, Type Target)>> BinderConversions()
    {
        yield return () => (1, typeof(long));
        yield return () => (1L, typeof(int));
        yield return () => (1.5m, typeof(int));
        yield return () => ("42", typeof(int));
        yield return () => ("2026-01-02", typeof(DateTime));
        yield return () => (Guid.Empty.ToString(), typeof(Guid));
        yield return () => (1, typeof(DayOfWeek));
        yield return () => (DayOfWeek.Monday, typeof(int));
        yield return () => (new[] { "1", "2" }, typeof(int[]));
        yield return () => (new[] { 1 }, typeof(long[]));
        yield return () => (new object[] { new Plain() }, typeof(Plain[]));
        yield return () => (new List<int> { 7 }, typeof(int));
        yield return () => ((int?)3, typeof(short));
        yield return () => (new CustomConvertible(), typeof(Plain));
        yield return () => ((object)5, typeof(int));
        yield return () => ("text", typeof(string));
    }

    // MayCast mirrors CastHelper.Cast by hand. Whenever Cast converts a value, MayCast must accept its type, or
    // constructor selection would pass over a constructor the binder can bind (Claude review of #7883).
    [Test]
    [MethodDataSource(nameof(BinderConversions))]
    public async Task MayCast_Accepts_Every_Conversion_Cast_Performs(object value, Type target)
    {
        var converted = CastHelper.Cast(target, value);
        await Assert.That(converted is not null && (Nullable.GetUnderlyingType(target) ?? target).IsInstanceOfType(converted)).IsTrue();
        await Assert.That(CastHelper.MayCast(value.GetType(), target)).IsTrue();
    }
}
