using Microsoft.Testing.Extensions.TrxReport.Abstractions;
using Microsoft.Testing.Platform.CommandLine;
using Microsoft.Testing.Platform.Extensions;
using Microsoft.Testing.Platform.Extensions.Messages;
using Microsoft.Testing.Platform.Extensions.TestFramework;
using Microsoft.Testing.Platform.Services;
using Microsoft.Testing.Platform.TestHost;
using TUnit.Core;
using TUnit.Core.Settings;
using TUnit.Engine.CommandLineProviders;
using TUnit.Engine.Enums;
using TUnit.Engine.Exceptions;
using TUnit.Engine.Extensions;
using TUnit.Engine.Reporters;
using TUnit.Engine.Services;

#pragma warning disable TPEXP

namespace TUnit.Engine;

internal class TUnitMessageBus(IExtension extension, ICommandLineOptions commandLineOptions, VerbosityService verbosityService, IServiceProvider serviceProvider, ExecuteRequestContext context) : ITUnitMessageBus, IDataProducer
{
    private static readonly Type[] _dataTypesProduced = [typeof(TestNodeUpdateMessage), typeof(SessionFileArtifact), typeof(UnobservedTaskExceptionsData)];

    private readonly SessionUid _sessionSessionUid = context.Request.Session.SessionUid;

#if NET
    internal ImpactSession? Impact { get; set; }
#endif
    private bool? _isConsole;
    private bool IsConsole => _isConsole ??= serviceProvider.IsConsoleClient();

    // Tests created by expanding a deferred-enumeration placeholder (or runtime variants) carry a
    // ParentTestId; surfacing it as the MTP parentTestNodeUid makes IDEs nest them under that node.
    private TestNodeUpdateMessage CreateUpdateMessage(TestContext testContext, TestNode testNode)
    {
        var parentTestId = testContext.ParentTestId;

        return parentTestId is null
            ? new TestNodeUpdateMessage(_sessionSessionUid, testNode)
            : new TestNodeUpdateMessage(_sessionSessionUid, testNode, new TestNodeUid(parentTestId));
    }

    public ValueTask Discovered(TestContext testContext)
    {
        if (testContext.IsNotDiscoverable)
        {
            return ValueTask.CompletedTask;
        }

        return new ValueTask(context.MessageBus.PublishAsync(this,
            CreateUpdateMessage(testContext, testContext.ToTestNode(DiscoveredTestNodeStateProperty.CachedInstance))));
    }

    public ValueTask InProgress(TestContext testContext)
    {
        return new ValueTask(context.MessageBus.PublishAsync(this,
            CreateUpdateMessage(testContext, testContext.ToTestNode(InProgressTestNodeStateProperty.CachedInstance))));
    }

    public ValueTask Passed(TestContext testContext, DateTimeOffset start)
    {
#if NET
        Impact?.Completed(testContext, failed: false);
#endif
        if (!testContext.ReportResult)
        {
            return ValueTask.CompletedTask;
        }

        var testNode = testContext.ToTestNode(PassedTestNodeStateProperty.CachedInstance);

        return new ValueTask(context.MessageBus.PublishAsync(this, CreateUpdateMessage(testContext, testNode)));
    }

    public ValueTask Failed(TestContext testContext, Exception exception, DateTimeOffset start)
    {
#if NET
        Impact?.Completed(testContext, failed: true);
#endif
        if (!testContext.ReportResult)
        {
            return ValueTask.CompletedTask;
        }

        exception = SimplifyStacktrace(exception);

        var duration = testContext.Execution.TestEnd - testContext.Execution.TestStart;

        var updateType = GetFailureStateProperty(exception, testContext.Metadata.TestDetails.Timeout,
            duration ?? TimeSpan.Zero, IsConsole);

        var testNode = testContext.ToTestNode(updateType);

        return new ValueTask(context.MessageBus.PublishAsync(this, CreateUpdateMessage(testContext, testNode)));
    }

    private Exception SimplifyStacktrace(Exception exception)
    {
        // Check both the legacy --detailed-stacktrace flag and the new verbosity system
        if (commandLineOptions.IsOptionSet(DetailedStacktraceCommandProvider.DetailedStackTrace) ||
            TUnitSettings.Default.Display.DetailedStackTrace ||
            verbosityService?.ShowDetailedStackTrace == true)
        {
            return exception;
        }

        if (IsConsole)
        {
            // It's only really spammy in a console environment.
            // In an IDE, every test has their own output window, so it's not as spammy.
            return new TestFailedException(exception);
        }

        return exception;
    }

    public ValueTask Skipped(TestContext testContext, string reason)
    {
#if NET
        Impact?.Skipped(testContext, cancelled: false);
#endif
        var testNode = testContext.ToTestNode(new SkippedTestNodeStateProperty(reason));

        return new ValueTask(context.MessageBus.PublishAsync(this, CreateUpdateMessage(testContext, testNode)));
    }

    public ValueTask Cancelled(TestContext testContext, DateTimeOffset start, IReadOnlyList<Artifact>? artifacts = null)
    {
#if NET
        Impact?.Skipped(testContext, cancelled: true);
#endif
#pragma warning disable CS0618, MTP0001 // Retained for TUnit's own cancellation reporters
        var testNode = testContext.ToTestNode(new CancelledTestNodeStateProperty(), artifacts);
#pragma warning restore CS0618, MTP0001

        return new ValueTask(context.MessageBus.PublishAsync(this, CreateUpdateMessage(testContext, testNode)));
    }

    public ValueTask SessionArtifact(Artifact artifact)
    {
        return new ValueTask(context.MessageBus.PublishAsync(this,
            new SessionFileArtifact(
                context.Request.Session.SessionUid,
                artifact.File,
                artifact.DisplayName,
                artifact.Description
            )
        ));
    }

    public ValueTask UnobservedTaskExceptions(IReadOnlyList<Exception> exceptions)
    {
        return new ValueTask(context.MessageBus.PublishAsync(this,
            new UnobservedTaskExceptionsData(_sessionSessionUid, exceptions)));
    }

    /// <summary>
    /// Reports an unobserved task exception as a failed result of its own. Used when the run is
    /// set to fail on these exceptions, so the failure reaches TRX, IDEs and the exit code.
    /// </summary>
    public ValueTask UnobservedTaskExceptionFailed(Exception exception)
    {
        // Same fold as the unhandled-exception node in TUnitTestFramework: TRX needs a type name
        // for a node without test method metadata, and an explicit exception property for the cause.
        var folded = FlattenedException.Wrap(exception);

        var testNode = new TestNode
        {
            DisplayName = $"Unobserved task exception - {exception.GetType().Name}: {exception.Message}",
            Uid = new TestNodeUid(Guid.NewGuid().ToString()),
            Properties = new PropertyBag(
                GetFailureStateProperty(exception, timeout: null, TimeSpan.Zero, IsConsole),
                new TrxFullyQualifiedTypeNameProperty(typeof(TUnitMessageBus).FullName!),
                new TrxExceptionProperty(folded.Message,
                    string.IsNullOrEmpty(folded.StackTrace) ? null : folded.StackTrace))
        };

        return new ValueTask(context.MessageBus.PublishAsync(this, new TestNodeUpdateMessage(_sessionSessionUid, testNode)));
    }

    public ValueTask PublishOutputUpdate(TestNode testNode)
    {
        return new ValueTask(context.MessageBus.PublishAsync(this, new TestNodeUpdateMessage(
            sessionUid: _sessionSessionUid,
            testNode: testNode
        )));
    }

    internal static TestNodeStateProperty GetFailureStateProperty(Exception e, TimeSpan? timeout, TimeSpan duration, bool isConsole)
    {
        // Unwrap AggregateException once so all downstream logic sees the real cause
        var unwrapped = e is AggregateException { InnerExceptions.Count: > 0 } agg
            ? agg.InnerExceptions[0]
            : e;

        var category = FailureCategorizer.Categorize(unwrapped);
        var categoryLabel = FailureCategorizer.GetLabel(category);

        // A multi-member AggregateException (e.g. several failing [After] hooks) is reported whole so
        // every sibling is listed; a single-member one stays reduced to its real cause. This applies
        // to console runs too: with --detailed-stacktrace the aggregate arrives unwrapped, and MTP's
        // terminal reporter flattens a top-level aggregate itself.
        var reportedRoot = e is AggregateException { InnerExceptions.Count: > 1 } ? e : unwrapped;

        // MTP's server-mode (IDE) serializer only transmits Exception.Message and Exception.StackTrace,
        // never the InnerException chain, so Rider/VS showed just the outermost exception (#1327).
        // Fold the chain into those two members for IDE clients only. The console keeps the raw
        // exception because MTP's terminal reporter already renders the chain from InnerException,
        // labels error/timeout outcomes with the exception's runtime type (which would otherwise
        // read FlattenedException), and gives each inner exception its own highlighted block.
        var reported = isConsole ? reportedRoot : FlattenedException.Wrap(reportedRoot);

        if (category == FailureCategory.Timeout
            && timeout != null
            && duration >= timeout.Value)
        {
            var explanation = $"[{categoryLabel}] Test timed out after {timeout.Value.TotalMilliseconds}ms";

            if (!isConsole)
            {
                // IDE clients receive the explanation instead of Exception.Message. Include the
                // complete reported root so both cancellation diagnostics and aggregate siblings survive.
                explanation = $"{explanation}{Environment.NewLine}{reported.Message}";
            }
            else
            {
                var diagnosticException = unwrapped.InnerException
                    ?? (unwrapped is OperationCanceledException and not TaskCanceledException ? unwrapped : null);

                if (diagnosticException is not null)
                {
                    explanation = $"{explanation}{Environment.NewLine}{diagnosticException.Message}";
                }
            }

            return new TimeoutTestNodeStateProperty(reported, explanation);
        }

        if (category == FailureCategory.Assertion)
        {
            return new FailedTestNodeStateProperty(reported, $"[{categoryLabel}] {reported.Message}");
        }

        return new ErrorTestNodeStateProperty(reported, $"[{categoryLabel}] {reported.Message}");
    }

    public Task<bool> IsEnabledAsync()
    {
        return extension.IsEnabledAsync();
    }

    public string Uid => extension.Uid;

    public string Version => extension.Version;

    public string DisplayName => extension.DisplayName;

    public string Description => extension.Description;

    public Type[] DataTypesProduced => _dataTypesProduced;
}
