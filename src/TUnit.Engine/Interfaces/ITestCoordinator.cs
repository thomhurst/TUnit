using System.Diagnostics.CodeAnalysis;
using Microsoft.Testing.Platform.Extensions.Messages;
using TUnit.Core;

namespace TUnit.Engine.Interfaces;

/// <summary>
/// Interface for executing a single test.
/// </summary>
/// <remarks>
/// Callers invoke <see cref="ExecuteTestAsync"/> through <c>TestRunner</c>, which the scheduler
/// calls once per test after it has taken the test's resources; <c>TestRunner</c> claims the
/// test (<c>TryStartExecution</c>), so a test never runs twice.
/// </remarks>
internal interface ITestCoordinator
{
    ValueTask ExecuteTestAsync(AbstractExecutableTest test, CancellationToken cancellationToken);
}
