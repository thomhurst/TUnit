namespace TUnit.Core;

/// <summary>
/// Marker interface for test definitions
/// </summary>
[Obsolete("TUnit does not use this type. Remove references to it. This type will be removed in TUnit v2.")]
public interface ITestDefinition;

/// <summary>
/// Base test definition
/// </summary>
[Obsolete("TUnit does not use this type. Remove references to it. This type will be removed in TUnit v2.")]
public class TestDefinition : ITestDefinition;

/// <summary>
/// Generic test definition
/// </summary>
[Obsolete("TUnit does not use this type. Remove references to it. This type will be removed in TUnit v2.")]
public class TestDefinition<T> : TestDefinition where T : class;
