namespace TUnit.Core.Interfaces;

/// <summary>
/// Optionally extends the selected <see cref="ITestInstanceExecutor"/> to dispatch additional
/// operations on the test class instance in the fixture's execution context.
/// </summary>
/// <remarks>
/// TUnit currently dispatches individual instance getter reads during dependency discovery.
/// Implement the four lifecycle methods separately or derive from <see cref="TestInstanceDispatcher"/>
/// to forward them to the same dispatcher. Static properties, nested objects, dependency
/// initialization and disposal remain outside the callback.
/// </remarks>
public interface ITestInstanceDispatcher : ITestInstanceExecutor
{
    /// <summary>
    /// Invokes the supplied operation exactly once and returns its actual result, including null.
    /// Await any work started, even if cancellation has been requested. When forwarding
    /// lifecycle methods, disposal must still run after cancellation.
    /// </summary>
    /// <remarks>
    /// Invoke the action directly once in the target context. Dispatching it again through
    /// the same non-reentrant queue or gate can deadlock while the first call awaits it.
    /// </remarks>
    /// <typeparam name="T">The result type of the operation.</typeparam>
    /// <param name="context">The test whose instance owns the operation.</param>
    /// <param name="action">The operation supplied by TUnit.</param>
    /// <param name="cancellationToken">The session cancellation token.</param>
    ValueTask<T> DispatchAsync<T>(TestContext context, Func<ValueTask<T>> action, CancellationToken cancellationToken);
}
