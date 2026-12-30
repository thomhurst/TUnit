namespace TUnit.Engine.Scheduling;

/// <summary>
/// The run was cancelled while a test waited, without a parallel slot, for a shared fixture or
/// hook that another test runs. The test never got to its Before(Test) hooks, so it is reported
/// like the tests that the run did not start: skipped after a fail-fast, cancelled otherwise.
/// Any number of tests can be waiting here, and none of them has failed.
/// </summary>
internal sealed class ParallelSlotWaitCanceledException(CancellationToken cancellationToken)
    : OperationCanceledException(cancellationToken);
