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

// Additional Greptile edge cases:
// 1. Inherited event with Action followed by typed ref-parameter delegate
public delegate void RefIntHandler(ref int value);

public interface ITypedEventA
{
    event Action Changed;
}

public interface ITypedEventB
{
    event RefIntHandler Changed;
}

public interface ITypedEventBoth : ITypedEventA, ITypedEventB;

// 2. Separate combos sharing a primary where both secondary interfaces have a typed-raise event
public interface ITypedComboRoot { }
public interface ITypedComboB { event RefIntHandler Changed; }
public interface ITypedComboC { event RefIntHandler Changed; }

// 3. Primary already declares IC_Get while IB and IC both declare Get
public interface IPrimaryPrefixRoot
{
    int IPrimaryPrefixC_Get(int x);
}

public interface IPrimaryPrefixB
{
    int Get(int x);
}

public interface IPrimaryPrefixC
{
    int Get(int x);
}

// 4. Omitted out parameter clashes with parameterless method on another secondary interface
public interface IOutOmitRoot { }
public interface IOutOmitB { void Get(out int x); }
public interface IOutOmitC { void Get(); }

// 5. Generated indexer Item helper clashes with ordinary method named Item on another secondary interface
public interface IHelperClashRoot { }
public interface IHelperClashMethod { int Item(int x); void RaisePing(); }
public interface IHelperClashIndexer { int this[int x] { get; } event Action Ping; }

// 6. Generic methods with different type parameter names across two secondary interfaces
public interface IGenericClashRoot { }
public interface IGenericClashB { T Get<T>(T value); }
public interface IGenericClashC { U Get<U>(U value); }

// 7. Overloaded indexers (this[int] and this[string]) on an additional interface stay unprefixed
public interface IOverloadedIndexerRoot { }
public interface IOverloadedIndexerValues
{
    int this[int index] { get; }
    string this[string key] { get; }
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

    [Test]
    public async Task Clashing_Action_And_Typed_Ref_Event_Compiles()
    {
        var mock = Mock.Of<ITypedEventBoth>();
        var fired = 0;
        ((ITypedEventA)mock.Object).Changed += () => fired++;
        mock.RaiseChanged();

        await Assert.That(fired).IsEqualTo(1);
    }

    [Test]
    public async Task Separate_Combos_With_Typed_Ref_Events_Keep_Raiser_Interfaces()
    {
        var b = Mock.Of<ITypedComboRoot, ITypedComboB>();
        var c = Mock.Of<ITypedComboRoot, ITypedComboC>();
        var bSeen = 0;
        var cSeen = 0;
        ((ITypedComboB)b.Object).Changed += (ref int v) => { bSeen = v; v = 10; };
        ((ITypedComboC)c.Object).Changed += (ref int v) => { cSeen = v; v = 20; };

        var bv = 1;
        var cv = 2;
        b.RaiseChanged(ref bv);
        c.ITypedComboC_RaiseChanged(ref cv);

        await Assert.That(bSeen).IsEqualTo(1);
        await Assert.That(bv).IsEqualTo(10);
        await Assert.That(cSeen).IsEqualTo(2);
        await Assert.That(cv).IsEqualTo(20);
    }

    [Test]
    public async Task Secondary_Prefix_Skips_Primary_Declared_Name()
    {
        var mock = Mock.Of<IPrimaryPrefixRoot, IPrimaryPrefixB, IPrimaryPrefixC>();
        mock.IPrimaryPrefixC_Get(1).Returns(100);
        mock.Get(1).Returns(200);

        await Assert.That(mock.Object.IPrimaryPrefixC_Get(1)).IsEqualTo(100);
        await Assert.That(((IPrimaryPrefixB)mock.Object).Get(1)).IsEqualTo(200);
        await Assert.That(((IPrimaryPrefixC)mock.Object).Get(1)).IsEqualTo(200);
    }

    [Test]
    public async Task Omitted_Out_Param_And_Parameterless_Secondary_Methods_Are_Unambiguous()
    {
        var mock = Mock.Of<IOutOmitRoot, IOutOmitB, IOutOmitC>();
        mock.Get().SetsOutX(77);
        mock.IOutOmitC_Get().Callback(() => { });

        ((IOutOmitB)mock.Object).Get(out var x);
        ((IOutOmitC)mock.Object).Get();

        await Assert.That(x).IsEqualTo(77);
        mock.Get().WasCalled(Times.Once);
        mock.IOutOmitC_Get().WasCalled(Times.Once);
    }

    [Test]
    public async Task Generated_Indexer_And_Raise_Helpers_Do_Not_Clash_With_Secondary_Methods()
    {
        var mock = Mock.Of<IHelperClashRoot, IHelperClashIndexer, IHelperClashMethod>();
        mock.Item(3).Returns(30);
        mock.IHelperClashMethod_Item(3).Returns(40);
        var pinged = 0;
        ((IHelperClashIndexer)mock.Object).Ping += () => pinged++;
        mock.RaisePing();

        await Assert.That(((IHelperClashIndexer)mock.Object)[3]).IsEqualTo(30);
        await Assert.That(((IHelperClashMethod)mock.Object).Item(3)).IsEqualTo(40);
        await Assert.That(pinged).IsEqualTo(1);
    }

    [Test]
    public async Task Generic_Secondary_Methods_With_Different_Type_Param_Names_Are_Unambiguous()
    {
        var mock = Mock.Of<IGenericClashRoot, IGenericClashB, IGenericClashC>();
        mock.Get<int>(5).Returns(50);
        mock.IGenericClashC_Get<int>(5).Returns(60);

        await Assert.That(((IGenericClashB)mock.Object).Get(5)).IsEqualTo(50);
        await Assert.That(((IGenericClashC)mock.Object).Get(5)).IsEqualTo(60);
        mock.Get<int>(5).WasCalled(Times.Once);
        mock.IGenericClashC_Get<int>(5).WasCalled(Times.Once);
    }

    [Test]
    public async Task Combined_Mock_With_Two_Typed_Ref_Events_Supports_Both_Raise_Helpers()
    {
        var mock = Mock.Of<ITypedComboRoot, ITypedComboB, ITypedComboC>();
        var seen = new List<int>();
        ((ITypedComboB)mock.Object).Changed += (ref int v) => { seen.Add(v); v += 1; };

        var v1 = 10;
        var v2 = 20;
        mock.RaiseChanged(ref v1);
        mock.ITypedComboC_RaiseChanged(ref v2);

        await Assert.That(v1).IsEqualTo(11);
        await Assert.That(v2).IsEqualTo(21);
        await Assert.That(seen).IsEquivalentTo([10, 20]);
    }

    [Test]
    public async Task Overloaded_Indexers_On_Additional_Interface_Stay_Unprefixed()
    {
        var mock = Mock.Of<IOverloadedIndexerRoot, IOverloadedIndexerValues>();
        mock.Item(1).Returns(100);
        mock.Item("key").Returns("val");

        await Assert.That(((IOverloadedIndexerValues)mock.Object)[1]).IsEqualTo(100);
        await Assert.That(((IOverloadedIndexerValues)mock.Object)["key"]).IsEqualTo("val");
    }

    [Test]
    public async Task Primary_And_Additional_Interface_Sharing_Typed_Ref_Event_Compiles()
    {
        var mock = Mock.Of<ITypedComboB, ITypedComboC>();
        var seen = 0;
        mock.Object.Changed += (ref int v) => { seen = v; v = 99; };

        var val = 7;
        mock.RaiseChanged(ref val);

        await Assert.That(seen).IsEqualTo(7);
        await Assert.That(val).IsEqualTo(99);
    }
}
