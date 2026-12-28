namespace TUnit.Core.Interfaces;

/// <summary>
/// Optionally extends the selected <see cref="ITestInstanceExecutor"/> to dispatch individual
/// dependency getters on a test class instance before initialization.
/// </summary>
/// <remarks>
/// TUnit reads injected properties that can expose dependencies and instance properties declared
/// as <see cref="IAsyncInitializer"/>. The initializer pass skips getters covered by injection. Static properties,
/// nested objects, dependency initialization and disposal retain their normal execution context.
/// </remarks>
public interface ITestInstancePropertyExecutor : ITestInstanceExecutor
{
    /// <summary>
    /// Invokes the supplied getter exactly once and returns its actual result, including null.
    /// Await any work started, even if cancellation has been requested.
    /// </summary>
    /// <param name="context">The test whose instance is being inspected.</param>
    /// <param name="action">The engine-owned property read.</param>
    /// <param name="cancellationToken">The session cancellation token.</param>
    ValueTask<object?> GetTestInstanceProperty(TestContext context, Func<object?> action, CancellationToken cancellationToken);
}
