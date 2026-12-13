using Microsoft.Extensions.Logging;
using TUnit.Mocks;
using TUnit.Mocks.Exceptions;
using TUnit.Mocks.Logging;

namespace TUnit.Mocks.Logging.Tests;

public class MockLoggerTests
{
    [Test]
    public async Task CapturesLogEntries()
    {
        var logger = Mock.Logger();

        logger.LogInformation("Hello {Name}", "World");

        await Assert.That(logger.Entries).Count().IsEqualTo(1);
    }

    [Test]
    public async Task CapturesLogLevel()
    {
        var logger = Mock.Logger();

        logger.LogWarning("warning message");

        await Assert.That(logger.Entries[0].LogLevel).IsEqualTo(LogLevel.Warning);
    }

    [Test]
    public async Task CapturesFormattedMessage()
    {
        var logger = Mock.Logger();

        logger.LogInformation("User {UserId} logged in", 42);

        await Assert.That(logger.Entries[0].Message).Contains("42");
    }

    [Test]
    public async Task CapturesException()
    {
        var logger = Mock.Logger();
        var ex = new InvalidOperationException("test error");

        logger.LogError(ex, "Something failed");

        await Assert.That(logger.Entries[0].Exception).IsNotNull().And.IsTypeOf<InvalidOperationException>();
    }

    [Test]
    public async Task LatestEntryReturnsLastEntry()
    {
        var logger = Mock.Logger();

        logger.LogInformation("first");
        logger.LogWarning("second");
        logger.LogError("third");

        await Assert.That(logger.LatestEntry).IsNotNull();
        await Assert.That(logger.LatestEntry!.Message).IsEqualTo("third");
    }

    [Test]
    public async Task LatestEntryReturnsNullWhenEmpty()
    {
        var logger = Mock.Logger();

        await Assert.That(logger.LatestEntry).IsNull();
    }

    [Test]
    public async Task ClearRemovesAllEntries()
    {
        var logger = Mock.Logger();

        logger.LogInformation("one");
        logger.LogInformation("two");
        logger.Clear();

        await Assert.That(logger.Entries).Count().IsEqualTo(0);
    }

    [Test]
    public async Task IsEnabledAlwaysReturnsTrue()
    {
        var logger = Mock.Logger();

        await Assert.That(logger.IsEnabled(LogLevel.Trace)).IsTrue();
        await Assert.That(logger.IsEnabled(LogLevel.None)).IsTrue();
    }

    [Test]
    public async Task BeginScopeReturnsDisposable()
    {
        var logger = Mock.Logger();

        using var scope = logger.BeginScope("test scope");

        await Assert.That(scope).IsNotNull();
    }

    [Test]
    public async Task CapturesStructuredPropertiesAndOriginalTemplate()
    {
        var logger = Mock.Logger();
        logger.LogWarning("Mismatch {Field} expected {Expected}", "Bids[0].Amount", 42);

        var properties = logger.Entries[0].Properties;
        await Assert.That(properties["Field"]).IsEqualTo("Bids[0].Amount");
        await Assert.That(properties["Expected"]).IsEqualTo(42);
        await Assert.That(properties["{OriginalFormat}"]).IsEqualTo("Mismatch {Field} expected {Expected}");
    }

    [Test]
    public async Task SnapshotsMutableStateAndNestedScopesAtLogTime()
    {
        var logger = Mock.Logger();
        var outer = new Dictionary<string, object?> { ["Tenant"] = "uk", ["Request"] = 7 };
        var state = new Dictionary<string, object?> { ["Attempt"] = 1 };
        using (logger.BeginScope(outer))
        {
            using (logger.BeginScope("Tenant {Tenant}", "us"))
            {
                logger.Log(LogLevel.Warning, default, state, null, (_, _) => "first");
            }
            outer["Request"] = 8;
            state["Attempt"] = 2;
            logger.LogInformation("second");
        }
        using (logger.BeginScope("plain scope"))
        {
            logger.Log(LogLevel.Information, default, "plain state", null, (s, _) => s);
        }

        var entries = logger.Entries;
        await Assert.That(entries[0].Scope["Tenant"]).IsEqualTo("us");
        await Assert.That(entries[0].Scope["Request"]).IsEqualTo(7);
        await Assert.That(entries[0].Properties["Attempt"]).IsEqualTo(1);
        await Assert.That(entries[1].Scope["Tenant"]).IsEqualTo("uk");
        await Assert.That(entries[1].Scope["Request"]).IsEqualTo(8);
        await Assert.That(entries[2].Scope.Count).IsEqualTo(0);
        await Assert.That(entries[2].Properties.Count).IsEqualTo(0);
        var scopes = logger.Scopes;
        await Assert.That(scopes).Count().IsEqualTo(3);
        await Assert.That(scopes[0]).IsSameReferenceAs(outer);
        await Assert.That(scopes[1].ToString()).IsEqualTo("Tenant us");
        await Assert.That(scopes[2]).IsEqualTo("plain scope");
    }

    [Test]
    public async Task ChildScopeFlowsAcrossAwaitAndStaysInChildContext()
    {
        var logger = Mock.Logger();
        using var outer = logger.BeginScope("Request {Request}", 42);
        var resumeChild = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task LogInChild()
        {
            using var inner = logger.BeginScope("Child {Child}", true);
            await resumeChild.Task;
            logger.LogInformation("child");
        }

        var child = LogInChild();
        logger.LogInformation("parent");
        resumeChild.SetResult();
        await child;

        logger.VerifyLog().WithScopeProperty("Request", 42).WasCalled(Times.Exactly(2));
        logger.VerifyLog().WithMessage("parent").WithScopeProperty("Child", true).WasNeverCalled();
        logger.VerifyLog().WithMessage("child").WithScopeProperty("Child", true).WasCalled(Times.Once);
    }

    [Test]
    public async Task ClearResetsHistoryWhileKeepingActiveScope()
    {
        var logger = Mock.Logger();
        using var scope = logger.BeginScope("Tenant {Tenant}", "uk");
        logger.Clear();
        logger.LogInformation("after clear");

        await Assert.That(logger.Scopes).Count().IsEqualTo(0);
        logger.VerifyLog().WithScopeProperty("Tenant", "uk").WasCalled(Times.Once);
    }

    [Test]
    public async Task GenericLoggerHasCategoryName()
    {
        var logger = Mock.Logger<MockLoggerTests>();

        logger.LogInformation("test");

        await Assert.That(logger.Entries[0].CategoryName).IsEqualTo(typeof(MockLoggerTests).FullName!);
    }

    [Test]
    public async Task GenericLoggerImplementsILoggerOfT()
    {
        ILogger<MockLoggerTests> logger = Mock.Logger<MockLoggerTests>();

        logger.LogInformation("typed logger test");

        var mockLogger = (MockLogger<MockLoggerTests>)logger;
        await Assert.That(mockLogger.Entries).Count().IsEqualTo(1);
    }
}
