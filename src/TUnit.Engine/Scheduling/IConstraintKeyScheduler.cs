using System.Diagnostics.CodeAnalysis;
using TUnit.Core;

namespace TUnit.Engine.Scheduling;

internal interface IConstraintKeyScheduler
{
    /// <summary>
    /// Runs <paramref name="tests"/>, each once it holds its constraint keys.
    /// </summary>
    /// <param name="queued">
    /// Completed once every test has taken its keys or queued for them, so a caller can make
    /// a later call's tests queue behind these.
    /// </param>
    [RequiresUnreferencedCode("Test execution involves reflection for hooks and initialization")]
    ValueTask ExecuteTestsWithConstraintsAsync(
        (AbstractExecutableTest Test, IReadOnlyList<string> ConstraintKeys, int Priority)[] tests,
        CancellationToken cancellationToken,
        TaskCompletionSource? queued = null);
}