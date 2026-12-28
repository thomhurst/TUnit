namespace TUnit.Core.Interfaces;

/// <summary>
/// Defines the execution order for tests
/// </summary>
[Obsolete("TUnit ignores this interface. Use DependsOnAttribute for test dependencies. This type will be removed in TUnit v2.")]
public interface IExecutionOrder
{
    /// <summary>
    /// Gets the priority value. Higher values execute first.
    /// </summary>
    int Priority { get; }
    
    /// <summary>
    /// Gets the order within the same priority. Lower values execute first.
    /// </summary>
    int Order { get; }
}