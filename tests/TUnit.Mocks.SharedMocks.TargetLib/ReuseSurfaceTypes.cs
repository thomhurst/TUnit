namespace TUnit.Mocks.SharedMocks.TargetLib;

/// <summary>
/// Typed-raise event: the delegate's <c>ref</c> parameter forces the typed raiser path, whose
/// raiser interface is generated per assembly. When a consumer reuses this assembly's member
/// surface, its mock implementation must implement THIS assembly's interface (the reused
/// <c>RaiseRefChanged</c> extension casts to it), so the generated interfaces are public.
/// </summary>
public delegate void RefValueHandler(ref int value);

/// <summary>
/// A public class with an <c>internal virtual</c> member declared BEFORE a public virtual one.
/// This assembly's generated surface assigns <c>Skew</c> id 0 and <c>Uptime</c> id 1; a consumer
/// without internals access never sees <c>Skew</c> and would assign <c>Uptime</c> id 0, so reusing
/// the surface without remapping member ids would silently retarget <c>Uptime</c> setups.
/// </summary>
public class GuardedClock
{
    internal virtual int Skew => 0;

    public virtual int Uptime() => 0;
}

/// <summary>
/// A non-span ref struct flowing through an <c>out</c> parameter: its configured setter travels as
/// a generated delegate type declared beside the mocked type. A consumer reusing this assembly's
/// member surface reads the configured value back through THIS assembly's delegate, so the local
/// copy must not be emitted.
/// </summary>
public ref struct Ration
{
    public int Amount { get; set; }
}

public interface IRefEvents
{
    event RefValueHandler? RefChanged;
}

public interface IRations
{
    void Serve(out Ration ration);
}

/// <summary>
/// A generic method on a generic interface: a consumer reusing this assembly's surface still
/// generates its own <c>Mock&lt;IRemoteMapper&lt;T&gt;&gt;</c> wrapper, whose setups construct THIS
/// assembly's typed call wrapper.
/// </summary>
public interface IRemoteMapper<T>
{
    TResult Map<TResult>(T value);
}
