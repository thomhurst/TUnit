using TUnit.Assertions.Core;
using TUnit.Assertions.Sources;

namespace TUnit.Assertions.Tests;

public class PassingAssertionTests
{
    [Test]
    public async Task ExpressionRetainsCallerArgumentsAndSubsequentMutations()
    {
        var source = new ValueAssertion<int>(42, "answer");
        var expected = 42;
        var comparer = EqualityComparer<int>.Default;
        await source.IsEqualTo(expected, comparer);

        var builder = source.Context.ExpressionBuilder;
        await Assert.That(builder.ToString()).IsEqualTo("Assert.That(answer).IsEqualTo(expected, comparer)");
        builder.Append(".Custom()");
        await source.IsEqualTo(expected);
        await Assert.That(builder.ToString()).IsEqualTo("Assert.That(answer).IsEqualTo(expected, comparer).Custom().IsEqualTo(expected)");
    }

    [Test]
    public async Task ChainedFailureIncludesDeferredFirstCall()
    {
        var source = new ValueAssertion<int>(42, null);
        var failure = await Assert.ThrowsAsync<AssertionException>(async () =>
            await source.IsEqualTo(42).And.IsEqualTo(0));

        await Assert.That(failure!.Message).Contains("Assert.That(?).IsEqualTo(42).And.IsEqualTo(0)");
    }

    [Test]
    public async Task ImmediateTimingIsStableAcrossMetadataAndContext()
    {
        var source = new ValueAssertion<int>(42, "answer");
        var check = new Probe(source.Context, Task.FromResult(AssertionResult.Passed));
        var value = await check;

        await Assert.That(value).IsEqualTo(42);
        await Assert.That(check.Metadata.Duration).IsEqualTo(TimeSpan.Zero);
        var start = check.Metadata.StartTime;
        await Assert.That(start).IsNotEqualTo(default(DateTimeOffset));
        await Assert.That(check.Metadata.EndTime).IsEqualTo(start);
        await Assert.That(source.Context.GetTiming()).IsEqualTo((start, start));
    }

    [Test]
    public async Task ConcurrentMetadataReadersShareOneImmediateTimestamp()
    {
        var source = new ValueAssertion<int>(42, "answer");
        var check = new Probe(source.Context, Task.FromResult(AssertionResult.Passed));
        await check;

        var start = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var readers = Enumerable.Range(0, 16).Select(async _ =>
        {
            var metadata = check.Metadata;
            await start.Task;
            return (metadata.StartTime, metadata.EndTime);
        }).ToArray();

        start.SetResult(true);
        var results = await Task.WhenAll(readers);
        var timestamp = source.Context.GetTiming().Start;
        await Assert.That(timestamp).IsNotEqualTo(default(DateTimeOffset));
        foreach (var result in results)
        {
            await Assert.That(result).IsEqualTo((timestamp, timestamp));
        }
    }

    [Test]
    public async Task DefaultMetadataHasZeroDurationAndDefaultTimestamps()
    {
        var metadata = default(EvaluationMetadata<int>);
        await Assert.That(metadata.StartTime).IsEqualTo(default(DateTimeOffset));
        await Assert.That(metadata.EndTime).IsEqualTo(default(DateTimeOffset));
        await Assert.That(metadata.Duration).IsEqualTo(TimeSpan.Zero);
    }

    [Test]
    public async Task IncompleteCheckRunsOnceAndPropagatesFailure()
    {
        var completion = new TaskCompletionSource<AssertionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var check = new Probe(new ValueAssertion<int>(42, "answer").Context, completion.Task);
        var pending = check.AssertAsync();
        completion.SetResult(AssertionResult.Failed("rejected"));

        var failure = await Assert.ThrowsAsync<AssertionException>(async () => await pending);
        await Assert.That(failure!.Message).Contains("rejected");
        await Assert.That(check.Calls).IsEqualTo(1);
    }

    private sealed class Probe(AssertionContext<int> context, Task<AssertionResult> result) : Assertion<int>(context)
    {
        public EvaluationMetadata<int> Metadata { get; private set; }
        public int Calls { get; private set; }

        protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<int> metadata)
        {
            Calls++;
            Metadata = metadata;
            return result;
        }

        protected override string GetExpectation() => "to pass";
    }
}
