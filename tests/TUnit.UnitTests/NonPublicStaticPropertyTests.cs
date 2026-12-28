namespace TUnit.UnitTests;

internal class NonPublicStaticPropertyTests : NonPublicStaticPropertyFixtures.PrivateStaticPropertyBase
{
    [Arguments("internal")]
    internal static string? InternalArguments { get; set; }

    [ClassDataSource<Fixture>]
    internal static Fixture? InternalFixture { get; set; }

    // ClassMetadataHelper also deliberately omits this name from its public property list.
    [Arguments("equality")]
    public static string? EqualityContract { get; set; }

    [Test]
    [Repeat(2)]
    public async Task Private_Arguments_Static_Is_Initialized()
        => await Assert.That(PrivateArgumentsValue).IsEqualTo(SourceRegistrar.IsEnabled ? null : "private");

    [Test]
    [Repeat(2)]
    public async Task Internal_Arguments_Static_Is_Initialized()
        => await Assert.That(InternalArguments).IsEqualTo("internal");

    [Test]
    [Repeat(2)]
    public async Task Private_ClassDataSource_Static_Is_Initialized()
        => await Assert.That(PrivateFixtureValue != null).IsEqualTo(!SourceRegistrar.IsEnabled);

    [Test]
    [Repeat(2)]
    public async Task Internal_ClassDataSource_Static_Is_Initialized()
        => await Assert.That(InternalFixture).IsNotNull();

    [Test]
    [Repeat(2)]
    public async Task EqualityContract_Static_Is_Initialized()
        => await Assert.That(EqualityContract).IsEqualTo("equality");

    public sealed class Fixture;
}

public class NonPublicStaticPropertyFixtures
{
    // This accessibility keeps the generator from emitting private member accessors, so only
    // reflection mode injects these.
    protected internal class PrivateStaticPropertyBase
    {
        [Arguments("private")]
        private static string? PrivateArguments { get; set; }

        [ClassDataSource<NonPublicStaticPropertyTests.Fixture>]
        private static NonPublicStaticPropertyTests.Fixture? PrivateFixture { get; set; }

        protected static string? PrivateArgumentsValue => PrivateArguments;
        protected static object? PrivateFixtureValue => PrivateFixture;
    }
}
