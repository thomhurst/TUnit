namespace TUnit.Core.SourceGenerator.Models;

/// <summary>
/// Holds all pre-generated C# code for one test method within a per-class TestSource.
/// All fields are primitives/strings for incremental caching (no ISymbol references).
/// </summary>
public sealed record TestMethodSourceCode
{
    // Assigned when methods are grouped by class.
    public int MethodIndex { get; init; }
    public int AttributeGroupIndex { get; init; }

    public required string MethodName { get; init; }
    public required string FullyQualifiedName { get; init; }
    public required string FilePath { get; init; }
    public required int LineNumber { get; init; }
    public required int StartColumnNumber { get; init; }
    public required int EndLineNumber { get; init; }
    public required int EndColumnNumber { get; init; }
    public required string InvokeBodyCode { get; init; }
    public required string FilterDataArgumentsCode { get; init; }
    internal StandardReturnType ReturnType { get; init; }
    public string? CustomReturnTypeCode { get; init; }
    public string? ParametersCode { get; init; }
    public string? TestDataSourcesCode { get; init; }
    public string? DependenciesCode { get; init; }
}

internal enum StandardReturnType
{
    Void,
    Task,
    ValueTask,
    Custom
}
