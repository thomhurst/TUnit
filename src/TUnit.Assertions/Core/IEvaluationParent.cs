namespace TUnit.Assertions.Core;

/// <summary>
/// An evaluation context that another context maps its value from.
/// </summary>
internal interface IEvaluationParent
{
    /// <summary>
    /// Re-evaluates this context, so a context mapped from it computes its value from a fresh one.
    /// </summary>
    /// <param name="session">The polling this read belongs to, or <see langword="null"/> when it is not part of one.</param>
    Task ReevaluateAsync(PollingSession? session);
}
