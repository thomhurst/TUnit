namespace TUnit.UnitTests;

/// <summary>
/// The data sources on a static fixture run once, including those whose value cannot show that they already ran.
/// </summary>
public class StaticFixtureNestedDataTests
{
    [ClassDataSource<Fixture>]
    public static Fixture Shared { get; set; } = null!;

    [Test]
    public async Task Value_Type_Source_Runs_Once() => await Assert.That(NumberAttribute.Calls.Value).IsEqualTo(1);

    [Test]
    public async Task Null_Source_Runs_Once() => await Assert.That(NullAttribute.Calls.Value).IsEqualTo(1);

    public class Fixture
    {
        [Number]
        public int Number { get; set; }

        [Null]
        public string? Text { get; set; }
    }

    public sealed class NumberAttribute : DataSourceGeneratorAttribute<int>
    {
        public static readonly SessionCounter Calls = new();

        protected override IEnumerable<Func<int>> GenerateDataSources(DataGeneratorMetadata dataGeneratorMetadata)
        {
            yield return static () => Calls.Increment();
        }
    }

    public sealed class NullAttribute : DataSourceGeneratorAttribute<string?>
    {
        public static readonly SessionCounter Calls = new();

        protected override IEnumerable<Func<string?>> GenerateDataSources(DataGeneratorMetadata dataGeneratorMetadata)
        {
            yield return static () =>
            {
                Calls.Increment();
                return null;
            };
        }
    }
}
