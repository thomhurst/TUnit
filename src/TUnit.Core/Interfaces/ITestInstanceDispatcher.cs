namespace TUnit.Core.Interfaces;

/// <summary>
/// Optionally extends the selected <see cref="ITestInstanceExecutor"/> to dispatch additional
/// operations on the test class instance in the fixture's execution context.
/// </summary>
/// <remarks>
/// TUnit currently dispatches individual instance getter reads during dependency discovery.
/// The four inherited lifecycle methods remain separate. Static properties, nested objects,
/// dependency initialization and disposal retain their normal execution context.
/// </remarks>
public interface ITestInstanceDispatcher : ITestInstanceExecutor
{
    /// <summary>
    /// Invokes the supplied operation exactly once and returns its actual result, including null.
    /// Await any work started, even if cancellation has been requested.
    /// </summary>
    /// <typeparam name="T">The result type of the operation.</typeparam>
    /// <param name="context">The test whose instance owns the operation.</param>
    /// <param name="action">The operation supplied by TUnit.</param>
    /// <param name="cancellationToken">The session cancellation token.</param>
    ValueTask<T> DispatchAsync<T>(TestContext context, Func<ValueTask<T>> action, CancellationToken cancellationToken);
}
