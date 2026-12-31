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

    /// <summary>
    /// Index into <see cref="ClassTestGroup.ParameterSignatures"/> of the <c>__SigN()</c> factory that builds this
    /// method's <see cref="ParametersArrayCode"/>, or -1 when the array expression is written inline because no
    /// other method in the class shares the signature. Assigned when methods are grouped by class.
    /// </summary>
    public int ParameterSignatureIndex { get; init; } = -1;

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
    /// <summary>
    /// The <c>ParameterMetadataFactory.For*(...)</c> call up to its last comma, which names this method. Null when
    /// the method has no parameters.
    /// </summary>
    public string? ParametersAttachCode { get; init; }

    /// <summary>
    /// The <c>new ParameterMetadata[] { ... }</c> expression this method's attach call closes over. Depends only on
    /// the signature, so methods that share a signature share the text. Null when the method has no parameters.
    /// </summary>
    public string? ParametersArrayCode { get; init; }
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
