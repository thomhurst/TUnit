using TUnit.Core.Helpers;

namespace TUnit.UnitTests;

/// <summary>
/// Array argument conversion must convert every element, or fail clearly.
/// A nested collection is not a scalar element (issue #8268).
/// Reflection discovery binds arrays through <see cref="CastHelper.Cast(Type, object)"/>;
/// source-generated binders use <see cref="CastHelper.ToTrailingArray{T}"/>.
/// </summary>
public class CastHelperArrayConversionTests
{
    [Test]
    public async Task Cast_Converts_Every_Compatible_Array_Element()
    {
        var converted = (int[]?)CastHelper.Cast(typeof(int[]), new object[] { 1, 2, 3 });

        await Assert.That(converted).IsEquivalentTo(new[] { 1, 2, 3 });
    }

    [Test]
    public async Task ToTrailingArray_Converts_Every_Compatible_Array_Element()
    {
        var converted = CastHelper.ToTrailingArray<int>(new object[] { "1", "2", "3" });

        await Assert.That(converted).IsEquivalentTo(new[] { 1, 2, 3 });
    }

    [Test]
    public async Task Cast_ObjectArray_Containing_List_To_IntArray_Fails()
    {
        object argument = new object[] { new List<int> { 1, 2, 3 } };

        var failure = await Assert.That(() => CastHelper.Cast(typeof(int[]), argument))
            .Throws<InvalidCastException>();

        await Assert.That(failure!.Message).Contains("List");
    }

    [Test]
    public async Task ToTrailingArray_ObjectArray_Containing_List_Fails()
    {
        object argument = new object[] { new List<int> { 1, 2, 3 } };

        var failure = await Assert.That(() => CastHelper.ToTrailingArray<int>(argument))
            .Throws<InvalidCastException>();

        await Assert.That(failure!.Message).Contains("List");
    }

    [Test]
    public async Task Cast_ObjectArray_Containing_Single_Item_List_To_IntArray_Fails()
    {
        object argument = new object[] { new List<int> { 1 } };

        await Assert.That(() => CastHelper.Cast(typeof(int[]), argument))
            .Throws<InvalidCastException>();
    }

    [Test]
    public async Task Cast_Still_Unwraps_A_Whole_Enumerable_Argument_To_A_Scalar()
    {
        var converted = CastHelper.Cast(typeof(int), new List<int> { 1, 2, 3 });

        await Assert.That(converted).IsEqualTo(1);
    }
}
