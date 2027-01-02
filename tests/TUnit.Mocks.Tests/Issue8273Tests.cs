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

// Regression cases for Codex & CodeRabbit review findings on #8342
public interface IOutDisambigRoot { }
public interface IOutDisambigSecondary
{
    int Get(out int x);
    int Get();
}
public interface IOutDisambigOther
{
    void Other();
}

public interface INullableEventA
{
    event Action<string> Changed;
}
public interface INullableEventB
{
    event Action<string?> Changed;
}

public delegate void RefStringEventHandler(ref string value);
public interface IDistinctTypedEventRoot { }
public interface IDistinctTypedEventInt
{
    event RefIntHandler Changed;
}
public interface IDistinctTypedEventString
{
    event RefStringEventHandler Changed;
}
public interface IDistinctTypedEventAction
{
    event Action Changed;
}

public interface INullableValueRoot { }
public interface INullableValueInt
{
    int Read(int x);
}
public interface INullableValueNullableInt
{
    int Read(int? x);
}

public interface IDistinctPayloadEventRoot { }
public interface IDistinctPayloadEventInt
{
    event Action<int> Changed;
}
public interface IDistinctPayloadEventString
{
    event Action<string> Changed;
}

public interface IExplicitSharedEventRoot
{
    void Changed();
}
public interface IExplicitSharedEventB
{
    event Action Changed;
}
public interface IExplicitSharedEventC
{
    event Action Changed;
}

public interface IRawVsMatcherRoot { }
public interface IRawVsMatcherEvent
{
    event Action<int> Changed;
}
public interface IRawVsMatcherMethod
{
    int RaiseChanged(int value);
}

public interface ISharedPrefixPrimary
{
    int Get(int x);
    int Get(string s);
}
public interface ISharedPrefixSecondary
{
    string Get(int x);
    string Get(string s);
}

// Regression cases for Greptile round-4 findings
public class VirtualEventBase
{
    public virtual event Action? Changed;
    protected void InvokeChanged() => Changed?.Invoke();
}
public class ProtectedVirtualEventBase
{
    protected virtual event Action? Changed;
    public void SubscribeProtected(Action handler) => Changed += handler;
}
public interface IVirtualEventExtra
{
    event Action Changed;
}

public interface ISameSurfaceRaiseRoot { }
public interface ISameSurfaceRaiseClash
{
    event Action Ping;
    void RaisePing();
}
public interface ISameSurfaceRaiseOther
{
    void Other();
}

// Regression cases for CodeRabbit round-2 Minor findings
public interface IDynamicEventA
{
    event Action<dynamic> Changed;
}
public interface IDynamicEventB
{
    event Action<object> Changed;
}

public interface IExplicitOutShimRoot { }
public interface IExplicitOutShimInt
{
    int Get(out int x);
}
public interface IExplicitOutShimString
{
    string Get(out int x);
}
public interface IExplicitOutShimBoth : IExplicitOutShimInt, IExplicitOutShimString { }

// Regression case for Greptile round-5 finding (nested generic delegate event identity)
public static class NestedDelegateOuter<TOuter>
{
    public delegate void Handler<TInner>(TOuter outer, TInner inner);
}
public interface INestedDelegateEventA
{
    event NestedDelegateOuter<int>.Handler<string> Changed;
}
public interface INestedDelegateEventB
{
    event NestedDelegateOuter<long>.Handler<string> Changed;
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

    [Test]
    public async Task Same_Surface_Out_Overload_Disambiguation_Is_Preserved_With_Third_Interface()
    {
        var mock = Mock.Of<IOutDisambigRoot, IOutDisambigSecondary, IOutDisambigOther>();
        mock.Get().Returns(42);
        mock.Get(out _).SetsOutX(7).Returns(99);

        await Assert.That(((IOutDisambigSecondary)mock.Object).Get()).IsEqualTo(42);
        var res = ((IOutDisambigSecondary)mock.Object).Get(out var x);
        await Assert.That(res).IsEqualTo(99);
        await Assert.That(x).IsEqualTo(7);
    }

    [Test]
    public async Task Events_With_Nullable_Reference_Annotation_Differences_Share_Raise()
    {
        var mock = Mock.Of<INullableEventA, INullableEventB>();
        var aSeen = new List<string>();
        var bSeen = new List<string?>();
        ((INullableEventA)mock.Object).Changed += s => aSeen.Add(s);
        ((INullableEventB)mock.Object).Changed += s => bSeen.Add(s);

        mock.RaiseChanged("x");

        await Assert.That(aSeen).IsEquivalentTo(["x"]);
        await Assert.That(bSeen).IsEquivalentTo(new string?[] { "x" });
    }

    [Test]
    public async Task Distinct_Typed_Ref_Events_On_Secondary_Interfaces_Raise_Without_InvalidCast()
    {
        var bothRef = Mock.Of<IDistinctTypedEventRoot, IDistinctTypedEventInt, IDistinctTypedEventString>();
        var intSeen = 0;
        var strSeen = "";
        ((IDistinctTypedEventInt)bothRef.Object).Changed += (ref int v) => { intSeen = v; v += 1; };
        ((IDistinctTypedEventString)bothRef.Object).Changed += (ref string s) => { strSeen = s; s += "!"; };

        var iVal = 10;
        var sVal = "hi";
        bothRef.RaiseChanged(ref iVal);
        bothRef.RaiseChanged(ref sVal);

        await Assert.That(intSeen).IsEqualTo(10);
        await Assert.That(iVal).IsEqualTo(11);
        await Assert.That(strSeen).IsEqualTo("hi");
        await Assert.That(sVal).IsEqualTo("hi!");

        var actionAndRef = Mock.Of<IDistinctTypedEventRoot, IDistinctTypedEventAction, IDistinctTypedEventInt>();
        var actionFired = 0;
        var refFired = 0;
        ((IDistinctTypedEventAction)actionAndRef.Object).Changed += () => actionFired++;
        ((IDistinctTypedEventInt)actionAndRef.Object).Changed += (ref int v) => { refFired = v; v = 55; };

        var refArg = 5;
        actionAndRef.RaiseChanged();
        actionAndRef.RaiseChanged(ref refArg);

        await Assert.That(actionFired).IsEqualTo(1);
        await Assert.That(refFired).IsEqualTo(5);
        await Assert.That(refArg).IsEqualTo(55);
    }

    [Test]
    public async Task Nullable_Value_Type_Overloads_On_Secondary_Interfaces_Stay_Distinct()
    {
        var mock = Mock.Of<INullableValueRoot, INullableValueInt, INullableValueNullableInt>();
        mock.Read(Arg.Is(5)).Returns(10);
        mock.Read(Arg.Any<int?>()).Returns(20);

        await Assert.That(((INullableValueInt)mock.Object).Read(5)).IsEqualTo(10);
        await Assert.That(((INullableValueNullableInt)mock.Object).Read(null)).IsEqualTo(20);
        await Assert.That(((INullableValueNullableInt)mock.Object).Read(5)).IsEqualTo(20);
    }

    [Test]
    public async Task Secondary_Same_Name_Events_With_Different_Payload_Types_Dispatch_Independently()
    {
        var mock = Mock.Of<IDistinctPayloadEventRoot, IDistinctPayloadEventInt, IDistinctPayloadEventString>();
        var intSeen = 0;
        var strSeen = "";
        ((IDistinctPayloadEventInt)mock.Object).Changed += v => intSeen = v;
        ((IDistinctPayloadEventString)mock.Object).Changed += s => strSeen = s;

        mock.RaiseChanged(42);
        mock.RaiseChanged("value");

        await Assert.That(intSeen).IsEqualTo(42);
        await Assert.That(strSeen).IsEqualTo("value");
    }

    [Test]
    public async Task Compatible_Explicit_Secondary_Events_Both_Fire_When_Primary_Has_Colliding_Method()
    {
        var mock = Mock.Of<IExplicitSharedEventRoot, IExplicitSharedEventB, IExplicitSharedEventC>();
        var bCount = 0;
        var cCount = 0;
        ((IExplicitSharedEventB)mock.Object).Changed += () => bCount++;
        ((IExplicitSharedEventC)mock.Object).Changed += () => cCount++;

        mock.RaiseChanged();

        await Assert.That(bCount).IsEqualTo(1);
        await Assert.That(cCount).IsEqualTo(1);
    }

    [Test]
    public async Task Event_Raise_Helper_And_Matcher_Setup_Method_Stay_Unprefixed()
    {
        var mock = Mock.Of<IRawVsMatcherRoot, IRawVsMatcherEvent, IRawVsMatcherMethod>();
        var raised = 0;
        ((IRawVsMatcherEvent)mock.Object).Changed += v => raised = v;
        mock.RaiseChanged(Arg.Any<int>()).Returns(77);

        mock.RaiseChanged(12);
        var result = ((IRawVsMatcherMethod)mock.Object).RaiseChanged(99);

        await Assert.That(raised).IsEqualTo(12);
        await Assert.That(result).IsEqualTo(77);
    }

    [Test]
    public async Task Prefixed_Setup_Name_Is_Shared_Across_Signature_Distinct_Overloads()
    {
        var mock = Mock.Of<ISharedPrefixPrimary, ISharedPrefixSecondary>();
        mock.Get(1).Returns(10);
        mock.Get("a").Returns(20);
        mock.ISharedPrefixSecondary_Get(1).Returns("one");
        mock.ISharedPrefixSecondary_Get("a").Returns("alpha");

        await Assert.That(mock.Object.Get(1)).IsEqualTo(10);
        await Assert.That(mock.Object.Get("a")).IsEqualTo(20);
        await Assert.That(((ISharedPrefixSecondary)mock.Object).Get(1)).IsEqualTo("one");
        await Assert.That(((ISharedPrefixSecondary)mock.Object).Get("a")).IsEqualTo("alpha");
    }

    [Test]
    public async Task Class_Virtual_Event_Shares_Raise_With_Additional_Interface_Event()
    {
        var mock = Mock.Of<VirtualEventBase, IVirtualEventExtra>();
        var baseFired = 0;
        var extraFired = 0;
        mock.Object.Changed += () => baseFired++;
        ((IVirtualEventExtra)mock.Object).Changed += () => extraFired++;

        mock.RaiseChanged();

        await Assert.That(baseFired).IsEqualTo(1);
        await Assert.That(extraFired).IsEqualTo(1);
    }

    [Test]
    public async Task Class_Protected_Virtual_Event_Shares_Raise_With_Additional_Interface_Event()
    {
        var mock = Mock.Of<ProtectedVirtualEventBase, IVirtualEventExtra>();
        var baseFired = 0;
        var extraFired = 0;
        mock.Object.SubscribeProtected(() => baseFired++);
        ((IVirtualEventExtra)mock.Object).Changed += () => extraFired++;

        mock.RaiseChanged();

        await Assert.That(baseFired).IsEqualTo(1);
        await Assert.That(extraFired).IsEqualTo(1);
    }

    [Test]
    public async Task Same_Secondary_Interface_Event_Raise_And_Method_Do_Not_Collide()
    {
        var mock = Mock.Of<ISameSurfaceRaiseRoot, ISameSurfaceRaiseClash, ISameSurfaceRaiseOther>();
        var pinged = 0;
        ((ISameSurfaceRaiseClash)mock.Object).Ping += () => pinged++;

        mock.ISameSurfaceRaiseClash_RaisePing();
        ((ISameSurfaceRaiseClash)mock.Object).RaisePing();

        await Assert.That(pinged).IsEqualTo(1);
        mock.RaisePing().WasCalled(Times.Once);
    }

    [Test]
    public async Task Events_With_Dynamic_And_Object_Handler_Types_Share_Raise()
    {
        var mock = Mock.Of<IDynamicEventA, IDynamicEventB>();
        var aSeen = new List<object>();
        var bSeen = new List<object>();
        ((IDynamicEventA)mock.Object).Changed += d => aSeen.Add((object)d);
        ((IDynamicEventB)mock.Object).Changed += o => bSeen.Add(o);

        mock.RaiseChanged("payload");

        await Assert.That(aSeen).IsEquivalentTo(new object[] { "payload" });
        await Assert.That(bSeen).IsEquivalentTo(new object[] { "payload" });
    }

    [Test]
    public async Task Explicit_Out_Shim_Does_Not_Force_Out_Disambiguation_On_Sole_Secondary_Method()
    {
        var mock = Mock.Of<IExplicitOutShimRoot, IExplicitOutShimBoth>();
        mock.Get().SetsOutX(15).Returns(42);

        var result = ((IExplicitOutShimInt)mock.Object).Get(out var x);

        await Assert.That(result).IsEqualTo(42);
        await Assert.That(x).IsEqualTo(15);
    }

    [Test]
    public async Task Nested_Generic_Delegate_Events_Stay_Distinct()
    {
        var mock = Mock.Of<INestedDelegateEventA, INestedDelegateEventB>();
        var aFired = 0;
        var bSubscribed = false;
        ((INestedDelegateEventA)mock.Object).Changed += (_, _) => aFired++;
        NestedDelegateOuter<long>.Handler<string> bHandler = (_, _) => bSubscribed = true;
        ((INestedDelegateEventB)mock.Object).Changed += bHandler;

        mock.RaiseChanged(1, "x");
        ((INestedDelegateEventB)mock.Object).Changed -= bHandler;

        await Assert.That(aFired).IsEqualTo(1);
        await Assert.That(bSubscribed).IsFalse();
    }
}
