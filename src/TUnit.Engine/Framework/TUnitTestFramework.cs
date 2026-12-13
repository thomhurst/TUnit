using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Testing.Extensions.TrxReport.Abstractions;
using Microsoft.Testing.Platform.Capabilities.TestFramework;
using Microsoft.Testing.Platform.Extensions;
using Microsoft.Testing.Platform.Extensions.Messages;
using Microsoft.Testing.Platform.Extensions.TestFramework;
using Microsoft.Testing.Platform.Requests;
using TUnit.Core;
using TUnit.Engine.Exceptions;
using TUnit.Engine.Services;

namespace TUnit.Engine.Framework;

/// Unified test framework with ExecutionContext handling and global exception management
internal sealed class TUnitTestFramework : ITestFramework, IDataProducer
{
    private readonly IExtension _extension;
    private readonly IServiceProvider _frameworkServiceProvider;
    private readonly ITestFrameworkCapabilities _capabilities;
    private readonly ConcurrentDictionary<string, TUnitServiceProvider> _serviceProvidersPerSession = new();
    private readonly IRequestHandler _requestHandler;

    public TUnitTestFramework(
        IExtension extension,
        IServiceProvider frameworkServiceProvider,
        ITestFrameworkCapabilities capabilities)
    {
        _extension = extension;
        _frameworkServiceProvider = frameworkServiceProvider;
        _capabilities = capabilities;
        _requestHandler = new TestRequestHandler();
    }

    public string Uid => _extension.Uid;
    public string Version => _extension.Version;
    public string DisplayName => _extension.DisplayName;
    public string Description => _extension.Description;
    public Type[] DataTypesProduced => [typeof(TestNodeUpdateMessage)];

    public Task<bool> IsEnabledAsync() => _extension.IsEnabledAsync();

    public Task<CreateTestSessionResult> CreateTestSessionAsync(CreateTestSessionContext context)
    {
        return Task.FromResult(new CreateTestSessionResult { IsSuccess = true });
    }

    [UnconditionalSuppressMessage("Trimming", "IL2046", Justification = "Reflection mode is not used in AOT/trimmed scenarios")]
    [UnconditionalSuppressMessage("AOT", "IL3051", Justification = "Reflection mode is not used in AOT scenarios")]
    public async Task ExecuteRequestAsync(ExecuteRequestContext context)
    {
        TestSessionContext? sessionContext = null;

        try
        {
            var serviceProvider = GetOrCreateServiceProvider(context);
            serviceProvider.LogSinks.BeginRequest();

            // Install contexts before init runs so anything reading GlobalContext.Current
            // sees the populated instance instead of the lazy fallback (null TestFilter).
            GlobalContext.Current = serviceProvider.ContextProvider.GlobalContext;
            GlobalContext.Current.GlobalLogger = serviceProvider.Logger;
            BeforeTestDiscoveryContext.Current = serviceProvider.ContextProvider.BeforeTestDiscoveryContext;
            TestDiscoveryContext.Current = serviceProvider.ContextProvider.TestDiscoveryContext;
            // Expose the engine-wide abort token on the session context so session-scoped
            // fixtures (containers, Aspire apps, etc.) can observe run cancellation and tear
            // themselves down.
            serviceProvider.ContextProvider.TestSessionContext.SessionCancellationToken = serviceProvider.CancellationToken.Token;
            TestSessionContext.Current = serviceProvider.ContextProvider.TestSessionContext;

            sessionContext = serviceProvider.ContextProvider.TestSessionContext;
            UnobservedTaskExceptionTracker.Register(sessionContext);

            serviceProvider.Initializer.Initialize();

            await serviceProvider.HookDelegateBuilder.InitializeAsync();

            // Link the platform's run-abort token (IDE stop, CI runner cancel, --abort) so it
            // flows through the engine token to session-scoped fixtures, alongside the OS signal
            // handlers (Ctrl+C / process exit) wired up inside Initialise.
            serviceProvider.CancellationToken.Initialise(context.CancellationToken);

            await _requestHandler.HandleRequestAsync((TestExecutionRequest) context.Request, serviceProvider, context, GetFilter(context));

            // Cancellation does not always surface as an exception (a run can wind down cleanly),
            // but a run stopped by SIGTERM must never report success.
            if (serviceProvider.CancellationToken.TerminationSignalReceived)
            {
                await serviceProvider.Logger.LogErrorAsync(SigtermMessage);
                serviceProvider.SessionFailed = true;
            }
        }
        catch (Exception e) when (IsCancellationException(e))
        {
            var serviceProvider = GetOrCreateServiceProvider(context);

            if (!context.CancellationToken.IsCancellationRequested && serviceProvider.CancellationToken.TerminationSignalReceived)
            {
                // MTP only treats the exception as a cancellation when its own token fired, which
                // SIGTERM does not do; re-throwing would crash the host. Fail the session instead.
                await serviceProvider.Logger.LogErrorAsync(SigtermMessage);
                serviceProvider.SessionFailed = true;
                return;
            }

            if (!context.CancellationToken.IsCancellationRequested)
            {
                // Fail-fast (or the engine's own cancellation) fired without the platform's token,
                // so, as with SIGTERM above, MTP would treat a re-thrown cancellation as unhandled
                // and crash the host. The tests that ran are already reported; fail the session.
                await serviceProvider.Logger.LogErrorAsync(serviceProvider.FailFastCancellationSource.IsCancellationRequested
                    ? "Test execution stopped due to fail-fast."
                    : "The test run was cancelled.");
                serviceProvider.SessionFailed = true;
                return;
            }

            await serviceProvider.Logger.LogErrorAsync("The test run was cancelled.");

            // Re-throw is safe here: MTP handles OperationCanceledException specially when its own
            // token was cancelled.
            throw;
        }
        catch (Exception e)
        {
            var serviceProvider = GetOrCreateServiceProvider(context);
            await serviceProvider.Logger.LogErrorAsync(e);
            await ReportUnhandledException(context, e);

            // Do NOT re-throw — MTP hosts expect errors via CloseTestSessionResult,
            // not propagated exceptions. Re-throwing breaks JSON-RPC transports (#5263).
            serviceProvider.SessionFailed = true;
        }
        finally
        {
            if (sessionContext is not null)
            {
                UnobservedTaskExceptionTracker.Unregister(sessionContext);
            }

            context.Complete();
        }
    }

    public async Task<CloseTestSessionResult> CloseTestSessionAsync(CloseTestSessionContext context)
    {
        bool isSuccess = true;

        if (_serviceProvidersPerSession.TryRemove(context.SessionUid.Value, out var serviceProvider))
        {
            // TerminationSignalReceived too: SIGTERM can arrive after the request finished but before
            // the host closes the session, and a terminated run must never report success.
            if (serviceProvider.SessionFailed || serviceProvider.CancellationToken.TerminationSignalReceived)
            {
                isSuccess = false;
            }

            await serviceProvider.DisposeAsync().ConfigureAwait(false);
        }

        return new CloseTestSessionResult { IsSuccess = isSuccess };
    }

    private TUnitServiceProvider GetOrCreateServiceProvider(ExecuteRequestContext context)
    {
        return _serviceProvidersPerSession.GetOrAdd(
            context.Request.Session.SessionUid.Value,
            _ => new TUnitServiceProvider(
                _extension,
                context,
                GetFilter(context),
                context.MessageBus,
                _frameworkServiceProvider,
                _capabilities));
    }

    private const string SigtermMessage = "The test run was cancelled by SIGTERM.";

    private static bool IsCancellationException(Exception e)
    {
        return e is TaskCanceledException or OperationCanceledException;
    }

    private async Task ReportUnhandledException(ExecuteRequestContext context, Exception exception)
    {
        // Same IDE fold as TUnitMessageBus.GetFailureStateProperty: server-mode clients only see
        // Exception.Message and Exception.StackTrace, so a discovery hook failure would otherwise
        // lose its cause (#1327).
        var folded = FlattenedException.Wrap(exception);
        var reported = _frameworkServiceProvider.IsConsoleClient()
            ? exception
            : folded;

        await context.MessageBus.PublishAsync(
            dataProducer: this,
            data: new TestNodeUpdateMessage(
                sessionUid: context.Request.Session.SessionUid,
                testNode: new TestNode
                {
                    DisplayName = $"Unhandled exception - {exception.GetType().Name}: {exception.Message}",
                    Uid = new TestNodeUid(Guid.NewGuid().ToString()),
                    // This synthetic node has no test method metadata. TRX still needs a type name
                    // to write the report, and an explicit exception property to retain the cause.
                    Properties = new PropertyBag(
                        new ErrorTestNodeStateProperty(reported),
                        new TrxFullyQualifiedTypeNameProperty(typeof(TUnitTestFramework).FullName!),
                        new TrxExceptionProperty(folded.Message,
                            string.IsNullOrEmpty(folded.StackTrace) ? null : folded.StackTrace))
                }));
    }

    private ITestExecutionFilter? GetFilter(ExecuteRequestContext context)
    {
        if (context.Request is RunTestExecutionRequest runRequest)
        {
            return runRequest.Filter;
        }

        if (context.Request is DiscoverTestExecutionRequest discoverTestExecutionRequest)
        {
            return discoverTestExecutionRequest.Filter;
        }

        return null;
    }
}
