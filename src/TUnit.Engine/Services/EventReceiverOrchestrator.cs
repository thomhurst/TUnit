using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using TUnit.Core;
using TUnit.Core.Data;
using TUnit.Core.Enums;
using TUnit.Core.Helpers;
using TUnit.Core.Interfaces;
using TUnit.Engine.Events;
using TUnit.Engine.Extensions;
using TUnit.Engine.Logging;
using TUnit.Engine.Utilities;

namespace TUnit.Engine.Services;

internal sealed class EventReceiverOrchestrator
{
    private readonly EventReceiverRegistry _registry = new();
    private readonly TUnitFrameworkLogger _logger;

    // Track which assemblies/classes/sessions have had their "first" event invoked
    private ThreadSafeDictionary<Assembly, Task> _firstTestInAssemblyTasks = new();
    private ThreadSafeDictionary<Type, Task> _firstTestInClassTasks = new();
    private ThreadSafeDictionary<string, Task> _firstTestInSessionTasks = new();

    // Track remaining test counts for "last" events
    private readonly ConcurrentDictionary<Assembly, Counter> _assemblyTestCounts = new();
    private readonly ConcurrentDictionary<Type, Counter> _classTestCounts = new();

    // Accessed from multiple threads via Interlocked to ensure atomic updates
    // and correct visibility across threads (prevents data races on the "last test" check).
    private int _sessionTestCount;

    // Track which objects have already been initialized to avoid duplicates
    private readonly ConcurrentHashSet<object> _initializedObjects = new();

    // Track registered First event receiver types to avoid duplicate registrations
    private readonly ConcurrentHashSet<Type> _registeredFirstEventReceiverTypes = new();

    public EventReceiverOrchestrator(TUnitFrameworkLogger logger)
    {
        _logger = logger;
    }

    public void RegisterReceivers(TestContext context)
    {
        var vlb = new ValueListBuilder<object>([null, null, null, null]);

        foreach (var obj in context.GetEligibleEventObjects())
        {
            // Ordinary attributes, arguments and test instances cannot receive events.
            // Avoid retaining them in the deduplication set or scanning every receiver interface.
            if (obj is not IEventReceiver)
            {
                continue;
            }

            // Per-test receivers are dispatched from each test's own eligible objects, so the
            // registry only needs to know they exist. Keeping them out of the dedup set matters:
            // attributes such as [Arguments] implement ITestRegisteredEventReceiver, and
            // System.Attribute's reflection-based Equals/GetHashCode (with colliding hashes)
            // made registering one per test quadratic.
            if (!_registry.RegisterPresence(obj))
            {
                continue;
            }

            // Use single TryAdd operation instead of Contains + Add
            if (!_initializedObjects.Add(obj))
            {
                continue;
            }

            bool isFirstEventReceiver = obj is IFirstTestInTestSessionEventReceiver ||
                                       obj is IFirstTestInAssemblyEventReceiver ||
                                       obj is IFirstTestInClassEventReceiver;

            if (isFirstEventReceiver)
            {
                var objType = obj.GetType();

                // Use single TryAdd operation instead of Contains + Add
                if (!_registeredFirstEventReceiverTypes.Add(objType))
                {
                    continue;
                }
            }

            // Defer list allocation until actually needed
            vlb.Append(obj);
        }

        if (vlb.Length > 0)
        {
            _registry.RegisterReceivers(vlb.AsSpan());
        }
        vlb.Dispose();

        context.EventObjectsRegistered = true;
    }

    // Precondition: ClassInstance has just been assigned; the initial RegisterReceivers call (with ClassInstance still null) already covered every other eligible object.
    public void RegisterClassInstanceReceiver(TestContext context)
    {
        var classInstance = context.Metadata.TestDetails.ClassInstance;
        Debug.Assert(classInstance is not null, "RegisterClassInstanceReceiver should only be called after ClassInstance is assigned.");
        if (classInstance is not IEventReceiver)
        {
            return;
        }

        // Defense-in-depth: SkippedTestInstance is a sentinel singleton for tests skipped
        // at registration time and should never be treated as an event receiver. Callers
        // already short-circuit on this sentinel, but guard here too.
        if (classInstance is SkippedTestInstance)
        {
            return;
        }

        // A fresh instance per test: tracking it in the dedup set would only retain it.
        if (!_registry.RegisterPresence(classInstance))
        {
            return;
        }

        if (!_initializedObjects.Add(classInstance))
        {
            return;
        }

        if (classInstance is IFirstTestInTestSessionEventReceiver
            or IFirstTestInAssemblyEventReceiver
            or IFirstTestInClassEventReceiver)
        {
            if (!_registeredFirstEventReceiverTypes.Add(classInstance.GetType()))
            {
                return;
            }
        }

        _registry.RegisterReceiver(classInstance);
    }

    // Fast-path checks with inlining
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask InvokeTestStartEventReceiversAsync(TestContext context, CancellationToken cancellationToken, EventReceiverStage? stage = null)
    {
#if !NET
        // Older targets have no Stage property: every receiver belongs to the late stage.
        if (stage == EventReceiverStage.Early)
        {
            return default;
        }
#endif
        // Fast path - no allocation if no receivers
        if (!_registry.HasTestStartReceivers() && (stage == EventReceiverStage.Early || context.InternalEventsIfCreated?.OnTestStart is null))
        {
            return ValueTask.CompletedTask;
        }

        return InvokeTestStartEventReceiversCore(context, cancellationToken, stage);
    }

    private async ValueTask InvokeTestStartEventReceiversCore(TestContext context, CancellationToken cancellationToken, EventReceiverStage? stage)
    {
        // Use pre-computed receivers (already filtered by stage, sorted, and scoped-attribute filtered)
#if NET
        if (stage.HasValue)
        {
            var receivers = context.GetTestStartReceivers(stage.Value);
            foreach (var receiver in receivers)
            {
                await receiver.OnTestStart(context, cancellationToken);
            }
        }
        else
        {
            // No stage specified - invoke both Early and Late receivers in order
            var earlyReceivers = context.GetTestStartReceivers(EventReceiverStage.Early);
            foreach (var receiver in earlyReceivers)
            {
                await receiver.OnTestStart(context, cancellationToken);
            }

            var lateReceivers = context.GetTestStartReceivers(EventReceiverStage.Late);
            foreach (var receiver in lateReceivers)
            {
                await receiver.OnTestStart(context, cancellationToken);
            }
        }
#else
        var receivers = context.GetTestStartReceivers();
        foreach (var receiver in receivers)
        {
            await receiver.OnTestStart(context, cancellationToken);
        }
#endif
        // Delegate events have no stage; dispatch once, with the default (late) receivers.
        if (stage != EventReceiverStage.Early && context.InternalEventsIfCreated?.OnTestStart is { } onStart)
        {
            foreach (var handler in onStart.InvocationList)
            {
                await handler.InvokeAsync(context, context);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask<IReadOnlyList<Exception>> InvokeTestEndEventReceiversAsync(TestContext context, CancellationToken cancellationToken, EventReceiverStage? stage = null)
    {
#if !NET
        if (stage == EventReceiverStage.Early)
        {
            return new ValueTask<IReadOnlyList<Exception>>([]);
        }
#endif
        if (!_registry.HasTestEndReceivers() && (stage == EventReceiverStage.Early || context.InternalEventsIfCreated?.OnTestEnd is null))
        {
            return new ValueTask<IReadOnlyList<Exception>>([]);
        }
#if NET
        if (stage.HasValue)
        {
            var receivers = context.GetTestEndReceivers(stage.Value);
            if (receivers.Length == 0 && (stage == EventReceiverStage.Early || context.InternalEventsIfCreated?.OnTestEnd is null))
            {
                return new ValueTask<IReadOnlyList<Exception>>([]);
            }
        }
        else
        {
            var earlyReceivers = context.GetTestEndReceivers(EventReceiverStage.Early);
            var lateReceivers = context.GetTestEndReceivers(EventReceiverStage.Late);

            if (earlyReceivers.Length == 0 && lateReceivers.Length == 0 && context.InternalEventsIfCreated?.OnTestEnd is null)
            {
                return new ValueTask<IReadOnlyList<Exception>>([]);
            }
        }
#endif

        return InvokeTestEndEventReceiversCore(context, cancellationToken, stage);
    }

    private async ValueTask<IReadOnlyList<Exception>> InvokeTestEndEventReceiversCore(TestContext context, CancellationToken cancellationToken, EventReceiverStage? stage)
    {
        // Defer exception list allocation until actually needed
        List<Exception>? exceptions = null;

        // Use pre-computed receivers (already filtered by stage, sorted, and scoped-attribute filtered)
#if NET
        if (stage.HasValue)
        {
            var receivers = context.GetTestEndReceivers(stage.Value);
            foreach (var receiver in receivers)
            {
                try
                {
                    await receiver.OnTestEnd(context, cancellationToken);
                }
                catch (Exception ex)
                {
                    await _logger.LogErrorAsync($"Error in test end event receiver: {ex.Message}");
                    exceptions ??= [];
                    exceptions.Add(ex);
                }
            }
        }
        else
        {
            // No stage specified - invoke both Early and Late receivers in order
            var earlyReceivers = context.GetTestEndReceivers(EventReceiverStage.Early);
            foreach (var receiver in earlyReceivers)
            {
                try
                {
                    await receiver.OnTestEnd(context, cancellationToken);
                }
                catch (Exception ex)
                {
                    await _logger.LogErrorAsync($"Error in test end event receiver: {ex.Message}");
                    exceptions ??= [];
                    exceptions.Add(ex);
                }
            }

            var lateReceivers = context.GetTestEndReceivers(EventReceiverStage.Late);
            foreach (var receiver in lateReceivers)
            {
                try
                {
                    await receiver.OnTestEnd(context, cancellationToken);
                }
                catch (Exception ex)
                {
                    await _logger.LogErrorAsync($"Error in test end event receiver: {ex.Message}");
                    exceptions ??= [];
                    exceptions.Add(ex);
                }
            }
        }
#else
        var receivers = context.GetTestEndReceivers();
        foreach (var receiver in receivers)
        {
            try
            {
                await receiver.OnTestEnd(context, cancellationToken);
            }
            catch (Exception ex)
            {
                await _logger.LogErrorAsync($"Error in test end event receiver: {ex.Message}");
                exceptions ??= [];
                exceptions.Add(ex);
            }
        }
#endif

        if (stage != EventReceiverStage.Early && context.InternalEventsIfCreated?.OnTestEnd is { } onEnd)
        {
            foreach (var handler in onEnd.InvocationList)
            {
                try
                {
                    await handler.InvokeAsync(context, context);
                }
                catch (Exception ex)
                {
                    await _logger.LogErrorAsync($"Error in test end event handler: {ex.Message}");
                    (exceptions ??= []).Add(ex);
                }
            }
        }

        return exceptions == null ? Array.Empty<Exception>() : exceptions;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask InvokeTestSkippedEventReceiversAsync(TestContext context, CancellationToken cancellationToken)
    {
        if (!_registry.HasTestSkippedReceivers() && context.InternalEventsIfCreated?.OnTestSkipped is null)
        {
            return ValueTask.CompletedTask;
        }

        return InvokeTestSkippedEventReceiversCore(context, cancellationToken);
    }

    private async ValueTask InvokeTestSkippedEventReceiversCore(TestContext context, CancellationToken cancellationToken)
    {
        // Use pre-computed receivers (already filtered, sorted, and scoped-attribute filtered)
        var receivers = context.GetTestSkippedReceivers();

        foreach (var receiver in receivers)
        {
            await receiver.OnTestSkipped(context, cancellationToken);
        }

        if (context.InternalEventsIfCreated?.OnTestSkipped is { } onSkipped)
        {
            foreach (var handler in onSkipped.InvocationList)
            {
                await handler.InvokeAsync(context, context);
            }
        }
    }

    public Task InvokeTestDiscoveryEventReceiversAsync(TestContext context, DiscoveredTestContext discoveredContext, CancellationToken cancellationToken)
    {
        // Use pre-computed receivers (already filtered, sorted, and scoped-attribute filtered)
        var receivers = context.GetTestDiscoveryReceivers();

        if(receivers.Length == 0)
        {
            return Task.CompletedTask;
        }

        return InvokeTestDiscoveryEventReceiversCoreAsync(receivers, discoveredContext);
    }

    private static async Task InvokeTestDiscoveryEventReceiversCoreAsync(ITestDiscoveryEventReceiver[] receivers, DiscoveredTestContext discoveredContext)
    {
        foreach (var receiver in receivers)
        {
            await receiver.OnTestDiscovered(discoveredContext);
        }
    }

    public async ValueTask InvokeHookRegistrationEventReceiversAsync(HookRegisteredContext hookContext, CancellationToken cancellationToken)
    {
        // Pre-sort by Order before filtering so that FilterScopedAttributes (which uses TryAdd
        // and keeps the first encountered item per ScopeType) retains the lowest-Order attribute.
        // After filtering, sort the result in-place for final invocation order.
        var sorted = new List<IHookRegisteredEventReceiver>();
        foreach (var attr in hookContext.HookMethod.Attributes)
        {
            if (attr is IHookRegisteredEventReceiver receiver)
            {
                sorted.Add(receiver);
            }
        }
        sorted.Sort(static (a, b) => a.Order.CompareTo(b.Order));

        var filteredReceivers = ScopedAttributeFilter.FilterScopedAttributes<IHookRegisteredEventReceiver>(sorted);

        Array.Sort(filteredReceivers, static (a, b) => a.Order.CompareTo(b.Order));

        foreach (var receiver in filteredReceivers)
        {
            await receiver.OnHookRegistered(hookContext);
        }

        if (hookContext is { Timeout: not null })
        {
            hookContext.HookMethod.Timeout = hookContext.Timeout;
        }

        if (hookContext.HookExecutor is not null)
        {
            hookContext.HookMethod.SetHookExecutor(hookContext.HookExecutor);
        }
    }

    // First/Last event methods with fast-path checks
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask InvokeFirstTestInSessionEventReceiversAsync(
        TestContext context,
        TestSessionContext sessionContext,
        CancellationToken cancellationToken)
    {
        if (!_registry.HasFirstTestInSessionReceivers())
        {
            return default;
        }

        var task = _firstTestInSessionTasks.GetOrAdd("session",
            static (_, args) => args.self.InvokeFirstTestInSessionEventReceiversCoreAsync(args.context, args.sessionContext, args.cancellationToken),
            (self: this, context, sessionContext, cancellationToken));
        return new ValueTask(task);
    }

    private async Task InvokeFirstTestInSessionEventReceiversCoreAsync(
        TestContext context,
        TestSessionContext sessionContext,
        CancellationToken cancellationToken)
    {
        var receivers = _registry.GetReceiversOfType<IFirstTestInTestSessionEventReceiver>();

        foreach (var receiver in receivers)
        {
            await receiver.OnFirstTestInTestSession(sessionContext, context, cancellationToken);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask InvokeFirstTestInAssemblyEventReceiversAsync(
        TestContext context,
        AssemblyHookContext assemblyContext,
        CancellationToken cancellationToken)
    {
        if (!_registry.HasFirstTestInAssemblyReceivers())
        {
            return default;
        }

        var assembly = assemblyContext.Assembly;

        var task = _firstTestInAssemblyTasks.GetOrAdd(assembly,
            static (_, args) => args.self.InvokeFirstTestInAssemblyEventReceiversCoreAsync(args.context, args.assemblyContext, args.cancellationToken),
            (self: this, context, assemblyContext, cancellationToken));
        return new ValueTask(task);
    }

    private async Task InvokeFirstTestInAssemblyEventReceiversCoreAsync(
        TestContext context,
        AssemblyHookContext assemblyContext,
        CancellationToken cancellationToken)
    {
        var receivers = _registry.GetReceiversOfType<IFirstTestInAssemblyEventReceiver>();

        foreach (var receiver in receivers)
        {
            await receiver.OnFirstTestInAssembly(assemblyContext, context, cancellationToken);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask InvokeFirstTestInClassEventReceiversAsync(
        TestContext context,
        ClassHookContext classContext,
        CancellationToken cancellationToken)
    {
        if (!_registry.HasFirstTestInClassReceivers())
        {
            return default;
        }

        var classType = classContext.ClassType;

        var task = _firstTestInClassTasks.GetOrAdd(classType,
            static (_, args) => args.self.InvokeFirstTestInClassEventReceiversCoreAsync(args.context, args.classContext, args.cancellationToken),
            (self: this, context, classContext, cancellationToken));
        return new ValueTask(task);
    }

    private async Task InvokeFirstTestInClassEventReceiversCoreAsync(
        TestContext context,
        ClassHookContext classContext,
        CancellationToken cancellationToken)
    {
        var receivers = _registry.GetReceiversOfType<IFirstTestInClassEventReceiver>();

        foreach (var receiver in receivers)
        {
            await receiver.OnFirstTestInClass(classContext, context, cancellationToken);
        }
    }

    // Last event methods
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask InvokeLastTestInSessionEventReceiversAsync(
        TestContext context,
        TestSessionContext sessionContext,
        CancellationToken cancellationToken)
    {
        if (!_registry.HasLastTestInSessionReceivers())
        {
            return ValueTask.CompletedTask;
        }

        if (Interlocked.Decrement(ref _sessionTestCount) == 0)
        {
            return InvokeLastTestInSessionEventReceiversCore(context, sessionContext, cancellationToken);
        }

        return ValueTask.CompletedTask;
    }

    private async ValueTask InvokeLastTestInSessionEventReceiversCore(
        TestContext context,
        TestSessionContext sessionContext,
        CancellationToken cancellationToken)
    {
        var receivers = _registry.GetReceiversOfType<ILastTestInTestSessionEventReceiver>();

        foreach (var receiver in receivers)
        {
            try
            {
                await receiver.OnLastTestInTestSession(sessionContext, context);
            }
            catch (Exception ex)
            {
                await _logger.LogErrorAsync($"Error in last test in session event receiver: {ex.Message}");
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask InvokeLastTestInAssemblyEventReceiversAsync(
        TestContext context,
        AssemblyHookContext assemblyContext,
        CancellationToken cancellationToken)
    {
        if (!_registry.HasLastTestInAssemblyReceivers())
        {
            return ValueTask.CompletedTask;
        }

        var assembly = assemblyContext.Assembly;

        if (!_assemblyTestCounts.TryGetValue(assembly, out var assemblyCounter))
        {
            assemblyCounter = _assemblyTestCounts.GetOrAdd(assembly, static _ => new Counter());
        }

        var assemblyCount = assemblyCounter.Decrement();

        if (assemblyCount == 0)
        {
            return InvokeLastTestInAssemblyEventReceiversCore(context, assemblyContext, cancellationToken);
        }

        return ValueTask.CompletedTask;
    }

    private async ValueTask InvokeLastTestInAssemblyEventReceiversCore(
        TestContext context,
        AssemblyHookContext assemblyContext,
        CancellationToken cancellationToken)
    {
        var receivers = _registry.GetReceiversOfType<ILastTestInAssemblyEventReceiver>();

        foreach (var receiver in receivers)
        {
            try
            {
                await receiver.OnLastTestInAssembly(assemblyContext, context, cancellationToken);
            }
            catch (Exception ex)
            {
                await _logger.LogErrorAsync($"Error in last test in assembly event receiver: {ex.Message}");
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask InvokeLastTestInClassEventReceiversAsync(
        TestContext context,
        ClassHookContext classContext,
        CancellationToken cancellationToken)
    {
        if (!_registry.HasLastTestInClassReceivers())
        {
            return ValueTask.CompletedTask;
        }

        var classType = classContext.ClassType;

        if (!_classTestCounts.TryGetValue(classType, out var classCounter))
        {
            classCounter = _classTestCounts.GetOrAdd(classType, static _ => new Counter());
        }

        var classCount = classCounter.Decrement();

        if (classCount == 0)
        {
            return InvokeLastTestInClassEventReceiversCore(context, classContext, cancellationToken);
        }

        return ValueTask.CompletedTask;
    }

    private async ValueTask InvokeLastTestInClassEventReceiversCore(
        TestContext context,
        ClassHookContext classContext,
        CancellationToken cancellationToken)
    {
        var receivers = _registry.GetReceiversOfType<ILastTestInClassEventReceiver>();

        foreach (var receiver in receivers)
        {
            try
            {
                await receiver.OnLastTestInClass(classContext, context, cancellationToken);
            }
            catch (Exception ex)
            {
                await _logger.LogErrorAsync($"Error in last test in class event receiver: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Prepares the orchestrator for execution: initializes test counts for first/last event
    /// receivers and registers every test's eligible event receivers into the registry.
    /// </summary>
    /// <remarks>
    /// Registration must be complete for ALL tests before ANY test executes: the first-in-
    /// session/assembly/class events are one-shot (memoized per scope key) and enumerate the
    /// registry at the moment the first gated test reaches them. Receivers registered lazily
    /// per test (the pre-eager-pass design) missed those events whenever an earlier test with
    /// a same-interface receiver had already triggered the memoized invocation (#6557).
    /// Runs after the registration phase (argument/property resolution) and after deferred
    /// placeholder expansion, so the eligible-object sets are complete — including injected
    /// property values (#6554). Class instances don't exist yet; they are registered per test
    /// via <see cref="RegisterClassInstanceReceiver"/>.
    /// </remarks>
    public void PrepareForExecution(IReadOnlyList<AbstractExecutableTest> allTests)
    {
        Interlocked.Exchange(ref _sessionTestCount, allTests.Count);

        // Clear first-event tracking to ensure clean state for each test execution
        _firstTestInAssemblyTasks = new ThreadSafeDictionary<Assembly, Task>();
        _firstTestInClassTasks = new ThreadSafeDictionary<Type, Task>();
        _firstTestInSessionTasks = new ThreadSafeDictionary<string, Task>();

        for (var i = 0; i < allTests.Count; i++)
        {
            var context = allTests[i].Context;
            var classContext = context.ClassContext;
            var assemblyCounter = _assemblyTestCounts.GetOrAdd(classContext.AssemblyContext.Assembly, static _ => new Counter());
            assemblyCounter.Add(1);

            var classCounter = _classTestCounts.GetOrAdd(classContext.ClassType, static _ => new Counter());
            classCounter.Add(1);

            RegisterReceivers(context);
        }
    }

}
