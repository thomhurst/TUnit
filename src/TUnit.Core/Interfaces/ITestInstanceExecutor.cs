namespace TUnit.Core.Interfaces;

/// <summary>
/// Optionally extends an <see cref="ITestExecutor"/> to control where a test class instance's
/// construction, property assignment, initialization, and disposal execute.
/// </summary>
/// <remarks>
/// Implement this interface on the executor selected by <see cref="TestRegisteredContext.SetTestExecutor"/>
/// or <see cref="TUnit.Core.Executors.TestExecutorAttribute{T}"/>. Executors opt into dispatch by implementing this interface.
/// Each method must invoke its action exactly once and await its completion. TUnit retains ownership
/// of instance creation, initialization deduplication, retries, disposal, and exception handling.
/// The session token can signal cancellation at any stage. An executor must still dispose an owned
/// fixture if cancellation has already been requested and await any operation it has started.
/// These operations concern the test class instance only. Discovery, data source and shared-object
/// lifecycles, event receivers, test bodies, and hooks are not dispatched through this interface.
/// </remarks>
public interface ITestInstanceExecutor
{
    /// <summary>
    /// Creates the test class instance using TUnit's selected class constructor or instance factory.
    /// Constructor-argument initialization retains TUnit's existing order and execution environment.
    /// </summary>
    /// <param name="context">The test whose instance is being created.</param>
    /// <param name="action">The engine-owned construction operation.</param>
    /// <param name="cancellationToken">The session cancellation token.</param>
    /// <returns>The instance returned by <paramref name="action"/>.</returns>
    ValueTask<object> CreateTestInstance(TestContext context, Func<ValueTask<object>> action, CancellationToken cancellationToken);

    /// <summary>
    /// Assigns already-resolved injected property values to the test class instance.
    /// Resolving the values and managing their lifetimes remain under TUnit's control.
    /// </summary>
    /// <param name="context">The test whose instance receives the properties.</param>
    /// <param name="action">The engine-owned property assignment operation.</param>
    /// <param name="cancellationToken">The session cancellation token.</param>
    ValueTask SetTestInstanceProperties(TestContext context, Func<ValueTask> action, CancellationToken cancellationToken);

    /// <summary>
    /// Initializes the test class instance through TUnit's normal <see cref="IAsyncInitializer"/>
    /// handling, after its dependencies have been initialized.
    /// </summary>
    /// <param name="context">The test whose instance is being initialized.</param>
    /// <param name="action">The engine-owned, deduplicated instance initialization operation.</param>
    /// <param name="cancellationToken">The session cancellation token.</param>
    ValueTask InitializeTestInstance(TestContext context, Func<ValueTask> action, CancellationToken cancellationToken);

    /// <summary>
    /// Disposes the test class instance through TUnit's normal <see cref="IAsyncDisposable"/>
    /// or <see cref="IDisposable"/> handling, when TUnit disposes an attempt's instance;
    /// final test cleanup callbacks and shared-object disposal retain their existing lifetimes.
    /// </summary>
    /// <param name="context">The test whose instance is being disposed.</param>
    /// <param name="action">The engine-owned instance disposal operation.</param>
    /// <param name="cancellationToken">The session cancellation token.</param>
    ValueTask DisposeTestInstance(TestContext context, Func<ValueTask> action, CancellationToken cancellationToken);
}
