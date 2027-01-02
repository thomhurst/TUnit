using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;

namespace TUnit.Core;

/// <summary>
/// A self-contained test registration unit emitted by the source generator.
/// Contains everything needed to filter, materialize, and execute a single test:
/// pure data for filtering, behavioral delegates for execution, and property
/// descriptors for injection — all without reflection at runtime.
/// </summary>
/// <remarks>
/// <para>
/// Delegate properties (InvokeBody, CreateAttributes, CreateInstance) are shared
/// across all entries in a class — they point to class-level switch methods.
/// Per-test differentiation is via MethodIndex and AttributeGroupIndex.
/// This means zero per-test methods in the generated assembly.
/// </para>
/// </remarks>
#if !DEBUG
[EditorBrowsable(EditorBrowsableState.Never)]
#endif
public sealed class TestEntry<
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors
        | DynamicallyAccessedMemberTypes.PublicProperties
        | DynamicallyAccessedMemberTypes.PublicMethods)] T> where T : class
{
    // --- Identity (pure data for filtering — no JIT needed) ---

    /// <summary>
    /// Test name. For an instantiation of a generic test method this includes the type arguments
    /// (for example <c>Method&lt;int&gt;</c>); the bare method name is <see cref="MethodMetadata"/>'s Name.
    /// </summary>
    public required string MethodName { get; init; }

    /// <summary>
    /// For an instantiation of a generic test method, its fully qualified type arguments (for example
    /// <c>&lt;global::A.Payload&gt;</c>). <see cref="MethodName"/> drops namespaces, so test ids use this
    /// to tell apart instantiations over same-named types from different namespaces.
    /// </summary>
    public string? MethodTypeArgumentsIdentity { get; init; }

    /// <summary>
    /// For an instantiation of a generic test method, the 1-based attribute indices in reflection order
    /// corresponding to <see cref="TestDataSources"/> when split across instantiations.
    /// </summary>
    public int[]? TestDataSourceIndices { get; init; }

    /// <summary>
    /// The number of steps from the test class to the base class that declares the test method, or 0 when the
    /// test class declares it. Test ids of inherited tests end with it.
    /// </summary>
    public int InheritanceDepth { get; init; }

    /// <summary>Fully qualified name: Namespace.Class.Method</summary>
    public required string FullyQualifiedName { get; init; }

    /// <summary>Source file path.</summary>
    public required string FilePath { get; init; }

    /// <summary>Source start line number. This preserves the existing LineNumber semantics for backwards compatibility.</summary>
    public required int LineNumber { get; init; }

    /// <summary>Source start column number. Uses a one-based column index; zero indicates the exact column is unavailable for fallback/no-span locations.</summary>
    public int StartColumnNumber { get; init; }

    /// <summary>Source end line number.</summary>
    public int EndLineNumber { get; init; }

    /// <summary>Source end column number. Uses a one-based column index; zero indicates the exact column is unavailable for fallback/no-span locations.</summary>
    public int EndColumnNumber { get; init; }

    /// <summary>Pre-extracted categories for fast filtering.</summary>
    public string[] Categories { get; init; } = [];

    /// <summary>Pre-extracted "key=value" property pairs for fast filtering.</summary>
    public string[] Properties { get; init; } = [];

    /// <summary>Dependency strings for fast BFS filtering: "ClassName:MethodName".</summary>
    public string[] DependsOn { get; init; } = [];

    /// <summary>Pre-built TestDependency objects for the engine's dependency resolver.</summary>
    public TestDependency[] Dependencies { get; init; } = [];

    /// <summary>Whether this test has data sources.</summary>
    public bool HasDataSource { get; init; }

    /// <summary>Repeat count from RepeatAttribute, or 0.</summary>
    public int RepeatCount { get; init; }

    // --- Structural metadata (pre-built by source generator in .cctor) ---

    /// <summary>Pre-built method metadata (name, return type, parameters, class metadata).</summary>
    public required MethodMetadata MethodMetadata { get; init; }

    // --- Class-level shared delegates (1 JIT each, shared by ALL entries in this class) ---

    /// <summary>
    /// Consolidated class-level invoker. All tests in the class share this delegate;
    /// each test dispatches via its MethodIndex. One JIT per class.
    /// </summary>
    public required Func<T, int, object?[], CancellationToken, ValueTask> InvokeBody { get; init; }

    /// <summary>Method index for InvokeBody dispatch.</summary>
    public required int MethodIndex { get; init; }

    /// <summary>
    /// Consolidated class-level attribute factory. All tests in the class share this delegate;
    /// each test dispatches via its AttributeGroupIndex. One JIT per class.
    /// </summary>
    public required Func<int, Attribute[]> CreateAttributes { get; init; }

    /// <summary>Attribute group index for CreateAttributes dispatch.</summary>
    public required int AttributeGroupIndex { get; init; }

    /// <summary>AOT-safe factory to create test class instances. Shared by all entries in class.</summary>
    public required Func<Type[], object?[], T> CreateInstance { get; init; }

    // --- Data sources (pre-separated by source generator — no runtime scanning needed) ---

    /// <summary>Method-level data source attributes (Arguments, MethodDataSource, etc.).</summary>
    public IDataSourceAttribute[] TestDataSources { get; init; } = [];

    /// <summary>Class-level data source attributes.</summary>
    public IDataSourceAttribute[] ClassDataSources { get; init; } = [];

    // --- Property injection (source-generated, no reflection needed) ---

    /// <summary>Properties with data source attributes that need injection.</summary>
    public InjectableProperty[] InjectableProperties { get; init; } = [];

    /// <summary>
    /// Constructs a TestMetadata&lt;T&gt; from this entry's data and delegates.
    /// </summary>
    // Cached arrays — built once from immutable fields. The class-shared InvokeBody/CreateAttributes
    // delegates and their indexes are forwarded directly onto the resulting TestMetadata so there is
    // no per-test closure allocation on the hot path.
    private PropertyDataSource[]? _cachedPropertyDataSources;
    private PropertyInjectionData[]? _cachedPropertyInjections;

    internal TestMetadata<T> ToTestMetadata(string testSessionId)
    {
        return new TestMetadata<T>
        {
            TestName = MethodName,
            TestClassType = typeof(T),
            // The bare method name, as in reflection mode: it forms the tree-node filter path and
            // the MTP method identifier's method name (#7105). TestName keeps the type arguments.
            TestMethodName = MethodMetadata.Name,
            MethodTypeArgumentsIdentity = MethodTypeArgumentsIdentity,
            MethodDataSourceIndices = TestDataSourceIndices,
            InheritanceDepth = InheritanceDepth,
            Dependencies = Dependencies,
            DataSources = TestDataSources,
            ClassDataSources = ClassDataSources,
            PropertyDataSources = _cachedPropertyDataSources ??= BuildPropertyDataSources(),
            PropertyInjections = _cachedPropertyInjections ??= BuildPropertyInjections(),
            InstanceFactory = CreateInstance,
            IndexedInvokeBody = InvokeBody,
            MethodIndex = MethodIndex,
            AttributeFactory = TestEntrySentinel.IndexedAttributeFactoryPlaceholder,
            IndexedAttributeFactory = CreateAttributes,
            AttributeGroupIndex = AttributeGroupIndex,
            FilePath = FilePath,
            LineNumber = LineNumber,
            StartColumnNumber = StartColumnNumber,
            EndLineNumber = EndLineNumber,
            EndColumnNumber = EndColumnNumber,
            MethodMetadata = MethodMetadata,
            RepeatCount = RepeatCount > 0 ? RepeatCount : null,
            TestSessionId = testSessionId,
        };
    }

    private PropertyDataSource[] BuildPropertyDataSources()
    {
        if (InjectableProperties.Length == 0) return [];
        var result = new PropertyDataSource[InjectableProperties.Length];
        for (var i = 0; i < InjectableProperties.Length; i++)
        {
            result[i] = new PropertyDataSource
            {
                PropertyName = InjectableProperties[i].Name,
                PropertyType = InjectableProperties[i].Type,
                DataSource = InjectableProperties[i].DataSource,
            };
        }
        return result;
    }

    private PropertyInjectionData[] BuildPropertyInjections()
    {
        if (InjectableProperties.Length == 0) return [];
        var result = new PropertyInjectionData[InjectableProperties.Length];
        for (var i = 0; i < InjectableProperties.Length; i++)
        {
            var prop = InjectableProperties[i];
            result[i] = new PropertyInjectionData
            {
                PropertyName = prop.Name,
                PropertyType = prop.Type,
                Setter = prop.SetValue,
                // ValueFactory is populated by the engine's data generation pipeline at execution time.
                // PropertyDataSources (on TestMetadata) provides the IDataSourceAttribute that generates
                // the actual value; this factory is a placeholder that gets replaced before injection.
                ValueFactory = static () => null,
            };
        }
        return result;
    }
}

// Non-generic holder so the placeholder delegate is shared across every closed TestEntry<T> —
// a static field on the generic type would otherwise be duplicated per closed type (Sonar S2743).
internal static class TestEntrySentinel
{
    // Satisfies TestMetadata's `required` AttributeFactory without a per-test allocation.
    // GetOrCreateAttributes guards against invocation by checking this reference and throws with
    // TestName/TestClassType context; this fallback message only surfaces if that guard is bypassed.
    internal static readonly Func<Attribute[]> IndexedAttributeFactoryPlaceholder =
        static () => throw new InvalidOperationException(
            "TestEntry attribute factory placeholder invoked without test context; call site should have dispatched via IndexedAttributeFactory.");
}
