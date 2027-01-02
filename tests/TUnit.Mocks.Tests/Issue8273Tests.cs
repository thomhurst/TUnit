namespace TUnit.Mocks.Tests;

// Case 1: Clashing events (Action vs EventHandler)
public interface IClashEventA
{
    event Action Changed;
}

public interface IClashEventB
{
    event EventHandler Changed;
}

public interface IClashEventBoth : IClashEventA, IClashEventB;

// Case 2: Clashing ref vs out methods
public interface IClashRefMethod
{
    void Get(ref int x);
}

public interface IClashOutMethod
{
    void Get(out int x);
}

public interface IClashRefOutBoth : IClashRefMethod, IClashOutMethod;

// Case 3: Property vs method with the same name
public interface IClashPropTag
{
    string Tag { get; }
}

public interface IClashMethodTag
{
    int Tag();
}

public interface IClashPropMethodBoth : IClashPropTag, IClashMethodTag;

public interface IClashMethodPropBoth : IClashMethodTag, IClashPropTag;

// Case 4: Three-interface setup ambiguity
public interface IThreeRoot
{
    void Other();
}

public interface IThreeFirst
{
    int Get(int x);
}

public interface IThreeSecond
{
    int Get(int x);
}

// Case 5: Interface-prefix setup method/property colliding with a real declared member
public interface IPrefixRoot
{
    string Get(int x);
    string Tag { get; }
}

public interface IPrefixTextIndexer
{
    string this[int i] { get; }
}

public interface IPrefixNumberIndexer
{
    int this[int i] { set; }
}

public interface IPrefixColliding : IPrefixTextIndexer, IPrefixNumberIndexer
{
    void IPrefixColliding_SetItem(int i, int value);
    int Get(int x);
    int IPrefixColliding_Get(int x);
    int Tag { get; }
    int IPrefixColliding_Tag { get; }
}

public class Issue8273Tests
{
    [Test]
    public async Task Clashing_Events_Compile_And_Can_Subscribe_Separately()
    {
        var pair = Mock.Of<IClashEventA, IClashEventB>();
        var aFired = 0;
        var bSubscribed = false;
        ((IClashEventA)pair.Object).Changed += () => aFired++;
        EventHandler handler = (_, _) => bSubscribed = true;
        ((IClashEventB)pair.Object).Changed += handler;
        pair.RaiseChanged();
        ((IClashEventB)pair.Object).Changed -= handler;

        await Assert.That(aFired).IsEqualTo(1);
        await Assert.That(bSubscribed).IsFalse();

        var single = Mock.Of<IClashEventBoth>();
        var singleFired = 0;
        ((IClashEventA)single.Object).Changed += () => singleFired++;
        ((IClashEventB)single.Object).Changed += handler;
        single.RaiseChanged();
        await Assert.That(singleFired).IsEqualTo(1);
    }

    [Test]
    public async Task Clashing_Ref_And_Out_Methods_Compile_And_Dispatch_Independently()
    {
        var pair = Mock.Of<IClashRefMethod, IClashOutMethod>();
        pair.Get(Arg.Any<int>()).SetsRefX(11);
        pair.IClashOutMethod_Get().SetsOutX(22);

        var refVal = 1;
        ((IClashRefMethod)pair.Object).Get(ref refVal);
        ((IClashOutMethod)pair.Object).Get(out var outVal);

        await Assert.That(refVal).IsEqualTo(11);
        await Assert.That(outVal).IsEqualTo(22);

        var single = Mock.Of<IClashRefOutBoth>();
        single.Get(Arg.Any<int>()).SetsRefX(33);
        var singleRef = 1;
        ((IClashRefMethod)single.Object).Get(ref singleRef);
        ((IClashOutMethod)single.Object).Get(out var singleOut);

        await Assert.That(singleRef).IsEqualTo(33);
        await Assert.That(singleOut).IsEqualTo(0);
    }

    [Test]
    public async Task Clashing_Property_And_Method_Compile_In_Both_Orders()
    {
        var propFirst = Mock.Of<IClashPropTag, IClashMethodTag>();
        propFirst.Tag.Returns("hello");
        propFirst.IClashMethodTag_Tag().Returns(42);

        await Assert.That(((IClashPropTag)propFirst.Object).Tag).IsEqualTo("hello");
        await Assert.That(((IClashMethodTag)propFirst.Object).Tag()).IsEqualTo(42);

        var methodFirst = Mock.Of<IClashMethodTag, IClashPropTag>();
        methodFirst.Tag().Returns(99);
        methodFirst.IClashPropTag_Tag.Returns("world");

        await Assert.That(((IClashMethodTag)methodFirst.Object).Tag()).IsEqualTo(99);
        await Assert.That(((IClashPropTag)methodFirst.Object).Tag).IsEqualTo("world");

        var singlePropFirst = Mock.Of<IClashPropMethodBoth>();
        singlePropFirst.Tag.Returns("single");
        await Assert.That(((IClashPropTag)singlePropFirst.Object).Tag).IsEqualTo("single");
        await Assert.That(((IClashMethodTag)singlePropFirst.Object).Tag()).IsEqualTo(0);

        var singleMethodFirst = Mock.Of<IClashMethodPropBoth>();
        singleMethodFirst.Tag().Returns(7);
        await Assert.That(((IClashMethodTag)singleMethodFirst.Object).Tag()).IsEqualTo(7);
        await Assert.That(((IClashPropTag)singleMethodFirst.Object).Tag).IsEqualTo("");
    }

    [Test]
    public async Task Three_Interface_Setup_Call_Is_Unambiguous()
    {
        var mock = Mock.Of<IThreeRoot, IThreeFirst, IThreeSecond>();
        mock.Get(1).Returns(42);

        await Assert.That(((IThreeFirst)mock.Object).Get(1)).IsEqualTo(42);
        await Assert.That(((IThreeSecond)mock.Object).Get(1)).IsEqualTo(42);
        mock.Get(1).WasCalled(Times.Exactly(2));
    }

    [Test]
    public async Task Interface_Prefix_Collision_With_Declared_Members_Compiles()
    {
        var mock = Mock.Of<IPrefixRoot, IPrefixColliding>();
        mock.Get(1).Returns("root");
        mock.Tag.Returns("root-tag");
        mock.IPrefixColliding_Get(1).Returns(10);
        mock.IPrefixColliding_Tag.Returns(20);

        await Assert.That(mock.Object.Get(1)).IsEqualTo("root");
        await Assert.That(mock.Object.Tag).IsEqualTo("root-tag");
        await Assert.That(((IPrefixColliding)mock.Object).IPrefixColliding_Get(1)).IsEqualTo(10);
        await Assert.That(((IPrefixColliding)mock.Object).IPrefixColliding_Tag).IsEqualTo(20);
    }
}
