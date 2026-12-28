using TUnit.Mocks.SharedMocks.LegacyTargetLib;
using TUnit.Mocks.SharedMocks.TargetLib;

namespace TUnit.Mocks.Tests;

/// <summary>
/// A local interface used as the PRIMARY of a multi-type mock whose SECONDARY interface
/// (<see cref="IRemoteClock"/>) already has a member surface generated in the referenced
/// <c>TUnit.Mocks.SharedMocks.TargetLib</c> assembly. The pair surface targets
/// <c>Mock&lt;ILocalHeartbeat&gt;</c>, so it must be emitted locally even though the standalone
/// <c>IRemoteClock</c> surface is reused — inheriting the standalone model's reuse flag left every
/// secondary setup unresolvable (CS1061).
/// </summary>
public interface ILocalHeartbeat
{
    int Beat();
}

public interface ILocalScanner
{
    int Scan(ReadOnlySpan<char> text);
}

/// <summary>Combined with another interface declaring the same ref-struct out member.</summary>
public interface ILocalRations
{
    void Pack(out Ration ration);

    void Hand(ref Ration ration);
}

/// <summary>Shares <see cref="ILocalRations.Pack"/>'s slot in a combo, under another parameter name.</summary>
public interface ILocalPacker
{
    void Pack(out Ration packed);
}

/// <summary>
/// Cross-assembly reuse of a referenced assembly's mock member surface, for the cases where the
/// reused surface and this compilation's implementation must agree beyond the class name:
/// member ids (an internal virtual member consumes an id in TargetLib this compilation never
/// sees), typed event raiser interfaces (a ref-parameter event), and out/ref setter delegates
/// (a non-span ref struct out parameter). Without the contract fixes each scenario compiled (or
/// bound) against the referenced surface and then misbehaved at runtime.
/// </summary>
public class Issue7974SurfaceReuseTests
{
    [Test]
    public async Task Internal_Virtual_Member_In_Referenced_Surface_Does_Not_Retarget_Public_Setups()
    {
        // TargetLib's surface assigns Skew = 0 and Uptime = 1; this compilation cannot see the
        // internal Skew member and would assign Uptime = 0 on its own. Reusing the referenced
        // surface without remapping member ids would leave this setup addressing the wrong slot.
        var mock = Mock.Of<GuardedClock>();
        mock.Uptime().Returns(42);

        GuardedClock clock = mock.Object;
        await AssertImplementedHere(clock);
        var uptime = clock.Uptime();

        await Assert.That(uptime).IsEqualTo(42);
    }

    [Test]
    public async Task Typed_Event_With_Ref_Parameter_Raises_Through_Referenced_Surface()
    {
        // The reused RaiseRefChanged extension casts the engine to TARGETLIB's raiser interface;
        // this compilation's mock implementation must implement that interface (the local one is
        // not emitted), or the raise throws InvalidCastException.
        var mock = Mock.Of<IRefEvents>();

        var received = 0;
        IRefEvents events = mock.Object;
        await AssertImplementedHere(events);
        events.RefChanged += Handler;

        var value = 42;
        mock.RaiseRefChanged(ref value);
        await Assert.That(received).IsEqualTo(42);

        void Handler(ref int notification) => received = notification;
    }

    [Test]
    public async Task NonSpan_RefStruct_Out_Parameter_Applies_Configured_Value_Through_Referenced_Surface()
    {
        // The reused SetsOutRation wrapper stores TargetLib's generated setter delegate; this
        // compilation's implementation must read it back through that same delegate type (its own
        // copy is not emitted), or the configured value is silently ignored.
        var mock = Mock.Of<IRations>();
        mock.Serve().SetsOutRation((out Ration ration) => ration = new Ration { Amount = 42 });

        IRations rations = mock.Object;
        await AssertImplementedHere(rations);
        rations.Serve(out var served);
        var amount = served.Amount;

        await Assert.That(amount).IsEqualTo(42);
    }

    [Test]
    public async Task Secondary_Interface_Surface_Is_Not_Suppressed_By_Referenced_Standalone_Surface()
    {
        var mock = Mock.Of<ILocalHeartbeat, IRemoteClock>();
        mock.Now().Returns(42);
        mock.Beat().Returns(7);

        var clock = (IRemoteClock)mock.Object;
        var heartbeat = (ILocalHeartbeat)mock.Object;

        await AssertImplementedHere(mock.Object);
        await Assert.That(clock.Now()).IsEqualTo(42);
        await Assert.That(heartbeat.Beat()).IsEqualTo(7);
    }

    [Test]
    public async Task Remapped_Primary_Id_Does_Not_Collide_With_Secondary_Setups()
    {
        // Remapping the primary's slots onto TargetLib's ids moves Uptime from 0 to 1 — the id
        // this union had given the secondary ILocalHeartbeat.Beat(). Without moving Beat out of
        // the reused range, both methods share one engine slot and the last setup controls both.
        var mock = Mock.Of<GuardedClock, ILocalHeartbeat>();
        mock.Uptime().Returns(42);
        mock.Beat().Returns(7);

        GuardedClock clock = mock.Object;
        var heartbeat = (ILocalHeartbeat)mock.Object;

        await AssertImplementedHere(clock);
        await Assert.That(clock.Uptime()).IsEqualTo(42);
        await Assert.That(heartbeat.Beat()).IsEqualTo(7);
    }

    [Test]
    public async Task Generic_Method_On_Generic_Interface_Uses_The_Referenced_Call_Wrapper()
    {
        var mock = Mock.Of<IRemoteMapper<int>>();
        mock.Map<string>(5).Returns("five");

        IRemoteMapper<int> mapper = mock.Object;

        await AssertImplementedHere(mapper);
        await Assert.That(mapper.Map<string>(5)).IsEqualTo("five");
        await Assert.That(mapper.Map<string>(6)).IsNotEqualTo("five");
    }

    [Test]
    public async Task Combo_Applies_Ref_Struct_Setters_From_Reused_Primary_And_Pair_Surfaces()
    {
        // The combo's implementation declares no setter delegate of its own: Serve is configured
        // through TargetLib's delegate, Pack and Hand through the locally emitted pair's.
        var mock = Mock.Of<IRations, ILocalRations>();
        mock.Serve().SetsOutRation((out Ration ration) => ration = new Ration { Amount = 1 });
        mock.Pack().SetsOutRation((out Ration ration) => ration = new Ration { Amount = 2 });
        SetHanded(mock);

        await AssertImplementedHere(mock.Object);
        await Assert.That(Serve(mock.Object)).IsEqualTo(1);
        await Assert.That(Pack((ILocalRations)mock.Object)).IsEqualTo(2);
        await Assert.That(Hand((ILocalRations)mock.Object)).IsEqualTo(3);

        static void SetHanded(Mock<IRations> mock)
#if NET9_0_OR_GREATER
            => mock.Hand(TUnit.Mocks.Arguments.RefStructArg<Ration>.Any)
#else
            => mock.Hand()
#endif
                .SetsRefRation((ref Ration ration) => ration = new Ration { Amount = 3 });
    }

    [Test]
    public async Task Combo_Applies_Ref_Struct_Setter_From_A_Locally_Emitted_Primary_Surface()
    {
        var mock = Mock.Of<ILocalRations, ILocalHeartbeat>();
        mock.Pack().SetsOutRation((out Ration ration) => ration = new Ration { Amount = 4 });

        await Assert.That(Pack(mock.Object)).IsEqualTo(4);
    }

    [Test]
    public async Task Combo_Applies_Ref_Struct_Setter_To_A_Slot_Two_Interfaces_Share()
    {
        // One union member, reachable through the primary's surface only: ILocalPacker.Pack is
        // deduplicated onto it although its parameter has another name.
        var mock = Mock.Of<ILocalRations, ILocalPacker>();
        mock.Pack().SetsOutRation((out Ration ration) => ration = new Ration { Amount = 5 });

        ((ILocalPacker)mock.Object).Pack(out var packed);
        var amount = packed.Amount;

        await Assert.That(amount).IsEqualTo(5);
    }

    [Test]
    public async Task Ordinary_Setup_On_A_Pre_Net9_Surface_Is_Not_Ambiguous()
    {
        // ILegacyParser also has ref-struct methods. Emitting a complete local surface to regain
        // their RefStructArg overloads would make this call ambiguous (CS0121).
        var mock = Mock.Of<ILegacyParser>();
        mock.Name().Returns("legacy");

        await AssertImplementedHere(mock.Object);
        await Assert.That(mock.Object.Name()).IsEqualTo("legacy");
        await Assert.That(mock.Invocations.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Pre_Net9_Overloads_Without_Ref_Struct_Matchers_Still_Match()
    {
        var mock = Mock.Of<ILegacyParser>();
        mock.Parse().Returns(7);
        mock.ParseAt(2).Returns(8);

        await Assert.That(mock.Object.Parse("text".AsSpan())).IsEqualTo(7);
        await Assert.That(mock.Object.ParseAt(2, "text".AsSpan())).IsEqualTo(8);
        await Assert.That(mock.Object.ParseAt(3, "text".AsSpan())).IsEqualTo(0);
    }

#if NET9_0_OR_GREATER
    [Test]
    public async Task Ref_Struct_Matcher_Overloads_Are_Supplied_For_A_Pre_Net9_Surface()
    {
        var any = TUnit.Mocks.Arguments.RefStructArg<ReadOnlySpan<char>>.Any;
        var mock = Mock.Of<ILegacyParser>();
        mock.Parse(any).Returns(7);
        mock.ParseAt(offset => offset > 1, any).Returns((int offset) => offset * 10);

        await Assert.That(mock.Object.Parse("text".AsSpan())).IsEqualTo(7);
        await Assert.That(mock.Object.ParseAt(2, "text".AsSpan())).IsEqualTo(20);
        await Assert.That(mock.Object.ParseAt(1, "text".AsSpan())).IsEqualTo(0);
        mock.Parse(any).WasCalled(Times.Once);
    }

    [Test]
    public async Task Ref_Struct_Matcher_Overloads_Are_Supplied_For_A_Pre_Net9_Generic_Surface()
    {
        var any = TUnit.Mocks.Arguments.RefStructArg<ReadOnlySpan<char>>.Any;
        var mock = Mock.Of<ILegacyConverter<int>>();
        mock.Convert(1, any).Returns(7);
        mock.Map<string>(2, any).Returns("two");

        await AssertImplementedHere(mock.Object);
        await Assert.That(mock.Object.Convert(1, "x".AsSpan())).IsEqualTo(7);
        await Assert.That(mock.Object.Map<string>(2, "x".AsSpan())).IsEqualTo("two");
    }

    [Test]
    public async Task Combo_Keeps_Each_Surfaces_Matcher_Layout()
    {
        // The primary's reused surface has no slot for the span; the pair surface emitted here has.
        var any = TUnit.Mocks.Arguments.RefStructArg<ReadOnlySpan<char>>.Any;
        var legacyPrimary = Mock.Of<ILegacyParser, ILocalScanner>();
        legacyPrimary.Parse().Returns(1);
        legacyPrimary.Scan(any).Returns(2);

        await Assert.That(legacyPrimary.Object.Parse("x".AsSpan())).IsEqualTo(1);
        await Assert.That(((ILocalScanner)legacyPrimary.Object).Scan("x".AsSpan())).IsEqualTo(2);

        var legacySecondary = Mock.Of<ILocalScanner, ILegacyParser>();
        legacySecondary.Scan(any).Returns(3);
        legacySecondary.Parse(any).Returns(4);

        await Assert.That(legacySecondary.Object.Scan("x".AsSpan())).IsEqualTo(3);
        await Assert.That(((ILegacyParser)legacySecondary.Object).Parse("x".AsSpan())).IsEqualTo(4);
    }
#endif

    /// <summary>
    /// The referenced assembly registers factories for these types too. Its own implementation
    /// always agrees with its surface, so a test that got one would pass without covering reuse.
    /// </summary>
    private static async Task AssertImplementedHere(object mock)
        => await Assert.That(mock.GetType().Assembly).IsEqualTo(typeof(Issue7974SurfaceReuseTests).Assembly);

    private static int Serve(IRations rations)
    {
        rations.Serve(out var ration);
        return ration.Amount;
    }

    private static int Pack(ILocalRations rations)
    {
        rations.Pack(out var ration);
        return ration.Amount;
    }

    private static int Hand(ILocalRations rations)
    {
        var ration = new Ration();
        rations.Hand(ref ration);
        return ration.Amount;
    }
}
