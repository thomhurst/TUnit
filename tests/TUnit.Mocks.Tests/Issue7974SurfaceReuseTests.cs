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

        await Assert.That(clock.Uptime()).IsEqualTo(42);
        await Assert.That(heartbeat.Beat()).IsEqualTo(7);
    }
}
