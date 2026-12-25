using TUnit.Core.Interfaces;

namespace TUnit.Core;

/// <summary>
/// Forwards fixture construction, property assignment, initialization and disposal to
/// <see cref="DispatchAsync{T}"/>. Override individual stages to customize their behavior.
/// </summary>
/// <remarks>
/// Implement <see cref="ITestExecutor"/> separately on the selected executor for the test body.
/// A lifecycle override can call the base method once to dispatch its action. Do not call
/// the base method from inside another dispatch on a non-reentrant dispatcher.
/// </remarks>
public abstract class TestInstanceDispatcher : ITestInstanceDispatcher
{
    /// <inheritdoc />
    public abstract ValueTask<T> DispatchAsync<T>(TestContext context, Func<ValueTask<T>> action, CancellationToken cancellationToken);

    /// <inheritdoc />
    public virtual ValueTask<object> CreateTestInstance(TestContext context, Func<ValueTask<object>> action, CancellationToken cancellationToken)
        => DispatchAsync(context, action, cancellationToken);

    /// <inheritdoc />
    public virtual ValueTask SetTestInstanceProperties(TestContext context, Func<ValueTask> action, CancellationToken cancellationToken)
        => DispatchWithoutResultAsync(context, action, cancellationToken);

    /// <inheritdoc />
    public virtual ValueTask InitializeTestInstance(TestContext context, Func<ValueTask> action, CancellationToken cancellationToken)
        => DispatchWithoutResultAsync(context, action, cancellationToken);

    /// <inheritdoc />
    public virtual ValueTask DisposeTestInstance(TestContext context, Func<ValueTask> action, CancellationToken cancellationToken)
        => DispatchWithoutResultAsync(context, action, cancellationToken);

    private async ValueTask DispatchWithoutResultAsync(TestContext context, Func<ValueTask> action, CancellationToken cancellationToken)
    {
        await DispatchAsync(context, async () =>
        {
            await action().ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }
}
