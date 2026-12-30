using TUnit.Mocks.Exceptions;
using NumberSurface = TUnit.Mocks.Generated.TUnit_Mocks_Tests_SlotBlocked__TUnit_Mocks_Tests_ISlotNumber_MockMemberExtensions;
using SequenceSurface = TUnit.Mocks.Generated.TUnit_Mocks_Tests_ISlotRoot__TUnit_Mocks_Tests_ISlotSequence_MockMemberExtensions;
using NumbersSurface = TUnit.Mocks.Generated.TUnit_Mocks_Tests_ISlotRoot__TUnit_Mocks_Tests_ISlotInts_MockMemberExtensions;
using AgainSurface = TUnit.Mocks.Generated.TUnit_Mocks_Tests_SlotBlocked__TUnit_Mocks_Tests_ISlotNumberAgain_MockMemberExtensions;

#if NET8_0_OR_GREATER
[assembly: TUnit.Mocks.GenerateMock(typeof(TUnit.Mocks.Tests.IStaticSlots))]
[assembly: TUnit.Mocks.GenerateMock(typeof(TUnit.Mocks.Tests.IStaticSlotsReversed))]
#endif

namespace TUnit.Mocks.Tests;

public interface ISlotText
{
    string Get<T>();
    string Find(int id);
    string Tag { get; }
}

public interface ISlotNumber
{
    int Get<T>();
    int Find(int id);
    int Tag { get; }
}

public interface ISlotNumberAgain
{
    int Get<T>();
    int Find(int id);
    int Tag { get; set; }
}

public interface ISlotNullableMemo
{
    string? Memo { get; }
}

public interface ISlotMemoWriter
{
    string Memo { set; }
}

public interface ISlotNullableMemoWriter
{
    string? Memo { set; }
}

public interface ISlotMemos : ISlotNullableMemo, ISlotMemoWriter, ISlotNullableMemoWriter;

public interface ISlotNullableNote
{
    string? Note { get; }
}

public interface ISlotNote
{
    string Note { get; set; }
}

public interface ISlotNotes : ISlotNullableNote, ISlotNote;

public interface ISlotRoot
{
    int Id();
}

public interface ISlotInts
{
    IEnumerable<int> All();
}

public interface ISlotSequence
{
    System.Collections.IEnumerable All();
    int Count();
}

public interface ISlotNumberChild : ISlotNumber
{
}

public interface ISlotEchoAlias
{
    TValue Echo<TValue>(TValue value);
    TValue Make<TValue>();
}

public interface ISlotEcho
{
    T Echo<T>(T value);
    T Make<T>();
}

public interface ISlotFixedEcho
{
    string Make<T>();
}

public interface ISlotEchoes : ISlotEcho, ISlotEchoAlias;

public interface ISlotNumbers : ISlotText, ISlotNumber, ISlotNumberAgain;

public interface ISlotNullableText
{
    string? Find(int id);
}

public interface ISlotReferenceConstraint
{
    T? Create<T>() where T : class;
    T Echo<T>(T value) where T : class;
    string Name<T>() where T : class;
    IDisposable Open<T>() where T : class;
}

public interface ISlotValueConstraint
{
    U Create<U>() where U : struct;
    U Echo<U>(U value) where U : struct;
    string Name<T>() where T : struct;
    IDisposable Open<T>() where T : struct;
}

public interface ISlotConstraints : ISlotReferenceConstraint, ISlotValueConstraint;

public interface ISlotTextReader
{
    string this[int index] { get; }
}

public interface ISlotNumberWriter
{
    int this[int index] { set; }
}

public interface ISlotReadText : ISlotTextReader, ISlotNumberWriter;

public interface ISlotWriteNumber : ISlotNumberWriter, ISlotTextReader;

public interface ISlotNullableIndexer
{
    string? this[int index] { get; }
}

public interface ISlotInitOnly
{
    string Label { init; }
}

public interface ISlotSettable
{
    string Label { get; set; }
}

public interface ISlotLabel : ISlotInitOnly, ISlotSettable;

public interface ISlotTextIndexer
{
    string this[int index] { get; }
}

public interface ISlotNumberIndexer
{
    int this[int index] { get; }
}

public interface ISlotNumberIndexerAgain
{
    int this[int index] { get; set; }
}

public abstract class SlotBase
{
    public abstract string Get<T>();
    public abstract string Find(int id);
    public abstract string Tag { get; }
}

/// <summary>Its members cannot be overridden, so the mock implements the interfaces explicitly.</summary>
public class SlotBlocked
{
    public int Get<T>() => -1;
    public int Find(int id) => -1;
    public int Tag { get; set; } = -1;
}

/// <summary>
/// Interfaces whose members differ from another one only by return type each need their own implementation.
/// Setups, calls and verification have to agree on which engine member that implementation is (#8217).
/// Members with an identical signature are one member, whichever interface they are reached through.
/// </summary>
public class CollidingInterfaceSlotTests
{
    [Test]
    [Arguments(MockBehavior.Loose)]
    [Arguments(MockBehavior.Strict)]
    public async Task Two_Interfaces(MockBehavior behavior)
    {
        var mock = Mock.Of<ISlotText, ISlotNumber>(behavior);
        mock.Get<Guid>().Returns("text");
        mock.Find(1).Returns("one");
        mock.Tag.Returns("tag");
        mock.ISlotNumber_Get<Guid>().Returns(42);
        mock.ISlotNumber_Find(1).Returns(43);
        mock.ISlotNumber_Tag.Returns(44);
        var text = mock.Object;
        var number = (ISlotNumber)mock.Object;

        await Assert.That(text.Get<Guid>()).IsEqualTo("text");
        await Assert.That(text.Find(1)).IsEqualTo("one");
        await Assert.That(text.Tag).IsEqualTo("tag");
        await Assert.That(number.Get<Guid>()).IsEqualTo(42);
        await Assert.That(number.Get<Guid>()).IsEqualTo(42);
        await Assert.That(number.Find(1)).IsEqualTo(43);
        await Assert.That(number.Tag).IsEqualTo(44);

        mock.Get<Guid>().WasCalled(Times.Once);
        mock.Find(1).WasCalled(Times.Once);
        mock.Tag.WasCalled(Times.Once);
        mock.ISlotNumber_Get<Guid>().WasCalled(Times.Exactly(2));
        mock.ISlotNumber_Find(1).WasCalled(Times.Once);
        mock.ISlotNumber_Tag.WasCalled(Times.Once);
        Mock.VerifyNoOtherCalls(mock);
    }

    [Test]
    [Arguments(MockBehavior.Loose, true)]
    [Arguments(MockBehavior.Loose, false)]
    [Arguments(MockBehavior.Strict, true)]
    [Arguments(MockBehavior.Strict, false)]
    public async Task Three_Interfaces(MockBehavior behavior, bool setUpThroughThird)
    {
        var mock = Mock.Of<ISlotText, ISlotNumber, ISlotNumberAgain>(behavior);
        mock.Get<Guid>().Returns("text");
        mock.Find(1).Returns("one");
        mock.Tag.Returns("tag");
        if (setUpThroughThird)
        {
            mock.ISlotNumberAgain_Get<Guid>().Returns(42);
            mock.ISlotNumberAgain_Find(1).Returns(43);
            mock.ISlotNumberAgain_Tag.Returns(44);
        }
        else
        {
            mock.ISlotNumber_Get<Guid>().Returns(42);
            mock.ISlotNumber_Find(1).Returns(43);
            mock.ISlotNumber_Tag.Returns(44);
        }

        await Assert.That(mock.Object.Get<Guid>()).IsEqualTo("text");
        await Assert.That(mock.Object.Find(1)).IsEqualTo("one");
        await Assert.That(mock.Object.Tag).IsEqualTo("tag");
        await AssertNumbers((ISlotNumber)mock.Object, (ISlotNumberAgain)mock.Object);

        mock.Get<Guid>().WasCalled(Times.Once);
        mock.Find(1).WasCalled(Times.Once);
        mock.Tag.WasCalled(Times.Once);
        mock.ISlotNumber_Get<Guid>().WasCalled(Times.Exactly(3));
        mock.ISlotNumberAgain_Get<Guid>().WasCalled(Times.Exactly(3));
        mock.ISlotNumber_Find(1).WasCalled(Times.Exactly(3));
        mock.ISlotNumberAgain_Find(1).WasCalled(Times.Exactly(3));
        mock.ISlotNumber_Tag.WasCalled(Times.Exactly(3));
        mock.ISlotNumberAgain_Tag.WasCalled(Times.Exactly(3));
        Mock.VerifyNoOtherCalls(mock);
    }

    [Test]
    [Arguments(MockBehavior.Loose)]
    [Arguments(MockBehavior.Strict)]
    public async Task Setter_Declared_Only_By_The_Third_Interface(MockBehavior behavior)
    {
        var mock = Mock.Of<ISlotText, ISlotNumber, ISlotNumberAgain>(behavior);
        var assigned = 0;
        mock.ISlotNumberAgain_Tag.Set(5).Callback(() => assigned++);

        ((ISlotNumberAgain)mock.Object).Tag = 5;

        await Assert.That(assigned).IsEqualTo(1);
        mock.ISlotNumberAgain_Tag.Set(5).WasCalled(Times.Once);
    }

    [Test]
    public async Task Unconfigured_Slot_Is_Strict()
    {
        var mock = Mock.Of<ISlotText, ISlotNumber, ISlotNumberAgain>(MockBehavior.Strict);
        mock.Get<Guid>().Returns("text");

        await Assert.That(() => ((ISlotNumber)mock.Object).Get<Guid>()).Throws<MockStrictBehaviorException>();
        await Assert.That(() => ((ISlotNumberAgain)mock.Object).Get<Guid>()).Throws<MockStrictBehaviorException>();
    }

    [Test]
    [Arguments(MockBehavior.Loose)]
    [Arguments(MockBehavior.Strict)]
    public async Task Interface_Reached_Twice(MockBehavior behavior)
    {
        var mock = Mock.Of<ISlotText, ISlotNumber, ISlotNumberChild>(behavior);
        mock.ISlotNumber_Get<Guid>().Returns(42);
        mock.ISlotNumber_Tag.Returns(44);

        await Assert.That(((ISlotNumberChild)mock.Object).Get<Guid>()).IsEqualTo(42);
        await Assert.That(((ISlotNumberChild)mock.Object).Tag).IsEqualTo(44);
        mock.ISlotNumberChild_Get<Guid>().WasCalled(Times.Once);
        mock.ISlotNumberChild_Tag.WasCalled(Times.Once);
    }

    [Test]
    [Arguments(MockBehavior.Loose)]
    [Arguments(MockBehavior.Strict)]
    public async Task Abstract_Class_With_Two_Interfaces(MockBehavior behavior)
    {
        var mock = Mock.Of<SlotBase, ISlotNumber, ISlotNumberAgain>(behavior);
        mock.Get<Guid>().Returns("text");
        mock.ISlotNumberAgain_Get<Guid>().Returns(42);
        mock.ISlotNumberAgain_Find(1).Returns(43);
        mock.ISlotNumberAgain_Tag.Returns(44);

        await Assert.That(mock.Object.Get<Guid>()).IsEqualTo("text");
        await AssertNumbers((ISlotNumber)mock.Object, (ISlotNumberAgain)mock.Object);

        mock.Get<Guid>().WasCalled(Times.Once);
        mock.ISlotNumber_Get<Guid>().WasCalled(Times.Exactly(3));
        mock.ISlotNumber_Find(1).WasCalled(Times.Exactly(3));
        mock.ISlotNumber_Tag.WasCalled(Times.Exactly(3));
    }

    [Test]
    [Arguments(MockBehavior.Loose)]
    [Arguments(MockBehavior.Strict)]
    public async Task Class_With_Non_Virtual_Members(MockBehavior behavior)
    {
        var mock = Mock.Of<SlotBlocked, ISlotNumber, ISlotNumberAgain>(behavior);

        // Both interfaces' surfaces have the same names here, so the calls have to name one of them.
        AgainSurface.Get<Guid>(mock).Returns(42);
        AgainSurface.Find(mock, 1).Returns(43);
        AgainSurface.get_Tag(mock).Returns(44);

        await AssertNumbers((ISlotNumber)mock.Object, (ISlotNumberAgain)mock.Object);
        await Assert.That(mock.Object.Find(1)).IsEqualTo(-1);

        NumberSurface.Get<Guid>(mock).WasCalled(Times.Exactly(3));
        AgainSurface.Get<Guid>(mock).WasCalled(Times.Exactly(3));
        NumberSurface.Find(mock, 1).WasCalled(Times.Exactly(3));
        NumberSurface.get_Tag(mock).WasCalled(Times.Exactly(3));
        Mock.VerifyNoOtherCalls(mock);
    }

    [Test]
    [Arguments(MockBehavior.Loose)]
    [Arguments(MockBehavior.Strict)]
    public async Task Slots_With_Other_Type_Parameter_Names_Have_Their_Own_Setup(MockBehavior behavior)
    {
        var mock = Mock.Of<ISlotEcho, ISlotEchoAlias>(behavior);
        mock.Echo<int>(5).Returns(6);
        mock.Make<int>().Returns(7);
        mock.ISlotEchoAlias_Echo<int>(5).Returns(8);
        mock.ISlotEchoAlias_Make<int>().Returns(9);
        var alias = (ISlotEchoAlias)mock.Object;

        await Assert.That(mock.Object.Echo(5)).IsEqualTo(6);
        await Assert.That(mock.Object.Make<int>()).IsEqualTo(7);
        await Assert.That(alias.Echo(5)).IsEqualTo(8);
        await Assert.That(alias.Make<int>()).IsEqualTo(9);
        mock.Echo<int>(5).WasCalled(Times.Once);
        mock.ISlotEchoAlias_Echo<int>(5).WasCalled(Times.Once);
    }

    [Test]
    [Arguments(MockBehavior.Loose)]
    [Arguments(MockBehavior.Strict)]
    public async Task Inherited_Slots_With_Other_Type_Parameter_Names_Share_One_Setup(MockBehavior behavior)
    {
        var mock = Mock.Of<ISlotEchoes>(behavior);
        mock.Echo<int>(5).Returns(6);
        mock.Make<int>().Returns(7);

        await Assert.That(((ISlotEcho)mock.Object).Echo(5)).IsEqualTo(6);
        await Assert.That(((ISlotEchoAlias)mock.Object).Echo(5)).IsEqualTo(6);
        await Assert.That(((ISlotEchoAlias)mock.Object).Make<int>()).IsEqualTo(7);
        mock.Echo<int>(5).WasCalled(Times.Exactly(2));
        mock.Make<int>().WasCalled(Times.Once);
        Mock.VerifyNoOtherCalls(mock);
    }

    [Test]
    public async Task Inherited_Slots_With_Another_Return_Type_Return_Its_Default()
    {
        var mock = ISlotNumbers.Mock();
        mock.Find(1).Returns("one");
        mock.Tag.Returns("tag");

        // Also through the generated wrapper, which forwards each slot itself.
        foreach (var target in new[] { mock.Object, (ISlotNumbers)mock })
        {
            await Assert.That(((ISlotText)target).Find(1)).IsEqualTo("one");
            await Assert.That(((ISlotText)target).Tag).IsEqualTo("tag");
            await Assert.That(((ISlotNumber)target).Find(1)).IsEqualTo(0);
            await Assert.That(((ISlotNumberAgain)target).Find(1)).IsEqualTo(0);
            await Assert.That(((ISlotNumberAgain)target).Tag).IsEqualTo(0);
        }
    }

    [Test]
    [Arguments(MockBehavior.Loose)]
    [Arguments(MockBehavior.Strict)]
    public async Task Inherited_Properties_Differing_In_Nullability_Share_One_Setup(MockBehavior behavior)
    {
        var assigned = 0;
        var mock = Mock.Of<ISlotNotes>(behavior);
        mock.Note.Returns("note");
        mock.Note.Set("a").Callback(() => assigned++);

        ((ISlotNote)mock.Object).Note = "a";

        await Assert.That(assigned).IsEqualTo(1);
        await Assert.That(((ISlotNullableNote)mock.Object).Note).IsEqualTo("note");
        await Assert.That(((ISlotNote)mock.Object).Note).IsEqualTo("note");
        mock.Note.WasCalled(Times.Exactly(2));
    }

    [Test]
    public async Task Separate_Properties_Differing_In_Nullability_Have_Their_Own_Setups()
    {
        var mock = Mock.Of<ISlotNullableNote, ISlotNote>(MockBehavior.Strict);
        mock.Note.Returns("first");
        mock.ISlotNote_Note.Returns("second");

        await Assert.That(mock.Object.Note).IsEqualTo("first");
        await Assert.That(((ISlotNote)mock.Object).Note).IsEqualTo("second");
    }

    /// <summary>The setup that answers both interfaces of #8272.</summary>
    [Test]
    public async Task Slot_Returning_A_Base_Interface_Uses_The_Setup_Of_The_First_One()
    {
        int[] numbers = [1, 2];
        var mock = Mock.Of<ISlotInts, ISlotSequence>(MockBehavior.Strict);
        mock.All().Returns(numbers);

        await Assert.That(ReferenceEquals(((ISlotSequence)mock.Object).All(), numbers)).IsTrue();
        mock.All().WasCalled(Times.Once);
        Mock.VerifyNoOtherCalls(mock);
    }

    /// <summary>All mocks of a pair of interfaces share its setups, but only some of them can use each one.</summary>
    [Test]
    public async Task Setups_Of_A_Pair_Do_Not_Depend_On_The_Other_Interfaces()
    {
        int[] numbers = [1, 2];
        var pair = Mock.Of<ISlotRoot, ISlotSequence>();
        SequenceSurface.All(pair).Returns(numbers);
        await Assert.That(ReferenceEquals(((ISlotSequence)pair.Object).All(), numbers)).IsTrue();

        var three = Mock.Of<ISlotRoot, ISlotInts, ISlotSequence>();
        NumbersSurface.All(three).Returns(numbers);
        three.Count().Returns(2);
        await Assert.That(ReferenceEquals(((ISlotSequence)three.Object).All(), numbers)).IsTrue();
        await Assert.That(((ISlotSequence)three.Object).Count()).IsEqualTo(2);

        // Here ISlotSequence.All calls ISlotInts.All, so its own setup would be ignored.
        await Assert.That(() => { SequenceSurface.All(three); }).Throws<InvalidOperationException>();
    }

    /// <summary>
    /// An additional interface that brings both slots itself, after a primary with another return type.
    /// Its setup has to reach the first slot, which is the member it is named after (#8284).
    /// </summary>
    [Test]
    public async Task Additional_Interface_Inheriting_Slots_With_Other_Type_Parameter_Names()
    {
        var mock = Mock.Of<ISlotFixedEcho, ISlotEchoes>(MockBehavior.Strict);
        mock.ISlotEchoes_Make<int>().Returns(7);

        await Assert.That(((ISlotEcho)mock.Object).Make<int>()).IsEqualTo(7);
    }

    [Test]
    [Arguments(MockBehavior.Loose)]
    [Arguments(MockBehavior.Strict)]
    public async Task Nullable_Annotation_Does_Not_Distinguish_Slots(MockBehavior behavior)
    {
        var mock = Mock.Of<ISlotText, ISlotNullableText>(behavior);
        mock.Find(1).Returns("one");

        await Assert.That(((ISlotNullableText)mock.Object).Find(1)).IsEqualTo("one");
        mock.Find(1).WasCalled(Times.Once);
    }

    [Test]
    [Arguments(MockBehavior.Loose)]
    [Arguments(MockBehavior.Strict)]
    public async Task Indexers(MockBehavior behavior)
    {
        var mock = Mock.Of<ISlotTextIndexer, ISlotNumberIndexer, ISlotNumberIndexerAgain>(behavior);
        mock.Item(1).Returns("one");
        mock.ISlotNumberIndexerAgain_Item(1).Returns(42);
        mock.ISlotNumberIndexerAgain_SetItem(1, 5).Callback(() => { });
        var number = (ISlotNumberIndexer)mock.Object;
        var again = (ISlotNumberIndexerAgain)mock.Object;

        again[1] = 5;

        await Assert.That(mock.Object[1]).IsEqualTo("one");
        await Assert.That(number[1]).IsEqualTo(42);
        await Assert.That(again[1]).IsEqualTo(42);
        mock.Item(1).WasCalled(Times.Once);
        mock.ISlotNumberIndexer_Item(1).WasCalled(Times.Exactly(2));
        mock.ISlotNumberIndexerAgain_Item(1).WasCalled(Times.Exactly(2));
        mock.ISlotNumberIndexerAgain_SetItem(1, 5).WasCalled(Times.Once);
        Mock.VerifyNoOtherCalls(mock);
    }

    [Test]
    [Arguments(MockBehavior.Loose)]
    [Arguments(MockBehavior.Strict)]
    public async Task Different_Constraints(MockBehavior behavior)
    {
        using var stream = new MemoryStream();
        using var other = new MemoryStream();
        var mock = Mock.Of<ISlotReferenceConstraint, ISlotValueConstraint>(behavior);
        mock.Create<string>().Returns("text");
        mock.Echo<string>("a").Returns("b");
        mock.Name<string>().Returns("class");
        mock.Open<string>().Returns(stream);
        mock.ISlotValueConstraint_Create<int>().Returns(42);
        mock.ISlotValueConstraint_Echo<int>(1).Returns(2);
        mock.ISlotValueConstraint_Name<int>().Returns("struct");
        mock.ISlotValueConstraint_Open<int>().Returns(other);
        var value = (ISlotValueConstraint)mock.Object;

        await Assert.That(mock.Object.Create<string>()).IsEqualTo("text");
        await Assert.That(mock.Object.Echo("a")).IsEqualTo("b");
        await Assert.That(mock.Object.Name<string>()).IsEqualTo("class");
        await Assert.That(ReferenceEquals(mock.Object.Open<string>(), stream)).IsTrue();
        await Assert.That(value.Create<int>()).IsEqualTo(42);
        await Assert.That(value.Echo(1)).IsEqualTo(2);
        await Assert.That(value.Name<int>()).IsEqualTo("struct");
        await Assert.That(ReferenceEquals(value.Open<int>(), other)).IsTrue();
        mock.Create<string>().WasCalled(Times.Once);
        mock.ISlotValueConstraint_Create<int>().WasCalled(Times.Once);
    }

    [Test]
    public async Task Different_Constraints_Inherited_By_One_Interface()
    {
        var mock = Mock.Of<ISlotConstraints>();
        mock.Create<string>().Returns("text");

        await Assert.That(((ISlotReferenceConstraint)mock.Object).Create<string>()).IsEqualTo("text");
        await Assert.That(((ISlotValueConstraint)mock.Object).Create<int>()).IsEqualTo(0);
        await Assert.That(((ISlotValueConstraint)mock.Object).Echo(5)).IsEqualTo(0);
    }

    [Test]
    [Arguments(MockBehavior.Loose)]
    [Arguments(MockBehavior.Strict)]
    public async Task Indexer_Accessors_Of_Different_Types_Both_Have_A_Setup(MockBehavior behavior)
    {
        var assigned = 0;
        var first = Mock.Of<ISlotReadText>(behavior);
        first.Item(1).Returns("one");
        first.SetItem(1, 5).Callback(() => assigned++);
        var second = Mock.Of<ISlotWriteNumber>(behavior);
        second.Item(1).Returns("one");
        second.SetItem(1, 5).Callback(() => assigned++);

        ((ISlotNumberWriter)first.Object)[1] = 5;
        ((ISlotNumberWriter)second.Object)[1] = 5;

        await Assert.That(assigned).IsEqualTo(2);
        await Assert.That(((ISlotTextReader)first.Object)[1]).IsEqualTo("one");
        await Assert.That(((ISlotTextReader)second.Object)[1]).IsEqualTo("one");
        first.SetItem(1, 5).WasCalled(Times.Once);
        second.Item(1).WasCalled(Times.Once);
    }

    [Test]
    [Arguments(MockBehavior.Loose)]
    [Arguments(MockBehavior.Strict)]
    public async Task Additional_Interface_With_Indexers_Of_Different_Types(MockBehavior behavior)
    {
        var assigned = 0;
        var mock = Mock.Of<ISlotRoot, ISlotReadText>(behavior);
        mock.Item(1).Returns("one");
        mock.ISlotReadText_SetItem(1, 5).Callback(() => assigned++);

        ((ISlotNumberWriter)mock.Object)[1] = 5;

        await Assert.That(assigned).IsEqualTo(1);
        await Assert.That(((ISlotTextReader)mock.Object)[1]).IsEqualTo("one");
        mock.ISlotReadText_SetItem(1, 5).WasCalled(Times.Once);
        mock.Item(1).WasCalled(Times.Once);

        // The same pair of primary and writer alone, whose setup keeps its name.
        var writer = Mock.Of<ISlotRoot, ISlotNumberWriter>(behavior);
        writer.SetItem(1, 5).Callback(() => assigned++);
        ((ISlotNumberWriter)writer.Object)[1] = 5;
        await Assert.That(assigned).IsEqualTo(2);
    }

    [Test]
    [Arguments(MockBehavior.Loose)]
    [Arguments(MockBehavior.Strict)]
    public async Task Setter_Declared_After_One_Differing_In_Nullability_Shares_The_Setup(MockBehavior behavior)
    {
        var assigned = 0;
        var mock = Mock.Of<ISlotMemos>(behavior);
        mock.Memo.Set("a").Callback(() => assigned++);

        ((ISlotMemoWriter)mock.Object).Memo = "a";
        ((ISlotNullableMemoWriter)mock.Object).Memo = "a";

        await Assert.That(assigned).IsEqualTo(2);
        mock.Memo.Set("a").WasCalled(Times.Exactly(2));
    }

    [Test]
    [Arguments(MockBehavior.Loose)]
    [Arguments(MockBehavior.Strict)]
    public async Task Accessor_Added_By_An_Additional_Interface(MockBehavior behavior)
    {
        var assigned = 0;
        var mock = Mock.Of<ISlotNumber, ISlotNumberAgain>(behavior);
        mock.Tag.Returns(4);
        mock.ISlotNumberAgain_Tag.Set(5).Callback(() => assigned++);
        var again = (ISlotNumberAgain)mock.Object;

        again.Tag = 5;

        await Assert.That(assigned).IsEqualTo(1);
        await Assert.That(again.Tag).IsEqualTo(4);
        mock.Tag.WasCalled(Times.Once);
        mock.ISlotNumberAgain_Tag.WasCalled(Times.Once);
        mock.ISlotNumberAgain_Tag.Set(5).WasCalled(Times.Once);
    }

    [Test]
    public async Task Nullable_Annotation_Does_Not_Distinguish_Indexers()
    {
        var mock = Mock.Of<ISlotTextIndexer, ISlotNullableIndexer>(MockBehavior.Strict);
        mock.Item(1).Returns("one");

        await Assert.That(((ISlotNullableIndexer)mock.Object)[1]).IsEqualTo("one");
        mock.Item(1).WasCalled(Times.Once);
    }

    [Test]
    public async Task Getter_Declared_Only_Beside_An_Init_Only_Slot()
    {
        var mock = Mock.Of<ISlotLabel>(MockBehavior.Strict);
        mock.Label.Returns("label");

        await Assert.That(((ISlotSettable)mock.Object).Label).IsEqualTo("label");
        mock.Label.WasCalled(Times.Once);
    }

    /// <summary>Three calls to each of <c>Get</c>, <c>Find</c> and <c>Tag</c>.</summary>
    private static async Task AssertNumbers(ISlotNumber number, ISlotNumberAgain again)
    {
        await Assert.That(number.Get<Guid>()).IsEqualTo(42);
        await Assert.That(again.Get<Guid>()).IsEqualTo(42);
        await Assert.That(again.Get<Guid>()).IsEqualTo(42);
        await Assert.That(number.Find(1)).IsEqualTo(43);
        await Assert.That(again.Find(1)).IsEqualTo(43);
        await Assert.That(again.Find(1)).IsEqualTo(43);
        await Assert.That(number.Tag).IsEqualTo(44);
        await Assert.That(again.Tag).IsEqualTo(44);
        await Assert.That(again.Tag).IsEqualTo(44);
    }
}

#if NET8_0_OR_GREATER
public interface IStaticSlotFirst
{
    static abstract string Create();
    static abstract T Make<T>();
    static abstract string Name { get; }
    static abstract event Action Changed;
}

public interface IStaticSlotSecond
{
    static abstract string Create();
    static abstract U Make<U>();
    static abstract string Name { get; set; }
    static abstract event Action Changed;
}

public interface IStaticSlotThird
{
    static abstract int Create();
    static abstract int Name { get; }
}

public interface IStaticSlots : IStaticSlotFirst, IStaticSlotSecond, IStaticSlotThird
{
    int Id { get; }
}

public interface IStaticSlotsReversed : IStaticSlotSecond, IStaticSlotFirst
{
    int Id { get; }
}

public class CollidingStaticSlotTests
{
    [Test]
    [Arguments(MockBehavior.Loose)]
    [Arguments(MockBehavior.Strict)]
    public async Task Static_Abstract_Slots_Share_One_Setup(MockBehavior behavior)
    {
        var mock = IStaticSlotsMockable.Mock(behavior);
        mock.Create().Returns("created");
        mock.Name.Returns("name");

        await Assert.That(CallFirst<IStaticSlotsMockable>()).IsEqualTo("created name");
        await Assert.That(CallSecond<IStaticSlotsMockable>()).IsEqualTo("created name");
        mock.Create().WasCalled(Times.Exactly(2));
        mock.Name.WasCalled(Times.Exactly(2));
    }

    [Test]
    [Arguments(MockBehavior.Loose)]
    [Arguments(MockBehavior.Strict)]
    public async Task Static_Abstract_Setter_Is_Configurable_In_Either_Order(MockBehavior behavior)
    {
        var assigned = 0;
        var getterFirst = IStaticSlotsMockable.Mock(behavior);
        getterFirst.Name.Set("a").Callback(() => assigned++);
        AssignName<IStaticSlotsMockable>("a");
        getterFirst.Name.Set("a").WasCalled(Times.Once);

        var setterFirst = IStaticSlotsReversedMockable.Mock(behavior);
        setterFirst.Name.Set("a").Callback(() => assigned++);
        AssignName<IStaticSlotsReversedMockable>("a");
        setterFirst.Name.Set("a").WasCalled(Times.Once);

        await Assert.That(assigned).IsEqualTo(2);
    }

    private static void AssignName<T>(string value) where T : IStaticSlotSecond => T.Name = value;

    [Test]
    public async Task Static_Abstract_Slot_With_Another_Return_Type_Is_Implemented()
    {
        var mock = IStaticSlotsMockable.Mock();

        await Assert.That(CallThird<IStaticSlotsMockable>()).IsEqualTo(0);
    }

    [Test]
    [Arguments(MockBehavior.Loose)]
    [Arguments(MockBehavior.Strict)]
    public async Task Static_Abstract_Slots_With_Other_Type_Parameter_Names_Share_One_Setup(MockBehavior behavior)
    {
        var mock = IStaticSlotsMockable.Mock(behavior);
        mock.Make<int>().Returns(7);

        await Assert.That(MakeFirst<IStaticSlotsMockable>()).IsEqualTo(7);
        await Assert.That(MakeSecond<IStaticSlotsMockable>()).IsEqualTo(7);
        mock.Make<int>().WasCalled(Times.Exactly(2));
    }

    private static int MakeFirst<T>() where T : IStaticSlotFirst => T.Make<int>();

    private static int MakeSecond<T>() where T : IStaticSlotSecond => T.Make<int>();

    private static string CallFirst<T>() where T : IStaticSlotFirst => T.Create() + " " + T.Name;

    private static string CallSecond<T>() where T : IStaticSlotSecond => T.Create() + " " + T.Name;

    private static int CallThird<T>() where T : IStaticSlotThird => T.Create() + T.Name;
}
#endif
