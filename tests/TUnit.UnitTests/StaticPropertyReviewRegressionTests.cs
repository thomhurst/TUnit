namespace TUnit.UnitTests;

[Arguments(1)]
[Arguments("constructor")]
public class ConstructorGenericStaticPropertyTests<T>(T argument)
{
    private static string? _shared;
    private static readonly SessionCounter _assignments = new();

    [Arguments("value")]
    public static string? Shared
    {
        get => _shared;
        set { _shared = value; _assignments.Increment(); }
    }

    [Test]
    [Repeat(2)]
    public async Task Constructor_Closed_Generic_Static_Is_Initialized()
    {
        await Assert.That(argument!.GetType()).IsEqualTo(typeof(T));
        await Assert.That(Shared).IsEqualTo("value");
        await Assert.That(_assignments.Value).IsEqualTo(1);
    }
}

[GenerateGenericTest(typeof(int))]
[GenerateGenericTest(typeof(string))]
public class ExplicitGenericStaticPropertyTests<T>
{
    private static string? _shared;
    private static readonly SessionCounter _assignments = new();

    [Arguments("value")]
    public static string? Shared
    {
        get => _shared;
        set { _shared = value; _assignments.Increment(); }
    }

    [Test]
    [Repeat(2)]
    public async Task Explicit_Closed_Generic_Static_Is_Initialized()
    {
        await Assert.That(Shared).IsEqualTo("value");
        await Assert.That(_assignments.Value).IsEqualTo(1);
    }
}
