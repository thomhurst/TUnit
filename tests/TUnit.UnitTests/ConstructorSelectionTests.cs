using TUnit.Core.Helpers;

namespace TUnit.UnitTests;

/// <summary>
/// The constructor fit check generated factories and reflection mode share (ConstructorSelector, CastHelper.MayCast):
/// it passes a constructor over only when the argument binder could never accept the row (#7883 review).
/// </summary>
public class ConstructorSelectionTests
{
    public sealed class Plain;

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
}
