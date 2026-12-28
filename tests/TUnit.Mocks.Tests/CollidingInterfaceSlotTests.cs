using TUnit.Mocks.Exceptions;
using NumberSurface = TUnit.Mocks.Generated.TUnit_Mocks_Tests_SlotBlocked__TUnit_Mocks_Tests_ISlotNumber_MockMemberExtensions;
using AgainSurface = TUnit.Mocks.Generated.TUnit_Mocks_Tests_SlotBlocked__TUnit_Mocks_Tests_ISlotNumberAgain_MockMemberExtensions;

#if NET8_0_OR_GREATER
[assembly: TUnit.Mocks.GenerateMock(typeof(TUnit.Mocks.Tests.IStaticSlots))]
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

public interface ISlotNumberChild : ISlotNumber
{
}

public interface ISlotEchoAlias
{
    // Same signature as ISlotEcho.Echo, spelled with another type parameter name.
    TValue Echo<TValue>(TValue value);
}

public interface ISlotEcho
{
    T Echo<T>(T value);
}

public interface ISlotNullableText
{
    string? Find(int id);
}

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
    public async Task Type_Parameter_Name_Does_Not_Distinguish_Slots(MockBehavior behavior)
    {
        var mock = Mock.Of<ISlotEcho, ISlotEchoAlias>(behavior);
        mock.Echo<int>(5).Returns(6);

        await Assert.That(mock.Object.Echo(5)).IsEqualTo(6);
        await Assert.That(((ISlotEchoAlias)mock.Object).Echo(5)).IsEqualTo(6);
        mock.Echo<int>(5).WasCalled(Times.Exactly(2));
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
    static abstract string Name { get; }
    static abstract event Action Changed;
}

public interface IStaticSlotSecond
{
    static abstract string Create();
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
    public async Task Static_Abstract_Slot_With_Another_Return_Type_Is_Implemented()
    {
        var mock = IStaticSlotsMockable.Mock();

        await Assert.That(CallThird<IStaticSlotsMockable>()).IsEqualTo(0);
    }

    private static string CallFirst<T>() where T : IStaticSlotFirst => T.Create() + " " + T.Name;

    private static string CallSecond<T>() where T : IStaticSlotSecond => T.Create() + " " + T.Name;

    private static int CallThird<T>() where T : IStaticSlotThird => T.Create() + T.Name;
}
#endif
