namespace TUnit.Core.Interfaces;

/// <summary>
/// An <see cref="IAsyncInitializer"/> whose initialization can be cancelled.
/// </summary>
/// <remarks>
/// <para>
/// Implement this interface instead of <see cref="IAsyncInitializer"/> when initialization can take long,
/// so that it stops when the test run is cancelled. TUnit treats the type like any other
/// <see cref="IAsyncInitializer"/>, but calls <see cref="InitializeAsync(CancellationToken)"/> and never the
/// overload without parameters.
/// </para>
/// <para>
/// On .NET, only <see cref="InitializeAsync(CancellationToken)"/> has to be implemented. On .NET Framework and
/// .NET Standard, which have no default interface methods, implement
/// <see cref="IAsyncInitializer.InitializeAsync"/> too, for example by calling the overload with
/// <see cref="CancellationToken.None"/>.
/// </para>
/// </remarks>
public interface ICancellableAsyncInitializer : IAsyncInitializer
{
    /// <summary>
    /// Asynchronously initializes the instance.
    /// </summary>
    /// <param name="cancellationToken">
    /// Cancelled when the test run is aborted, or stopped by fail-fast. It is not tied to the test that
    /// happens to need the instance first, because other tests can share the instance.
    /// </param>
    /// <returns>A <see cref="Task"/> representing the asynchronous initialization operation.</returns>
    /// <remarks>
    /// Called exactly once per instance. After cancellation, TUnit waits for the returned task to complete
    /// before it disposes the instance, so an implementation must observe the token.
    /// </remarks>
    Task InitializeAsync(CancellationToken cancellationToken);

#if NET
    /// <inheritdoc />
    Task IAsyncInitializer.InitializeAsync() => InitializeAsync(CancellationToken.None);
#endif
}
