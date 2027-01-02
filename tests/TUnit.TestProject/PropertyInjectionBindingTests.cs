using TUnit.TestProject.Attributes;

namespace TUnit.TestProject;

/// <summary>
/// Injection binds to the property that carries the data source and calls its setter, so an override or a
/// hiding property without its own data source must not change what is injected.
/// </summary>
[EngineTest(ExpectedResult.Pass)]
public class PropertyInjectionBindingTests
{
    public sealed class Dependency;

    [Test]
    [ClassDataSource<RetiredGetterFixture>]
    public async Task Override_With_A_Retired_Getter(RetiredGetterFixture fixture)
        => await Assert.That(fixture.Stored).IsNotNull();

    [Test]
    [ClassDataSource<OwnRetiredGetterFixture>]
    public async Task Annotated_Property_With_A_Retired_Getter(OwnRetiredGetterFixture fixture)
        => await Assert.That(fixture.Stored).IsNotNull();

    [Test]
    [ClassDataSource<PrivateGetterFixture>]
    public async Task Private_Getter(PrivateGetterFixture fixture)
        => await Assert.That(fixture.Peek()).IsNotNull();

    [Test]
    [ClassDataSource<HidingFixture>]
    public async Task Hidden_Base_Property(HidingFixture fixture)
    {
        await Assert.That(((HiddenFixture)fixture).Child).IsNotNull();
        await Assert.That(fixture.Child).IsNull();
    }

    [Test]
    [ClassDataSource<SetterOnlyFixture>]
    public async Task Annotated_Setter_Only_Override(SetterOnlyFixture fixture)
        => await Assert.That(fixture.Stored).IsNotNull();

    [Test]
    [ClassDataSource<WriteOnlyFixture>]
    public async Task Write_Only_Scalar(WriteOnlyFixture fixture)
        => await Assert.That(fixture.Stored).IsEqualTo(5);

    [Test]
    [ClassDataSource<InitOverrideFixture>]
    public async Task Init_Override_Runs_Once(InitOverrideFixture fixture)
    {
        await Assert.That(fixture.Child).IsNotNull();
        await Assert.That(fixture.Calls).IsEqualTo(1);
    }

    [Test]
    [ClassDataSource<GenericInitOverrideFixture>]
    public async Task Init_Override_Of_A_Generic_Base_Runs_Once(GenericInitOverrideFixture fixture)
    {
        await Assert.That(fixture.Child).IsNotNull();
        await Assert.That(fixture.Calls).IsEqualTo(1);
    }

    [Test]
    [ClassDataSource<GenericInitFixture<Dependency>>]
    public async Task Init_Property_Of_A_Type_Parameter(GenericInitFixture<Dependency> fixture)
        => await Assert.That(fixture.Child).IsNotNull();

    [Test]
    [ClassDataSource<InitBodyFixture>]
    public async Task Init_Accessor_With_A_Body(InitBodyFixture fixture)
        => await Assert.That(fixture.Child).IsNotNull();

    [Test]
    [ClassDataSource<NullableInitFixture>]
    public async Task Init_Property_Of_A_Nullable_Value_Type(NullableInitFixture fixture)
        => await Assert.That(fixture.Value).IsEqualTo(4);

    [Test]
    [ClassDataSource<NullArgumentsPropertyFixture>]
    public async Task Arguments_Null_Overrides_A_Property_Default(NullArgumentsPropertyFixture fixture)
        => await Assert.That(fixture.Value).IsNull();

    [Test]
    [ClassDataSource<NullArgumentsStaticPropertyFixture>]
    public async Task Arguments_Null_Overrides_A_Static_Property_Default(NullArgumentsStaticPropertyFixture fixture)
        => await Assert.That(NullArgumentsStaticPropertyFixture.Value).IsNull();

    public class ReadableFixture
    {
        public Dependency? Stored { get; protected set; }

        [ClassDataSource<Dependency>]
        public virtual Dependency? Child { get => Stored; set => Stored = value; }
    }

    public class RetiredGetterFixture : ReadableFixture
    {
        public override Dependency? Child
        {
            [Obsolete("Retired", true)] get => Stored;
            set => Stored = value;
        }
    }

    public class OwnRetiredGetterFixture
    {
        public Dependency? Stored { get; private set; }

        [ClassDataSource<Dependency>]
        public Dependency? Child
        {
            [Obsolete("Retired", true)] get => Stored;
            set => Stored = value;
        }
    }

    public class PrivateGetterFixture
    {
        [ClassDataSource<Dependency>]
        public Dependency? Child { private get; set; }

        public Dependency? Peek() => Child;
    }

    public class HiddenFixture
    {
        [ClassDataSource<Dependency>]
        public Dependency? Child { get; set; }
    }

    public class HidingFixture : HiddenFixture
    {
        public new Dependency? Child { get; set; }
    }

    public class UnannotatedFixture
    {
        public Dependency? Stored { get; protected set; }

        public virtual Dependency? Child { get => Stored; set => Stored = value; }
    }

    public class SetterOnlyFixture : UnannotatedFixture
    {
        [ClassDataSource<Dependency>]
        public override Dependency? Child { set => Stored = value; }
    }

    public class WriteOnlyFixture
    {
        public int Stored { get; private set; }

        [Arguments(5)]
        public int Value { set => Stored = value; }
    }

    public class InitFixture
    {
        [ClassDataSource<Dependency>]
        public virtual Dependency? Child { get; init; }
    }

    public class InitOverrideFixture : InitFixture
    {
        private readonly Dependency? _child;

        public int Calls { get; private set; }

        public override Dependency? Child { get => _child; init { Calls++; _child = value; } }
    }

    public class GenericInitFixture<T> where T : class
    {
        [ClassDataSource<Dependency>]
        public virtual T? Child { get; init; }
    }

    public class GenericInitOverrideFixture : GenericInitFixture<Dependency>
    {
        private readonly Dependency? _child;

        public int Calls { get; private set; }

        public override Dependency? Child { get => _child; init { Calls++; _child = value; } }
    }

    public class InitBodyFixture
    {
        private readonly Dependency? _child;

        [ClassDataSource<Dependency>]
        public Dependency? Child { get => _child; init => _child = value; }
    }

    public class NullableInitFixture
    {
        [Arguments(4)]
        public int? Value { get; init; }
    }

    public class NullArgumentsPropertyFixture
    {
        [Arguments(null)]
        public string? Value { get; set; } = "default";
    }

    public class NullArgumentsStaticPropertyFixture
    {
        [Arguments(null)]
        public static string? Value { get; set; } = "default";
    }
}
