namespace TUnit.Core.Interfaces;

/// <summary>
/// Internal opt-in for framework fixtures whose resources belong to a test attempt.
/// Implementations deduplicate initialization within an attempt and retain ordinary
/// fixture lifetime when the per-attempt feature is not enabled.
/// </summary>
internal interface ITestAttemptInitializer : IAsyncInitializer
{
    bool IsInitialized { get; }

    // The initialization this fixture runs for its current attempt, or null if none has started. Shared callers stop
    // waiting for it on cancellation, so disposal waits for it instead when the fixture is an ICancellableAsyncInitializer.
    Task? CurrentInitialization { get; }

    // Return the entire operation, including cleanup on cancellation. ObjectInitializer handles cancellable waits for shared callers.
    // Set HasRunInitializers on the test, if given, only when this call starts the initializer, before it does:
    // a test that waits for another test's initialization gives up its parallel slot meanwhile.
    // ownerToken is the token of the test that owns the fixture, which may stop its initializer along with the run.
    // Shared callers pass none: their token only stops them waiting.
    ValueTask InitializeForTestAttemptAsync(TestContext context, AbstractExecutableTest? test, CancellationToken ownerToken);
}
