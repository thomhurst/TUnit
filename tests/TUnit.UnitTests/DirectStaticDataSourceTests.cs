namespace TUnit.UnitTests;

public class DirectStaticDataSourceTests
{
    [DirectSource]
    public static string? Shared { get; set; }

    [Test]
    [Repeat(2)]
    public async Task Direct_IDataSource_Static_Is_Initialized()
    {
        await Assert.That(Shared).IsEqualTo("direct");
        await Assert.That(DirectSourceAttribute.ResolutionCount).IsEqualTo(1);
    }

    public sealed class DirectSourceAttribute : Attribute, IDataSourceAttribute
    {
        private static int _resolutionCount;
        public static int ResolutionCount => _resolutionCount;
        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }

        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata metadata)
        {
            Interlocked.Increment(ref _resolutionCount);
            yield return () => Task.FromResult<object?[]?>(["direct"]);
            await Task.CompletedTask;
        }
    }
}
