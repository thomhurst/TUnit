namespace TUnit.Assertions.Core;

/// <summary>
/// An evaluation context that another context maps its value from.
/// </summary>
internal interface IEvaluationParent
{
    /// <summary>
    /// Re-evaluates this context, so a context mapped from it computes its value from a fresh one.
    /// </summary>
    Task ReevaluateAsync();
}
