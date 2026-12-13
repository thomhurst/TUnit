using Microsoft.Testing.Platform.Requests;
using TUnit.Core;

namespace TUnit.Engine.Services;

/// <summary>
/// Equality comparer for TestMetadata based on unique test properties.
/// Used to compare metadata instances that represent the same test.
/// </summary>
internal sealed class TestMetadataEqualityComparer : IEqualityComparer<TestMetadata>
{
    public static readonly TestMetadataEqualityComparer Instance = new();

    public bool Equals(TestMetadata? x, TestMetadata? y)
    {
        if (ReferenceEquals(x, y)) return true;
        if (x is null || y is null) return false;

        // For dynamic tests, also compare DynamicTestIndex to distinguish
        // multiple dynamic tests targeting the same method with different arguments
        var bothDynamic = false;
        if (x is IDynamicTestMetadata xDynamic && y is IDynamicTestMetadata yDynamic)
        {
            if (xDynamic.DynamicTestIndex != yDynamic.DynamicTestIndex)
            {
                return false;
            }

            bothDynamic = true;
        }

        return x.TestClassType == y.TestClassType &&
               x.TestMethodName == y.TestMethodName &&
               x.TestName == y.TestName &&
               // The test name drops namespaces, so instantiations over A.Payload and B.Payload share
               // it (#7105). Their type arguments still tell them apart.
               x.MethodTypeArgumentsIdentity == y.MethodTypeArgumentsIdentity &&
               SameTypes(x.GenericMethodTypeArguments, y.GenericMethodTypeArguments) &&
               // Overloads share the class, method name and test name (#7207); their parameters tell them apart.
               SameParameters(x.MethodMetadata.Parameters, y.MethodMetadata.Parameters) &&
               // Older source generation erases some parameter shapes, so
               // the declaration site is what separates overloads whose parameter metadata still matches. The
               // column separates such overloads declared on one line.
               // A dynamic test's location is its creator's, not the method's, and differs between the
               // discovery paths that can both yield it (reflection mode runs source-generated dynamic
               // sources and its own builder scan), so it must not split one dynamic test into two.
               (bothDynamic ||
                (x.LineNumber == y.LineNumber &&
                 x.StartColumnNumber == y.StartColumnNumber &&
                 string.Equals(x.FilePath, y.FilePath, StringComparison.Ordinal)));
    }

    private static bool SameParameters(ParameterMetadata[] x, ParameterMetadata[] y)
    {
        if (ReferenceEquals(x, y)) return true;
        if (x.Length != y.Length) return false;

        for (var i = 0; i < x.Length; i++)
        {
            // Parameters that use type parameters are emitted with a placeholder Type, so their TypeInfo is
            // what distinguishes M(T) from M(object).
            if (x[i].Type != y[i].Type || !SameTypeInfo(x[i].TypeInfo, y[i].TypeInfo)) return false;
        }

        return true;
    }

    private static bool SameTypeInfo(TypeInfo? x, TypeInfo? y)
    {
        if (x is ArrayType ax && y is ArrayType ay)
        {
            return ax.Rank == ay.Rank && ax.IsVector == ay.IsVector && SameTypeInfo(ax.ElementType, ay.ElementType);
        }

        if (x is ConstructedGeneric cx && y is ConstructedGeneric cy)
        {
            // Record equality compares the TypeArguments array by reference.
            if (cx.GenericDefinition != cy.GenericDefinition || cx.TypeArguments.Length != cy.TypeArguments.Length) return false;

            for (var i = 0; i < cx.TypeArguments.Length; i++)
            {
                if (!SameTypeInfo(cx.TypeArguments[i], cy.TypeArguments[i])) return false;
            }

            return true;
        }

        return Equals(x, y);
    }

    private static bool SameTypes(Type[]? x, Type[]? y)
    {
        if (ReferenceEquals(x, y)) return true;
        if (x is null || y is null || x.Length != y.Length) return false;

        for (var i = 0; i < x.Length; i++)
        {
            if (x[i] != y[i]) return false;
        }

        return true;
    }

    public int GetHashCode(TestMetadata obj)
    {
        unchecked
        {
            int hash = 17;
            hash = hash * 31 + (obj.TestClassType?.GetHashCode() ?? 0);
            hash = hash * 31 + (obj.TestMethodName?.GetHashCode() ?? 0);
            hash = hash * 31 + (obj.TestName?.GetHashCode() ?? 0);

            // Include DynamicTestIndex in hash for dynamic tests
            if (obj is IDynamicTestMetadata dynamicMetadata)
            {
                hash = hash * 31 + dynamicMetadata.DynamicTestIndex;
            }

            return hash;
        }
    }
}

/// <summary>
/// Expands filtered test metadata to include all transitive dependencies.
/// Ensures that when tests are filtered, their dependency tests are also included.
/// </summary>
internal sealed class MetadataDependencyExpander
{
    private readonly IMetadataFilterMatcher _filterMatcher;

    public MetadataDependencyExpander(IMetadataFilterMatcher filterMatcher)
    {
        _filterMatcher = filterMatcher ?? throw new ArgumentNullException(nameof(filterMatcher));
    }

    public HashSet<TestMetadata> ExpandToIncludeDependencies(
        IEnumerable<TestMetadata> allMetadata,
        ITestExecutionFilter? filter)
    {
        var metadataList = allMetadata.ToList();

        if (filter == null)
        {
            return new HashSet<TestMetadata>(metadataList, TestMetadataEqualityComparer.Instance);
        }

        var matchingMetadata = metadataList
            .Where(m => _filterMatcher.CouldMatchFilter(m, filter))
            .ToList();

        var result = new HashSet<TestMetadata>(matchingMetadata, TestMetadataEqualityComparer.Instance);

        // Fast path: check if any matching metadata has dependencies
        var hasDependencies = false;
        foreach (var m in matchingMetadata)
        {
            if (m.Dependencies.Length > 0)
            {
                hasDependencies = true;
                break;
            }
        }

        if (!hasDependencies)
        {
            // No dependencies to expand - return early
            return result;
        }

        // Build indexes for O(1) dependency lookup instead of O(n) scanning
        // Index by class type for class-level dependencies
        var byClassType = new Dictionary<Type, List<TestMetadata>>();
        // Index by (class type, method name) for specific method dependencies
        var byClassAndMethod = new Dictionary<(Type, string), List<TestMetadata>>();
        // Index by method name for same-class dependencies
        var byMethodName = new Dictionary<string, List<TestMetadata>>();

        foreach (var metadata in metadataList)
        {
            var classType = metadata.TestClassType;
            var methodName = metadata.TestMethodName;

            // Add to class type index
            byClassType.AddToList(classType, metadata);

            // Add to class+method index
            byClassAndMethod.AddToList((classType, methodName), metadata);

            // Add to method name index
            byMethodName.AddToList(methodName, metadata);
        }

        var queue = new Queue<TestMetadata>(matchingMetadata);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();

            foreach (var dependency in current.Dependencies)
            {
                // Get candidate list based on dependency type for O(1) lookup
                IEnumerable<TestMetadata> candidates;

                // When matching same-class dependencies by method name only, the candidate
                // list spans all classes, so we must additionally filter by the current
                // test's class type inside the loop below (avoids a per-iteration closure).
                var filterByCurrentClassType = false;

                if (dependency.ClassType != null && !string.IsNullOrEmpty(dependency.MethodName))
                {
                    // Specific class and method - use most specific index
                    var key = (dependency.ClassType, dependency.MethodName!);
                    if (byClassAndMethod.TryGetValue(key, out var list))
                    {
                        candidates = list;
                    }
                    else
                    {
                        // For generic types or inheritance, fall back to class index
                        candidates = byClassType.TryGetValue(dependency.ClassType, out var classList)
                            ? classList
                            : [];
                    }
                }
                else if (dependency.ClassType != null)
                {
                    // Class-level dependency - all tests in the class
                    candidates = byClassType.TryGetValue(dependency.ClassType, out var list)
                        ? list
                        : [];
                }
                else if (!string.IsNullOrEmpty(dependency.MethodName))
                {
                    // Same-class dependency by method name - look up by method name, then filter by class
                    if (byMethodName.TryGetValue(dependency.MethodName!, out var list))
                    {
                        candidates = list;
                        filterByCurrentClassType = true;
                    }
                    else
                    {
                        candidates = [];
                    }
                }
                else
                {
                    // Fallback for edge cases
                    candidates = metadataList;
                }

                foreach (var candidateMetadata in candidates)
                {
                    if (filterByCurrentClassType && candidateMetadata.TestClassType != current.TestClassType)
                    {
                        continue;
                    }

                    if (dependency.Matches(candidateMetadata, current))
                    {
                        if (result.Add(candidateMetadata))
                        {
                            queue.Enqueue(candidateMetadata);
                        }
                    }
                }
            }
        }

        return result;
    }
}
