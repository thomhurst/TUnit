using TUnit.Engine.Discovery;

namespace TUnit.UnitTests;

/// <summary>
/// Reflection only infers class type arguments that generated code in the test assembly could name, as the generator's
/// IsSymbolAccessibleWithin decides, friend assemblies included (#7904 review). TUnit.Engine grants TUnit.UnitTests
/// access through InternalsVisibleTo, so its internal types are nameable from here and not from an unrelated assembly.
/// </summary>
public class NameableFromTestAssemblyTests
{
    private sealed class PrivateRow;

    internal sealed class InternalRow;

    private static readonly System.Reflection.Assembly ThisAssembly = typeof(NameableFromTestAssemblyTests).Assembly;

    [Test]
    public async Task Public_Types_Are_Nameable()
        => await Assert.That(ReflectionTestDataCollector.IsNameableFromTestAssembly(typeof(List<int>[]), ThisAssembly)).IsTrue();

    [Test]
    public async Task Internal_Type_Of_A_Granting_Assembly_Is_Nameable()
        => await Assert.That(ReflectionTestDataCollector.IsNameableFromTestAssembly(typeof(FriendAssemblyAccess), ThisAssembly)).IsTrue();

    [Test]
    public async Task Internal_Type_Is_Not_Nameable_From_An_Assembly_It_Does_Not_Grant()
        => await Assert.That(ReflectionTestDataCollector.IsNameableFromTestAssembly(typeof(FriendAssemblyAccess), typeof(Assert).Assembly)).IsFalse();

    [Test]
    public async Task Internal_Nested_Type_Of_The_Same_Assembly_Is_Nameable()
        => await Assert.That(ReflectionTestDataCollector.IsNameableFromTestAssembly(typeof(IEnumerable<InternalRow>), ThisAssembly)).IsTrue();

    [Test]
    public async Task Private_Nested_Type_Is_Not_Nameable()
        => await Assert.That(ReflectionTestDataCollector.IsNameableFromTestAssembly(typeof(PrivateRow[]), ThisAssembly)).IsFalse();
}
