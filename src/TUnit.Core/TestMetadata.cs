using System.Diagnostics.CodeAnalysis;

namespace TUnit.Core;

/// <summary>
/// Unified metadata for a test, fully AOT-compatible with no reflection dependencies
/// </summary>
public abstract class TestMetadata
{
    public required string TestName { get; init; }

    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicMethods)]
    public required Type TestClassType { get; init; }

    public required string TestMethodName { get; init; }

    public TestDependency[] Dependencies { get; init; } = [];

    public required IDataSourceAttribute[] DataSources { get; init; } = [];

    public required IDataSourceAttribute[] ClassDataSources { get; init; } = [];

    public required PropertyDataSource[] PropertyDataSources { get; init; } = [];

    /// <summary>
    /// AOT-safe factory to create test class instance
    /// Accepts type arguments for generic types and constructor arguments array
    /// For non-generic types, typeArgs will be Type.EmptyTypes
    /// </summary>
    public Func<Type[], object?[], object> InstanceFactory { get; init; } = null!;

    /// <summary>
    /// AOT-safe test method invoker
    /// Returns Task for all test methods (sync methods wrapped in Task.CompletedTask)
    /// </summary>
    public Func<object, object?[], Task>? TestInvoker { get; init; }

    public required string FilePath { get; init; }

    public required int LineNumber { get; init; }

    internal int StartColumnNumber { get; init; }

    internal int EndLineNumber { get; init; }

    internal int EndColumnNumber { get; init; }

    public required MethodMetadata MethodMetadata { get; init; }

    public GenericTypeInfo? GenericTypeInfo { get; init; }

    public GenericMethodInfo? GenericMethodInfo { get; init; }

    public Type[]? GenericMethodTypeArguments { get; init; }

    /// <summary>
    /// The fully qualified type arguments of a source-generated generic-method instantiation, such as
    /// <c>&lt;global::A.Payload&gt;</c>. Test ids use it because <see cref="TestName"/> drops namespaces,
    /// so instantiations over same-named types from different namespaces would otherwise share an id.
    /// </summary>
    internal string? MethodTypeArgumentsIdentity { get; init; }

    /// <summary>
    /// 1-based attribute indices in reflection order for <see cref="DataSources"/> when a generic
    /// method's sources are split across concrete instantiations.
    /// </summary>
    internal int[]? MethodDataSourceIndices { get; init; }

    public required Func<Attribute[]> AttributeFactory { get; init; }

    /// <summary>
    /// Class-shared indexed attribute factory. When set, used in preference to <see cref="AttributeFactory"/>
    /// so TestEntry-emitted metadata avoids allocating a per-test closure over <see cref="AttributeGroupIndex"/>.
    /// </summary>
    internal Func<int, Attribute[]>? IndexedAttributeFactory { get; init; }

    /// <summary>
    /// Index passed to <see cref="IndexedAttributeFactory"/>. Unused unless that property is set.
    /// </summary>
    internal int AttributeGroupIndex { get; init; }

    private Attribute[]? _cachedAttributes;

    /// <summary>
    /// Returns the cached attributes array, creating it from <see cref="IndexedAttributeFactory"/>
    /// (preferred) or <see cref="AttributeFactory"/> on first call. Subsequent calls return the same array.
    /// </summary>
    internal Attribute[] GetOrCreateAttributes()
    {
        // Benign race: factories are idempotent, so on contention we may build two arrays and
        // discard the loser. CAS publishes exactly one and every future reader sees it — cheaper
        // than a lock on the hot path.
        var cached = _cachedAttributes;
        if (cached is not null)
        {
            return cached;
        }

        var indexed = IndexedAttributeFactory;
        Attribute[] produced;
        if (indexed is not null)
        {
            produced = indexed(AttributeGroupIndex);
        }
        else
        {
            // Throw with test context at the call site so diagnostics identify the offending
            // metadata — the sentinel delegate itself has no access to TestName/TestClassType.
            if (ReferenceEquals(AttributeFactory, TestEntrySentinel.IndexedAttributeFactoryPlaceholder))
            {
                throw new InvalidOperationException(
                    $"Test metadata for '{TestName}' on '{TestClassType?.FullName}' is missing an attribute factory. Either IndexedAttributeFactory or AttributeFactory must be supplied.");
            }
            produced = AttributeFactory();
        }
        return Interlocked.CompareExchange(ref _cachedAttributes, produced, null) ?? produced;
    }

    /// <summary>
    /// Pre-extracted repeat count from RepeatAttribute.
    /// Null if no repeat attribute is present (defaults to 0 at usage site).
    /// Pre-extracting this avoids instantiating all attributes just to read the repeat count.
    /// </summary>
    public int? RepeatCount { get; init; }

    public PropertyInjectionData[] PropertyInjections { get; init; } = [];

    /// <summary>
    /// Test session ID used for data generation. Callers must assign a real session id before
    /// any data-generation code reads it; defaulting to an empty string avoids the per-instance
    /// <see cref="Guid.NewGuid"/> allocation that every engine caller immediately overwrites.
    /// </summary>
    public string TestSessionId { get; set; } = string.Empty;

    /// <summary>
    /// The depth of inheritance for this test method.
    /// 0 = method is defined directly in the test class
    /// 1 = method is inherited from immediate base class
    /// 2 = method is inherited from base's base class, etc.
    /// </summary>
    public int InheritanceDepth { get; set; } = 0;

    /// <summary>
    /// Factory delegate that creates an ExecutableTest for this metadata.
    /// Both AOT and reflection modes must provide delegates with identical signatures.
    /// The delegates encapsulate all mode-specific behavior.
    /// </summary>
    public abstract Func<ExecutableTestCreationContext, TestMetadata, AbstractExecutableTest> CreateExecutableTestFactory { get; }

    /// <summary>
    /// Cached treenode filter path built from this metadata's assembly/namespace/class/method.
    /// The path is metadata-scoped (independent of per-test data row), so populating once amortises
    /// across every test instance derived from this metadata during filter pre-check. Benign race
    /// on first write — string is deterministic so a torn winner is still correct.
    /// </summary>
    internal string? CachedFilterPath { get; set; }

    private string? _cachedMethodLatencyKey;

    /// <summary>
    /// Cached overload-aware method identity used by adaptive latency telemetry, shared across
    /// every data row derived from this test method metadata.
    /// </summary>
    internal string? CachedMethodLatencyKey => Volatile.Read(ref _cachedMethodLatencyKey);

    internal string GetOrAddMethodLatencyKey(string candidate)
        => Interlocked.CompareExchange(ref _cachedMethodLatencyKey, candidate, null) ?? candidate;
}

public sealed class GenericTypeInfo
{
    public string[] ParameterNames { get; init; } = [];

    public GenericParameterConstraints[] Constraints { get; init; } = [];
}

public sealed class GenericMethodInfo
{
    public string[] ParameterNames { get; init; } = [];

    public GenericParameterConstraints[] Constraints { get; init; } = [];

    public int[] ParameterPositions { get; init; } = [];
}

public sealed class GenericParameterConstraints
{
    public required string ParameterName { get; init; }

    public Type? BaseTypeConstraint { get; init; }

    public Type[] InterfaceConstraints { get; init; } = [];

    public bool HasDefaultConstructorConstraint { get; init; }

    public bool HasReferenceTypeConstraint { get; init; }

    public bool HasValueTypeConstraint { get; init; }

    public bool HasNotNullConstraint { get; init; }
}

public sealed class PropertyInjectionData
{
    public required string PropertyName { get; init; }
    public required Type PropertyType { get; init; }
    public required Action<object, object?> Setter { get; init; }
    public required Func<object?> ValueFactory { get; init; }
    public PropertyInjectionData[] NestedPropertyInjections { get; init; } = [
    ];

    /// <summary>
    /// Factory to extract nested property values from the parent object.
    /// Returns a dictionary mapping property names to their values for nested injection.
    /// </summary>
    public Func<object?, Dictionary<string, object?>>? NestedPropertyValueFactory { get; init; }
}
