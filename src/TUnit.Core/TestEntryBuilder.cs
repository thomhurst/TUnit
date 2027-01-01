using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;

namespace TUnit.Core;

/// <summary>Shares class metadata and delegates across the entries in one generated test source.</summary>
#if !DEBUG
[EditorBrowsable(EditorBrowsableState.Never)]
#endif
public readonly struct TestEntryBuilder<
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors
        | DynamicallyAccessedMemberTypes.PublicProperties
        | DynamicallyAccessedMemberTypes.PublicMethods)] T> where T : class
{
    private readonly ClassMetadata _classMetadata;
    private readonly Func<Type[], object?[], T> _createInstance;
    private readonly Func<T, int, object?[], CancellationToken, ValueTask> _invokeBody;
    private readonly Func<int, Attribute[]> _createAttributes;
    private readonly string _filePath;
    private readonly Func<IDataSourceAttribute[]>? _createClassDataSources;

    public TestEntryBuilder(
        ClassMetadata classMetadata,
        Func<Type[], object?[], T> createInstance,
        Func<T, int, object?[], CancellationToken, ValueTask> invokeBody,
        Func<int, Attribute[]> createAttributes,
        string filePath = "",
        Func<IDataSourceAttribute[]>? createClassDataSources = null)
    {
        _classMetadata = classMetadata;
        _createInstance = createInstance;
        _invokeBody = invokeBody;
        _createAttributes = createAttributes;
        _filePath = filePath;
        _createClassDataSources = createClassDataSources;
    }

    public TestEntry<T> CreateVoid(
        string methodName,
        string fullyQualifiedName,
        int lineNumber,
        int methodIndex,
        int attributeGroupIndex,
        int startColumnNumber = 0,
        int endLineNumber = 0,
        int endColumnNumber = 0) =>
        CreatePlain(TestEntryFactory.VoidReturnType, methodName, fullyQualifiedName, lineNumber,
            methodIndex, attributeGroupIndex, startColumnNumber, endLineNumber, endColumnNumber);

    public TestEntry<T> CreateTask(
        string methodName,
        string fullyQualifiedName,
        int lineNumber,
        int methodIndex,
        int attributeGroupIndex,
        int startColumnNumber = 0,
        int endLineNumber = 0,
        int endColumnNumber = 0) =>
        CreatePlain(TestEntryFactory.TaskReturnType, methodName, fullyQualifiedName, lineNumber,
            methodIndex, attributeGroupIndex, startColumnNumber, endLineNumber, endColumnNumber);

    public TestEntry<T> CreateValueTask(
        string methodName,
        string fullyQualifiedName,
        int lineNumber,
        int methodIndex,
        int attributeGroupIndex,
        int startColumnNumber = 0,
        int endLineNumber = 0,
        int endColumnNumber = 0) =>
        CreatePlain(TestEntryFactory.ValueTaskReturnType, methodName, fullyQualifiedName, lineNumber,
            methodIndex, attributeGroupIndex, startColumnNumber, endLineNumber, endColumnNumber);

    private TestEntry<T> CreatePlain(
        Type returnType,
        string methodName,
        string fullyQualifiedName,
        int lineNumber,
        int methodIndex,
        int attributeGroupIndex,
        int startColumnNumber,
        int endLineNumber,
        int endColumnNumber)
    {
        var classDataSources = _createClassDataSources?.Invoke() ?? [];
        return new()
        {
            MethodName = methodName,
            FullyQualifiedName = fullyQualifiedName,
            FilePath = _filePath,
            LineNumber = lineNumber,
            StartColumnNumber = startColumnNumber,
            EndLineNumber = endLineNumber,
            EndColumnNumber = endColumnNumber,
            MethodMetadata = MethodMetadataFactory.Create(methodName, typeof(T), returnType, _classMetadata),
            CreateInstance = _createInstance,
            InvokeBody = _invokeBody,
            MethodIndex = methodIndex,
            CreateAttributes = _createAttributes,
            AttributeGroupIndex = attributeGroupIndex,
            ClassDataSources = classDataSources,
            HasDataSource = classDataSources.Length > 0,
        };
    }

    public TestEntry<T> Create(
        string methodName,
        string fullyQualifiedName,
        int lineNumber,
        int methodIndex,
        int attributeGroupIndex,
        int startColumnNumber = 0,
        int endLineNumber = 0,
        int endColumnNumber = 0,
        Type? returnType = null,
        ParameterMetadata[]? parameters = null,
        int repeatCount = 0,
        string[]? categories = null,
        string[]? properties = null,
        string[]? dependsOn = null,
        TestDependency[]? dependencies = null,
        IDataSourceAttribute[]? testDataSources = null,
        string? filePath = null)
    {
        var classDataSources = _createClassDataSources?.Invoke() ?? [];
        return TestEntryFactory.CreateWithClassMetadata(
            methodName, fullyQualifiedName, filePath ?? _filePath, lineNumber, _classMetadata,
            _createInstance, _invokeBody, methodIndex, _createAttributes, attributeGroupIndex,
            returnType ?? TestEntryFactory.TaskReturnType, parameters: parameters,
            startColumnNumber: startColumnNumber, endLineNumber: endLineNumber, endColumnNumber: endColumnNumber,
            hasDataSource: testDataSources is { Length: > 0 } || classDataSources.Length > 0,
            repeatCount: repeatCount, categories: categories, properties: properties, dependsOn: dependsOn,
            dependencies: dependencies, testDataSources: testDataSources, classDataSources: classDataSources);
    }

    /// <summary>
    /// Creates an entry whose only additions to a plain one are method data sources, parameters or a
    /// return type. Generated code calls this with positional arguments.
    /// </summary>
    /// <param name="returnType">The method's return type, or <c>null</c> for <see cref="Task"/>, as in <see cref="Create"/>.</param>
    /// <param name="parameterSignature">
    /// The parameters of the public instance method <paramref name="methodName"/>, declared on
    /// <typeparamref name="T"/>, or <c>null</c> when it has none. This method attaches the reflection lookup
    /// to the elements, so the array and its elements must be new for every entry.
    /// </param>
    public TestEntry<T> CreateData(
        string methodName,
        string fullyQualifiedName,
        int lineNumber,
        int methodIndex,
        int attributeGroupIndex,
        int startColumnNumber,
        int endLineNumber,
        int endColumnNumber,
        Type? returnType,
        ParameterMetadata[]? parameterSignature,
        params IDataSourceAttribute[] testDataSources) =>
        Create(methodName, fullyQualifiedName, lineNumber, methodIndex, attributeGroupIndex,
            startColumnNumber, endLineNumber, endColumnNumber, returnType,
            parameterSignature is null
                ? null
                : ParameterMetadataFactory.ForMethod(typeof(T), methodName, isStatic: false, parameterSignature),
            testDataSources: testDataSources);
}
