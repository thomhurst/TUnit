namespace TUnit.UnitTests;

public abstract class InheritedStaticPropertyBase
{
    private static string? _shared;
    private static readonly SessionCounter _assignments = new();

    [Arguments("base")]
    public static string? Shared
    {
        get => _shared;
        set { _shared = value; _assignments.Increment(); }
    }

    protected static async Task AssertInitialized()
    {
        await Assert.That(Shared).IsEqualTo("base");
        await Assert.That(_assignments.Value).IsEqualTo(1);
    }
}

public class InheritedStaticPropertyTests : InheritedStaticPropertyBase
{
    [Test]
    [Repeat(2)]
    public Task Inherited_Static_Is_Initialized_Once() => AssertInitialized();
}

public class SiblingInheritedStaticPropertyTests : InheritedStaticPropertyBase
{
    [Test]
    [Repeat(2)]
    public Task Inherited_Static_Is_Shared_By_Derived_Classes() => AssertInitialized();
}

public abstract class InheritedGenericStaticPropertyBase<T>
{
    private static InheritedStaticFixture<T>? _shared;
    private static readonly SessionCounter _assignments = new();

    [ClassDataSource]
    public static InheritedStaticFixture<T>? Shared
    {
        get => _shared;
        set { _shared = value; _assignments.Increment(); }
    }

    protected static async Task AssertInitialized()
    {
        await Assert.That(Shared).IsNotNull();
        await Assert.That(_assignments.Value).IsEqualTo(1);
    }
}

public sealed class InheritedStaticFixture<T>;

public class InheritedIntStaticPropertyTests : InheritedGenericStaticPropertyBase<int>
{
    [Test]
    [Repeat(2)]
    public Task Closed_Generic_Base_Static_Is_Initialized() => AssertInitialized();
}

public class InheritedStringStaticPropertyTests : InheritedGenericStaticPropertyBase<string>
{
    [Test]
    [Repeat(2)]
    public Task Other_Closed_Generic_Base_Static_Is_Initialized() => AssertInitialized();
}
