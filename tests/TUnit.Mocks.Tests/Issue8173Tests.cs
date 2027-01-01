using TUnit.Mocks.Arguments;
using TUnit.Mocks.SharedMocks.Net9TargetLib;

namespace TUnit.Mocks.Tests;

public interface INet9LocalScanner
{
    int Scan(ReadOnlySpan<char> text);
}

/// <summary>
/// A net9.0 project resolves the net8.0 TUnit.Mocks asset, which has no <c>RefStructArg&lt;T&gt;</c>, so the
/// mocks generated there must not use it (#8173). Building the referenced net9.0 assembly covers that; these
/// tests run its mocks and supply the missing overloads while reusing its surface.
/// </summary>
public class Issue8173Tests
{
    [Test]
    public async Task Mocks_Generated_In_A_Net9_Assembly_Work()
    {
        var (parsed, missed, consumed) = Net9Mocks.Run();

        await Assert.That(parsed).IsEqualTo(8);
        await Assert.That(missed).IsEqualTo(0);
        await Assert.That(consumed).IsEqualTo(6);
    }

    [Test]
    public async Task Setups_Of_A_Net9_Surface_Are_Not_Ambiguous()
    {
        var mock = Mock.Of<INet9Parser>();
        mock.Name().Returns("net9");
        mock.Parse().Returns(7);
        mock.ParseAt(2).Returns(8);

        await AssertImplementedHere(mock.Object);
        await Assert.That(mock.Object.Name()).IsEqualTo("net9");
        await Assert.That(mock.Object.Parse("text")).IsEqualTo(7);
        await Assert.That(mock.Object.ParseAt(2, "text")).IsEqualTo(8);
        await Assert.That(mock.Object.ParseAt(3, "text")).IsEqualTo(0);
        await Assert.That(mock.Invocations.Count).IsEqualTo(4);
    }

    [Test]
    public async Task Ref_Struct_Matcher_Overloads_Are_Supplied_For_A_Net9_Surface()
    {
        var any = RefStructArg<ReadOnlySpan<char>>.Any;
        var mock = Mock.Of<INet9Parser>();
        mock.Parse(any).Returns(7);
        mock.ParseAt(offset => offset > 1, any).Returns((int offset) => offset * 10);

        await Assert.That(mock.Object.Parse("text")).IsEqualTo(7);
        await Assert.That(mock.Object.ParseAt(2, "text")).IsEqualTo(20);
        await Assert.That(mock.Object.ParseAt(1, "text")).IsEqualTo(0);
        mock.Parse(any).WasCalled(Times.Once);
    }

    [Test]
    public async Task Ref_Struct_Matcher_Overloads_Are_Supplied_For_A_Net9_Generic_Surface()
    {
        var any = RefStructArg<ReadOnlySpan<char>>.Any;
        var mock = Mock.Of<INet9Converter<int>>();
        mock.Convert(1, any).Returns(7);
        mock.Map<string>(2, any).Returns("two");

        await AssertImplementedHere(mock.Object);
        await Assert.That(mock.Object.Convert(1, "x")).IsEqualTo(7);
        await Assert.That(mock.Object.Map<string>(2, "x")).IsEqualTo("two");
    }

    [Test]
    public async Task Ref_Struct_Type_Parameter_Of_A_Net9_Surface_Can_Be_Set_Up()
    {
        var mock = Mock.Of<INet9Consumer>();
        mock.Consume<int>(1).Returns(6);

        await AssertImplementedHere(mock.Object);
        await Assert.That(mock.Object.Consume(1, 42)).IsEqualTo(6);
        await Assert.That(mock.Object.Consume(2, 42)).IsEqualTo(0);
    }

    [Test]
    public async Task Combo_Keeps_Each_Surfaces_Matcher_Layout()
    {
        // The primary's reused surface has no slot for the span; the pair surface emitted here has.
        var any = RefStructArg<ReadOnlySpan<char>>.Any;
        var net9Primary = Mock.Of<INet9Parser, INet9LocalScanner>();
        net9Primary.ParseAt(1).Returns(1);
        net9Primary.Scan(any).Returns(2);

        await Assert.That(net9Primary.Object.ParseAt(1, "x")).IsEqualTo(1);
        await Assert.That(((INet9LocalScanner)net9Primary.Object).Scan("x")).IsEqualTo(2);

        var net9Secondary = Mock.Of<INet9LocalScanner, INet9Parser>();
        net9Secondary.Scan(any).Returns(3);
        net9Secondary.ParseAt(1, any).Returns(4);

        await Assert.That(net9Secondary.Object.Scan("x")).IsEqualTo(3);
        await Assert.That(((INet9Parser)net9Secondary.Object).ParseAt(1, "x")).IsEqualTo(4);
    }

    /// <summary>
    /// The referenced assembly registers factories for these types too. Its own implementation
    /// always agrees with its surface, so a test that got one would pass without covering reuse.
    /// </summary>
    private static async Task AssertImplementedHere(object mock)
        => await Assert.That(mock.GetType().Assembly).IsEqualTo(typeof(Issue8173Tests).Assembly);
}
