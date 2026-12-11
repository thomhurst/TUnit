using TUnit.Core;
using TUnit.Core.Tracking;
using TUnit.Engine.Logging;

namespace TUnit.Engine.Services.TestExecution;

/// <summary>
/// Raises a test's OnDispose callbacks once, after its final attempt, whether it ran, was retried,
/// was skipped or failed before it started. Data sources subscribe OnDispose while their row is fetched
/// (a dependency injection scope's disposal, for example), and every attempt reuses that row's
/// objects, so they must outlive every attempt and still be released when the test never runs (#7205).
/// </summary>
internal static class TestOnDisposeRaiser
{
    /// <summary>
    /// Raises OnDispose and releases per-test resources once, including for registered tests
    /// that never reach the coordinator. The caller reports any disposal errors.
    /// </summary>
    public static async ValueTask<List<Exception>?> RaiseOnceAsync(AbstractExecutableTest test, ObjectTracker objectTracker, TUnitFrameworkLogger logger)
    {
        if (!test.TryClaimOnDispose())
        {
            return null;
        }

        try
        {
            if (test.Context.InternalEventsIfCreated?.OnDispose is { } onDispose)
            {
                await InvokeHandlersAsync(test, onDispose, logger, "OnDispose").ConfigureAwait(false);
            }

            // Registration can acquire references before execution starts. Release roots at their
            // graph depth, then complete any untracked row scopes while the dispatcher is still alive.
            test.Context.StopHoldingSharedReferences();
            var exceptions = await objectTracker.UntrackObjects(test.Context).ConfigureAwait(false);
            if (test.Context.InternalEventsIfCreated?.DataRowScopes is { } scopes)
            {
                exceptions = await scopes.CompleteAsync(exceptions).ConfigureAwait(false);
            }

            return exceptions;
        }
        finally
        {
            await CompleteRegistrationAsync(test, logger).ConfigureAwait(false);
        }
    }

    internal static async ValueTask CleanupUnstartedTestAsync(AbstractExecutableTest test, ObjectTracker objectTracker, TUnitFrameworkLogger logger)
    {
        if (!test.TryClaimUnstartedCleanup())
        {
            return;
        }

        if (await RaiseOnceAsync(test, objectTracker, logger).ConfigureAwait(false) is { } exceptions)
        {
            foreach (var exception in exceptions)
            {
                await logger.LogErrorAsync($"Error during cleanup for unstarted test {test.TestId}: {exception}").ConfigureAwait(false);
            }
        }
    }

    internal static ValueTask CompleteRegistrationAsync(AbstractExecutableTest test, TUnitFrameworkLogger logger)
    {
        if (test.Context.TakeRegistrationCleanup() is not { } cleanup) return default;
        return InvokeHandlersAsync(test, cleanup, logger, "registration cleanup");
    }

    private static async ValueTask InvokeHandlersAsync(AbstractExecutableTest test, AsyncEvent<TestContext> handlers, TUnitFrameworkLogger logger, string phase)
    {
        foreach (var invocation in handlers.InvocationList)
        {
            try
            {
                await invocation.InvokeAsync(test.Context, test.Context).ConfigureAwait(false);
            }
            catch (Exception disposeEx)
            {
#if NET
                TUnitActivitySource.RecordException(System.Diagnostics.Activity.Current, disposeEx);
#endif
                await logger.LogErrorAsync($"Error during {phase} for {test.TestId}: {disposeEx}").ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Raises, once, the OnDispose callbacks that data sources subscribed on a builder context that no
    /// test owns: <see cref="TestSessionContext.GlobalStaticPropertyContext"/>, which static property
    /// data sources run against (and which receives the callbacks <see cref="DeferToSessionEnd"/> moves when
    /// no session is current), or the context of a class row fetch that failed before any test took it.
    /// A dependency injection scope created for a static property is disposed here, at session end,
    /// because the object tracker does not dispose the services the scope owns.
    /// No test exists, so the callbacks receive the builder context as sender and no test context.
    /// Handler exceptions are added to <paramref name="exceptions"/>.
    /// </summary>
    public static async ValueTask RaiseForSessionAsync(TestBuilderContext context, List<Exception> exceptions)
    {
        if (TestSessionContext.TakeStaticOnDispose(context) is { } onDispose)
        {
            await RaiseDetachedAsync(context, onDispose.InvocationList, exceptions).ConfigureAwait(false);
        }

        // Session/static contexts also own scopes whose factories failed before returning a value.
        if (context.EventsIfCreated?.DetachDataRowScopes() is { } scopes)
        {
            await scopes.CompleteAsync(exceptions).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Moves the OnDispose callbacks subscribed on <paramref name="context"/> to the current session's
    /// <see cref="TestSessionContext.DeferredDiscoveryOnDispose"/>, so <see cref="RaiseDeferredForSessionAsync"/>
    /// raises them once when that session ends. Reflection discovery evaluates a generic class's data sources
    /// to infer its type arguments, and every test built from that partition receives the same objects, so
    /// a dependency injection scope created there lives for the session rather than for one test (#7205).
    /// Without a current session they go to <see cref="TestSessionContext.GlobalStaticPropertyContext"/>,
    /// which the session's static property cleanup raises.
    /// </summary>
    public static void DeferToSessionEnd(TestBuilderContext context)
        => TestSessionContext.DeferOnDisposeToSessionEnd(context);

    /// <summary>
    /// Moves the OnDispose callbacks subscribed on <paramref name="events"/> to the current session, as
    /// <see cref="DeferToSessionEnd(TestBuilderContext)"/> does for a builder context.
    /// </summary>
    public static void DeferToSessionEnd(TestContextEvents events)
        => TestSessionContext.DeferOnDisposeToSessionEnd(events);

    /// <summary>
    /// Raises, once, the callbacks <see cref="DeferToSessionEnd"/> moved to <paramref name="session"/>.
    /// Called from the session's unconditional final cleanup, so they run even when no test executes
    /// (every test filtered out or removed by circular-dependency detection), and again when the session's
    /// services are disposed, which covers discovery-only sessions. Handler errors are logged.
    /// </summary>
    public static async ValueTask RaiseDeferredForSessionAsync(TestSessionContext session, TUnitFrameworkLogger logger)
    {
        if (session.TakeDeferredDiscoveryOnDispose() is not { } onDispose)
        {
            return;
        }

        var exceptions = new List<Exception>();
        await RaiseDetachedAsync(session, onDispose.InvocationList, exceptions).ConfigureAwait(false);

        foreach (var exception in exceptions)
        {
            await logger.LogErrorAsync($"Error during OnDispose for data that discovery shared across a session: {exception}").ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Raises OnDispose callbacks that the caller already detached from their events, so no test raises
    /// them again: those of a builder context that no test owns, or those that a row which no test
    /// takes subscribed. No test exists, so the callbacks receive <paramref name="sender"/> and no test
    /// context. Handler exceptions are added to <paramref name="exceptions"/>.
    /// </summary>
    public static async ValueTask RaiseDetachedAsync(
        object sender,
        IReadOnlyList<AsyncEvent<TestContext>.Invocation> invocations,
        List<Exception> exceptions)
    {
        foreach (var invocation in invocations)
        {
            try
            {
                await invocation.InvokeAsync(sender, null!).ConfigureAwait(false);
            }
            catch (Exception disposeEx)
            {
                exceptions.Add(disposeEx);
            }
        }
    }
}
