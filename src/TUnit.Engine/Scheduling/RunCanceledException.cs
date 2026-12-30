namespace TUnit.Engine.Scheduling;

/// <summary>
/// The run was cancelled before a test could run its body. The test has not failed, so it is reported
/// as cancelled, like the tests that the run did not start, and it is not retried.
/// </summary>
internal class RunCanceledException(CancellationToken cancellationToken)
    : OperationCanceledException(cancellationToken);
