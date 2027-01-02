using System.Diagnostics;
using TUnit.Core;
using TUnit.Core.Logging;
using TUnit.Core.Settings;
using TUnit.Core.Tracking;
using TUnit.Engine.Interfaces;
using TUnit.Engine.Logging;
using TUnit.Engine.Services;
using TUnit.Engine.Services.TestExecution;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Runs one test for the <see cref="TestDispatcher"/>, which has already taken every resource
/// the test needs, and records telemetry and fail-fast.
/// </summary>
public sealed class TestRunner
{
    private readonly ITestCoordinator _testCoordinator;
    private readonly bool _isFailFastEnabled;
    private readonly CancellationTokenSource _failFastCancellationSource;
    private readonly TUnitFrameworkLogger _logger;
    private readonly ObjectTracker _objectTracker;
    private readonly MaxParallelismLimiter _maxParallelismLimiter;

    internal TestRunner(
        ITestCoordinator testCoordinator,
        bool isFailFastEnabled,
        CancellationTokenSource failFastCancellationSource,
        TUnitFrameworkLogger logger,
        ObjectTracker objectTracker,
        MaxParallelismLimiter maxParallelismLimiter)
    {
        _testCoordinator = testCoordinator;
        _isFailFastEnabled = isFailFastEnabled;
        _failFastCancellationSource = failFastCancellationSource;
        _logger = logger;
        _objectTracker = objectTracker;
        _maxParallelismLimiter = maxParallelismLimiter;
    }

    private Exception? _firstFailFastException;

    /// <summary>
    /// Runs <paramref name="test"/> now, without taking any scheduling resource.
    /// </summary>
    public ValueTask ExecuteTestAsync(AbstractExecutableTest test, CancellationToken cancellationToken)
        => ExecuteTestAsync(new SchedulerNode(test), cancellationToken);

    /// <summary>
    /// Runs the test of <paramref name="node"/>. Never throws: a failure is the test's result.
    /// </summary>
    internal async ValueTask ExecuteTestAsync(SchedulerNode node, CancellationToken cancellationToken)
    {
        var test = node.Test;
        var limiter = node.HoldsResources && !node.OnlyReportsSkip ? node.Limiter : null;
        try
        {
            // Cancelled after the dispatcher started it, before it began: it did not start.
            cancellationToken.ThrowIfCancellationRequested();
            if (!test.TryStartExecution())
            {
                return;
            }

            using var exclusive = node.Mode == SchedulingMode.Exclusive && node.HoldsResources
                ? _maxParallelismLimiter.Report?.Wait("[NotInParallel]", test.TestId)
                : null;
            test.State = TestState.Running;
            test.StartTime = DateTimeOffset.UtcNow;
            test.BeforeHookTicks = 0;

            var recordTelemetry = _maxParallelismLimiter.Telemetry.IsObserved || _maxParallelismLimiter.Telemetry.RecordPerTestDurations;
            var executionStartTicks = recordTelemetry ? Stopwatch.GetTimestamp() : 0;
            var sessionEpoch = recordTelemetry ? _maxParallelismLimiter.SlotChanges : -1;
            var limiterEpoch = recordTelemetry && limiter is not null ? limiter.LimitChanges : -1;

            // TestCoordinator handles sending InProgress message
            try
            {
                await _testCoordinator.ExecuteTestAsync(test, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                var failed = test.Result?.State is TestState.Failed or TestState.Timeout;
                var isContention = failed && TestExecutionTelemetry.IsContentionFailure(test.Result, cancellationToken.IsCancellationRequested);
                node.LimiterFailed = failed;
                node.LimiterContention = isContention;

                if (recordTelemetry)
                {
                    var elapsedTicks = Stopwatch.GetTimestamp() - executionStartTicks;
                    var className = test.Metadata.TestClassType.FullName ?? test.Metadata.TestClassType.Name;
                    var methodKey = GetOrCreateMethodLatencyKey(test.Metadata, className);
                    _maxParallelismLimiter.Telemetry.RecordCompletion(
                        test.TestId,
                        className,
                        elapsedTicks,
                        test.BeforeHookTicks,
                        failed,
                        isContention,
                        limiter?.LimitType,
                        sessionEpoch,
                        limiterEpoch,
                        methodKey);
                }
            }

            if ((_isFailFastEnabled || TUnitSettings.Default.Execution.FailFast) && test.Result?.State == TestState.Failed)
            {
                // Capture the first failure exception before triggering cancellation
                if (test.Result.Exception != null)
                {
                    Interlocked.CompareExchange(ref _firstFailFastException, test.Result.Exception, null);
                }
                await _logger.LogErrorAsync($"Test {test.TestId} failed. Triggering fail-fast cancellation.").ConfigureAwait(false);
                _failFastCancellationSource.Cancel();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The run was stopped (fail-fast, timeout or abort) before the test started. That is
            // not a test failure: the scheduler reports every test left unstarted once the run
            // winds down (#7119).
            if (_logger.IsDebugEnabled)
            {
                await _logger.LogDebugAsync($"Test {test.TestId} was not started because the test run was cancelled.").ConfigureAwait(false);
            }

            if (!test.HasStartedExecution)
            {
                // TestCoordinator raises OnDispose for tests that reached it (#7205).
                await CleanupUnstartedTestAsync(test).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            // TestCoordinator already handles marking as failed and sending Failed message
            // We only need to handle fail-fast logic here
            await _logger.LogErrorAsync($"Unhandled exception in test {test.TestId}: {ex}").ConfigureAwait(false);

            if (_isFailFastEnabled || TUnitSettings.Default.Execution.FailFast)
            {
                // Capture the first failure exception before triggering cancellation
                Interlocked.CompareExchange(ref _firstFailFastException, ex, null);
                await _logger.LogErrorAsync("Unhandled exception occurred. Triggering fail-fast cancellation.").ConfigureAwait(false);
                _failFastCancellationSource.Cancel();
            }
        }
        finally
        {
            test.EndTime ??= DateTimeOffset.UtcNow;
        }
    }

    internal ValueTask CleanupUnstartedTestAsync(AbstractExecutableTest test) =>
        TestOnDisposeRaiser.CleanupUnstartedTestAsync(test, _objectTracker, _logger);

    /// <summary>
    /// Gets the first exception that triggered fail-fast cancellation.
    /// </summary>
    public Exception? GetFirstFailFastException() => _firstFailFastException;

    /// <summary>
    /// Whether a failure has triggered fail-fast cancellation in this session.
    /// </summary>
    internal bool IsFailFastTriggered => _failFastCancellationSource.IsCancellationRequested;

    /// <summary>
    /// Returns a cached, overload-aware latency key shared by all data rows of a test method
    /// metadata so distinct overloads (including erased generic parameter shapes and reflection-mode
    /// closed generic instantiations) keep separate baselines without per-test allocations.
    /// </summary>
    internal static string GetOrCreateMethodLatencyKey(TestMetadata metadata, string className)
    {
        if (metadata.CachedMethodLatencyKey is { } cached)
        {
            return cached;
        }

        var methodName = metadata.TestMethodName;
        if (string.IsNullOrEmpty(methodName))
        {
            return metadata.GetOrAddMethodLatencyKey(className);
        }

        var method = metadata.MethodMetadata;
        var parameters = method?.Parameters;
        var hasGenericIdentity = !string.IsNullOrEmpty(metadata.MethodTypeArgumentsIdentity);
        var closedGenericArgs = metadata.GenericMethodTypeArguments;
        var hasGenerics = method is { GenericTypeCount: > 0 }
            || hasGenericIdentity
            || closedGenericArgs is { Length: > 0 };
        var hasParams = parameters is { Length: > 0 };

        string key;
        if (!hasGenerics && !hasParams)
        {
            key = string.Concat(className, ".", methodName);
        }
        else
        {
            var sb = new System.Text.StringBuilder(className.Length + methodName.Length + 32);
            sb.Append(className).Append('.').Append(methodName);
            if (method is { GenericTypeCount: > 0 })
            {
                sb.Append('`').Append(method.GenericTypeCount);
            }
            if (hasGenericIdentity)
            {
                sb.Append(metadata.MethodTypeArgumentsIdentity);
            }
            else if (closedGenericArgs is { Length: > 0 })
            {
                sb.Append('<');
                for (var i = 0; i < closedGenericArgs.Length; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(',');
                    }
                    sb.Append(closedGenericArgs[i].FullName ?? closedGenericArgs[i].Name);
                }
                sb.Append('>');
            }
            if (parameters is { Length: > 0 })
            {
                sb.Append('(');
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(',');
                    }
                    AppendParameterTypeIdentity(sb, parameters[i]);
                }
                sb.Append(')');
            }
            key = sb.ToString();
        }

        return metadata.GetOrAddMethodLatencyKey(key);
    }

    private static void AppendParameterTypeIdentity(System.Text.StringBuilder sb, ParameterMetadata parameter)
    {
        if (parameter.TypeInfo is { } typeInfo)
        {
            AppendTypeInfoIdentity(sb, typeInfo);
            return;
        }

        var pType = parameter.Type;
        sb.Append(pType?.FullName ?? pType?.Name ?? "?");
    }

    private static void AppendTypeInfoIdentity(System.Text.StringBuilder sb, TypeInfo typeInfo)
    {
        switch (typeInfo)
        {
            case ConcreteType concrete:
                sb.Append(concrete.Type.FullName ?? concrete.Type.Name);
                break;
            case GenericParameter gp:
                sb.Append(gp.IsMethodParameter ? "!!" : "!").Append(gp.Position);
                break;
            case ConstructedGeneric constructed:
                sb.Append(constructed.GenericDefinition.FullName ?? constructed.GenericDefinition.Name).Append('<');
                for (var i = 0; i < constructed.TypeArguments.Length; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(',');
                    }
                    AppendTypeInfoIdentity(sb, constructed.TypeArguments[i]);
                }
                sb.Append('>');
                break;
            case ArrayType array:
                AppendTypeInfoIdentity(sb, array.ElementType);
                sb.Append('[');
                if (array.Rank == 1)
                {
                    if (!array.IsVector)
                    {
                        sb.Append('*');
                    }
                }
                else
                {
                    sb.Append(',', array.Rank - 1);
                }
                sb.Append(']');
                break;
            default:
                sb.Append(typeInfo.ToString());
                break;
        }
    }
}
