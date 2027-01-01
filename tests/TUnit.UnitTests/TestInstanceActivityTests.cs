#if NET

using System.Collections.Concurrent;
using System.Diagnostics;
using NSubstitute;
using TUnit.Core;
using TUnit.Core.Interfaces;
using TUnit.Engine.Reporters.Html;
using TUnit.Engine.Services.TestExecution;

namespace TUnit.UnitTests;

public class TestInstanceActivityTests
{
    [Test]
    public async Task PlainInstanceHasNoDisposalSpan()
    {
        var result = await RunAttempt(new PlainFixture());
        await Assert.That(result.Disposals).IsEmpty();
    }

    [Test]
    public async Task DisposableInstanceIsDisposedOnceWithOneSpan()
    {
        var fixture = new SyncFixture();
        var result = await RunAttempt(fixture);
        await Assert.That(fixture.Calls).IsEqualTo(1);
        await Assert.That(result.Disposals.Single().OperationName).IsEqualTo("dispose TestInstanceActivityTests.SyncFixture");
    }

    [Test]
    public async Task AsyncDisposableInstanceIsDisposedOnceWithOneSpan()
    {
        var fixture = new AsyncFixture();
        var result = await RunAttempt(fixture);
        await Assert.That(fixture.Calls).IsEqualTo(1);
        await Assert.That(result.Disposals.Single().OperationName).IsEqualTo("dispose TestInstanceActivityTests.AsyncFixture");
    }

    [Test]
    public async Task PlainInstanceStillDispatchesDisposalToExecutor()
    {
        var executor = Substitute.For<ITestExecutor, ITestInstanceExecutor>();
        var calls = 0;
        ((ITestInstanceExecutor)executor).DisposeTestInstance(Arg.Any<TestContext>(), Arg.Any<Func<ValueTask>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                calls++;
                return call.Arg<Func<ValueTask>>()();
            });

        var result = await RunAttempt(new PlainFixture(), executor);
        await Assert.That(calls).IsEqualTo(1);
        await Assert.That(result.Disposals).IsEmpty();
    }

    [Test]
    public async Task ThrowingDisposalMarksOnlyTheDisposalSpan()
    {
        var result = await RunAttempt(new ThrowingFixture());
        var disposal = result.Disposals.Single();
        await Assert.That(disposal.Status).IsEqualTo(ActivityStatusCode.Error);
        await Assert.That(disposal.GetTagItem("error.type")).IsEqualTo(typeof(IOException).FullName);
        await Assert.That(disposal.Events.Count()).IsEqualTo(1);
        await Assert.That(result.TestCase.Status).IsEqualTo(ActivityStatusCode.Unset);
    }

    [Test]
    public async Task ThrowingExecutorDisposalOfPlainInstanceDoesNotMarkTheTestSpan()
    {
        var executor = Substitute.For<ITestExecutor, ITestInstanceExecutor>();
        ((ITestInstanceExecutor)executor).DisposeTestInstance(Arg.Any<TestContext>(), Arg.Any<Func<ValueTask>>(), Arg.Any<CancellationToken>())
            .Returns(_ => ValueTask.FromException(new IOException("Intentional executor disposal failure")));

        var result = await RunAttempt(new PlainFixture(), executor);
        await Assert.That(result.Disposals).IsEmpty();
        await Assert.That(result.TestCase.Status).IsEqualTo(ActivityStatusCode.Unset);
    }

    [Test]
    public async Task EmptyCategoriesStayLazyAndExportAnEmptyStringArray()
    {
        var result = await RunAttempt(new PlainFixture());
        await Assert.That(result.Details.CategoriesIfCreated).IsNull();
        var categories = (string[])result.TestCase.GetTagItem(TUnitActivitySource.TagTestCategories)!;
        await Assert.That(categories.Length).IsEqualTo(0);
    }

    [Test]
    public async Task CategoriesAreAnOrderedSnapshot()
    {
        var result = await RunAttempt(new PlainFixture(), categories: ["second", "first"]);
        result.Details.Categories.Clear();
        var categories = (string[])result.TestCase.GetTagItem(TUnitActivitySource.TagTestCategories)!;
        await Assert.That(categories.SequenceEqual(["second", "first"])).IsTrue();
    }

    [Test]
    public async Task ReportFormatsEmptyAndEscapedArrays()
    {
        await Assert.That(ActivityCollector.FormatTagValue(Array.Empty<string>())).IsEqualTo("[]");
        await Assert.That(ActivityCollector.FormatTagValue(new[] { "one", "two\n" })).IsEqualTo("[\"one\",\"two\\n\"]");
    }

    [Test]
    public async Task ReadableNamesPreserveNestingAndStripGenericArity()
    {
        var name = TUnitActivitySource.GetReadableTypeName(typeof(GenericFixture<int>));
        await Assert.That(name).IsEqualTo("TestInstanceActivityTests.GenericFixture");
        await Assert.That(TUnitActivitySource.GetReadableTypeName(typeof(GenericFixture<int>))).IsSameReferenceAs(name);
    }

    private static async Task<(TestDetails Details, Activity TestCase, Activity[] Disposals)> RunAttempt(
        object fixture, ITestExecutor? executor = null, string[]? categories = null)
    {
        var coordinator = (TestCoordinator)TestContext.Current!.ServiceProvider.GetService(typeof(Engine.Interfaces.ITestCoordinator))!;
        var test = TestRunnerTests.CreateTest(Guid.NewGuid().ToString());
        var context = test.Context;
        try
        {
            context.TestDetails = new TestDetails([])
            {
                TestId = context.Id,
                TestName = test.TestId,
                ClassType = fixture.GetType(),
                ClassInstance = fixture,
                MethodName = test.TestId,
                MethodMetadata = test.Metadata.MethodMetadata,
                ReturnType = typeof(void),
                TestMethodArguments = [],
                TestClassArguments = [],
                AttributesByType = new Dictionary<Type, IReadOnlyList<Attribute>>()
            };
            if (categories is not null)
            {
                context.TestDetails.Categories.AddRange(categories);
            }

            if (executor is not null)
            {
                context.InternalDiscoveredTest = new DiscoveredTest<object> { TestContext = context, TestExecutor = executor };
            }

            var stopped = new ConcurrentDictionary<ActivitySpanId, Activity>();
            using var listener = new ActivityListener
            {
                ShouldListenTo = source => ReferenceEquals(source, TUnitActivitySource.Source),
                Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity =>
                {
                    if (Equals(activity.GetTagItem(TUnitActivitySource.TagTestId), context.Id))
                    {
                        stopped.TryAdd(activity.SpanId, activity);
                    }
                }
            };
            ActivitySource.AddActivityListener(listener);
            // As in a real run, the test span stays open until the instance has been disposed.
            using (context.Activity = Engine.TestExecutor.CreateTestActivity(context, fixture.GetType().Assembly))
            {
                await test.InvokeTestAsync(fixture, CancellationToken.None);
                await coordinator.DisposeTestInstanceWithSpanAsync(test);
            }

            var testCase = stopped.Values.Single(a => a.OperationName == TUnitActivitySource.SpanTestCase);
            return (context.TestDetails, testCase, stopped.Values.Where(a => a.OperationName.StartsWith("dispose ", StringComparison.Ordinal)).ToArray());
        }
        finally
        {
            context.RemoveFromRegistry();
        }
    }

    private sealed class PlainFixture;
    private sealed class GenericFixture<T>;

    private sealed class SyncFixture : IDisposable
    {
        public int Calls { get; private set; }
        public void Dispose() => Calls++;
    }

    private sealed class ThrowingFixture : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => throw new IOException("Intentional disposal failure");
    }

    private sealed class AsyncFixture : IAsyncDisposable
    {
        public int Calls { get; private set; }

        public ValueTask DisposeAsync()
        {
            Calls++;
            return ValueTask.CompletedTask;
        }
    }
}

#endif
