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

    [AsyncValueSource]
    public static string? Awaited { get; set; }

    [AsyncValueSource]
    public static Task<string>? Unawaited { get; set; }

    [Test]
    public async Task A_Task_In_A_Row_Is_Awaited_Unless_The_Property_Is_A_Task()
    {
        await Assert.That(Awaited).IsEqualTo("async");
        await Assert.That(await Unawaited!).IsEqualTo("async");
    }

    public sealed class AsyncValueSourceAttribute : Attribute, IDataSourceAttribute
    {
        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }

        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata metadata)
        {
            yield return static () => Task.FromResult<object?[]?>([CreateAsync()]);
            await Task.CompletedTask;
        }

        private static async Task<string> CreateAsync()
        {
            await Task.Yield();
            return "async";
        }
    }

    public sealed class DirectSourceAttribute : Attribute, IDataSourceAttribute
    {
        private static readonly SessionCounter _resolutionCount = new();
        public static int ResolutionCount => _resolutionCount.Value;
        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }

        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata metadata)
        {
            _resolutionCount.Increment();
            yield return () => Task.FromResult<object?[]?>(["direct"]);
            await Task.CompletedTask;
        }
    }
}
