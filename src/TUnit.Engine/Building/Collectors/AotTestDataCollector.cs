using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Testing.Platform.Requests;
using TUnit.Core;
using TUnit.Core.Helpers;
using TUnit.Core.Interfaces;
using TUnit.Engine.Building.Interfaces;
using TUnit.Engine.Helpers;
using TUnit.Engine.Services;

namespace TUnit.Engine.Building.Collectors;

/// <summary>
/// AOT-compatible test data collector that uses source-generated test metadata.
/// Operates without reflection by leveraging pre-compiled test sources.
/// </summary>
internal sealed class AotTestDataCollector : ITestDataCollector
{
    [UnconditionalSuppressMessage("Trimming", "IL2046", Justification = "AOT implementation uses source-generated metadata, not reflection")]
    [UnconditionalSuppressMessage("AOT", "IL3051", Justification = "AOT implementation uses source-generated metadata, not dynamic code")]
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Dynamic tests are optional and not used in AOT scenarios")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Dynamic tests are optional and not used in AOT scenarios")]
    public Task<IEnumerable<TestMetadata>> CollectTestsAsync(string testSessionId)
    {
        return CollectTestsAsync(testSessionId, filter: null);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2046", Justification = "AOT implementation uses source-generated metadata, not reflection")]
    [UnconditionalSuppressMessage("AOT", "IL3051", Justification = "AOT implementation uses source-generated metadata, not dynamic code")]
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Dynamic tests are optional and not used in AOT scenarios")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Dynamic tests are optional and not used in AOT scenarios")]
    public async Task<IEnumerable<TestMetadata>> CollectTestsAsync(string testSessionId, ITestExecutionFilter? filter)
    {
        var filterHints = MetadataFilterMatcher.ExtractFilterHints(filter);
        var allResults = new List<TestMetadata>();

        // Dynamic tests are never pruned, and a builder can give one a [DependsOn] at run time that no test
        // entry's filter data shows. With a filter, collect them first so their dependency classes are kept (#7969).
        List<TestMetadata>? dynamicTests = null;
        if (filterHints.HasHints)
        {
            dynamicTests = [];
            await foreach (var metadata in CollectDynamicTestsStreaming(testSessionId))
            {
                dynamicTests.Add(metadata);
            }
        }

        if (!Sources.TestEntries.IsEmpty)
        {
            var dynamicDependencyClasses = dynamicTests is null ? [] : DependencyClassMatcher.GetDependencyClasses(dynamicTests);
            allResults.AddRange(CollectTestsFromTestEntries(testSessionId, filterHints, dynamicDependencyClasses));
        }

        if (dynamicTests is not null)
        {
            allResults.AddRange(dynamicTests);
            return allResults;
        }

        await foreach (var metadata in CollectDynamicTestsStreaming(testSessionId))
        {
            allResults.Add(metadata);
        }

        return allResults;
    }

    /// <summary>
    /// Collects tests from TestEntry sources (the new fast path).
    /// Uses TestEntryFilterData for pure-data filtering, then materializes only matching entries.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Materialization uses source-generated metadata")]
    private IEnumerable<TestMetadata> CollectTestsFromTestEntries(
        string testSessionId,
        FilterHints filterHints,
        List<Type> dynamicDependencyClasses)
    {
        // Phase 0: Resolve lazy sources in parallel for type-matched classes.
        // This turns sequential per-class JIT into parallel JIT, significantly
        // reducing discovery time for large test suites.
        if (Sources.TestEntries.Count > 1)
        {
            var sourcesToResolve = new List<ITestEntrySource>(Sources.TestEntries.Count);
            foreach (var kvp in Sources.TestEntries)
            {
                if (!filterHints.HasHints || filterHints.CouldTypeMatch(kvp.Key))
                {
                    sourcesToResolve.Add(kvp.Value);
                }
            }

            if (sourcesToResolve.Count > 1)
            {
                Parallel.ForEach(sourcesToResolve, static source => _ = source.Count);
            }
        }

        // Phase 1: Filter using pure data (no JIT of test-specific methods)
        var matching = new List<(ITestEntrySource Source, int Index)>();
        var hasDependencies = false;

        foreach (var kvp in Sources.TestEntries)
        {
            var classType = kvp.Key;
            var source = kvp.Value;

            if (filterHints.HasHints && !filterHints.CouldTypeMatch(classType))
            {
                continue;
            }

            for (var i = 0; i < source.Count; i++)
            {
                var filterData = source.GetFilterData(i);

                if (!filterHints.HasHints || filterHints.CouldMatch(filterData.ClassName, filterData.MethodName))
                {
                    matching.Add((source, i));
                    if (filterData.DependsOn.Length > 0)
                    {
                        hasDependencies = true;
                    }
                }
            }
        }

        // Phase 1b: Add the classes that dynamic tests depend on, which no entry's filter data names.
        if (filterHints.HasHints && dynamicDependencyClasses.Count > 0)
        {
            var alreadyMatching = new HashSet<(ITestEntrySource, int)>(matching);

            foreach (var kvp in Sources.TestEntries)
            {
                var satisfiesDependency = false;
                foreach (var dependencyClass in dynamicDependencyClasses)
                {
                    if (DependencyClassMatcher.CouldSatisfy(kvp.Key, dependencyClass))
                    {
                        satisfiesDependency = true;
                        break;
                    }
                }

                if (!satisfiesDependency)
                {
                    continue;
                }

                for (var i = 0; i < kvp.Value.Count; i++)
                {
                    if (alreadyMatching.Add((kvp.Value, i)))
                    {
                        matching.Add((kvp.Value, i));
                        if (kvp.Value.GetFilterData(i).DependsOn.Length > 0)
                        {
                            hasDependencies = true;
                        }
                    }
                }
            }
        }

        // Phase 2: Expand dependencies via BFS (only if needed)
        HashSet<(ITestEntrySource, int)>? expandedSet = null;
        if (hasDependencies)
        {
            // A list per name: overloads share the class and method name, and [DependsOn(name)] covers all of them.
            var byClassAndMethod = new Dictionary<(string, string), List<(ITestEntrySource Source, int Index)>>();
            var byClass = new Dictionary<string, List<(ITestEntrySource Source, int Index)>>();

            foreach (var kvp in Sources.TestEntries)
            {
                var source = kvp.Value;
                for (var i = 0; i < source.Count; i++)
                {
                    var fd = source.GetFilterData(i);
                    var pair = (source, i);
                    byClassAndMethod.AddToList((fd.ClassName, fd.MethodName), pair);

                    byClass.AddToList(fd.ClassName, pair);
                }
            }

            expandedSet = new HashSet<(ITestEntrySource, int)>(matching);
            var queue = new Queue<(ITestEntrySource Source, int Index)>(matching);

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                var fd = current.Source.GetFilterData(current.Index);

                foreach (var dep in fd.DependsOn)
                {
                    var sep = dep.IndexOf(':');
                    if (sep < 0) continue;

                    var depClass = sep == 0 ? fd.ClassName : dep[..sep];
                    var depMethod = dep[(sep + 1)..];

                    if (depMethod.Length > 0)
                    {
                        if (byClassAndMethod.TryGetValue((depClass, depMethod), out var methodEntries))
                        {
                            foreach (var depEntry in methodEntries)
                            {
                                if (expandedSet.Add(depEntry))
                                    queue.Enqueue(depEntry);
                            }
                        }
                    }
                    else
                    {
                        if (byClass.TryGetValue(depClass, out var classEntries))
                        {
                            foreach (var depEntry in classEntries)
                            {
                                if (expandedSet.Add(depEntry))
                                    queue.Enqueue(depEntry);
                            }
                        }
                    }
                }
            }
        }

        // Phase 3: Materialize
        var toMaterialize = expandedSet ?? (IEnumerable<(ITestEntrySource Source, int Index)>)matching;
        var results = new List<TestMetadata>();

        foreach (var (source, index) in toMaterialize)
        {
            var materialized = source.Materialize(index, testSessionId);
            for (var i = 0; i < materialized.Count; i++)
            {
                results.Add(materialized[i]);
            }
        }

        return results;
    }

    [RequiresUnreferencedCode("Dynamic test collection requires expression compilation and reflection")]
    private async IAsyncEnumerable<TestMetadata> CollectDynamicTestsStreaming(
        string testSessionId,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (Sources.DynamicTestSources.Count == 0)
        {
            yield break;
        }

        // Stream from each dynamic test source
        foreach (var source in Sources.DynamicTestSources)
        {
            cancellationToken.ThrowIfCancellationRequested();

            IEnumerable<AbstractDynamicTest> dynamicTests;
            TestMetadata? failedMetadata = null;

            try
            {
                dynamicTests = source.CollectDynamicTests(testSessionId);
            }
            catch (Exception ex)
            {
                // Create a failed test metadata for this dynamic test source
                failedMetadata = CreateFailedTestMetadataForDynamicSource(source, ex);
                dynamicTests = [];
            }

            if (failedMetadata != null)
            {
                yield return failedMetadata;
                continue;
            }

            foreach (var dynamicTest in dynamicTests)
            {
                // Convert each dynamic test to test metadata and stream
                await foreach (var metadata in ConvertDynamicTestToMetadataStreaming(dynamicTest, cancellationToken))
                {
                    yield return metadata;
                }
            }
        }
    }

    [RequiresUnreferencedCode("Dynamic test conversion requires expression compilation")]
    private async IAsyncEnumerable<TestMetadata> ConvertDynamicTestToMetadataStreaming(
        AbstractDynamicTest abstractDynamicTest,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var discoveryResult in abstractDynamicTest.GetTests())
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (discoveryResult is DynamicDiscoveryResult { TestMethod: not null } dynamicResult)
            {
                var testMetadata = await CreateMetadataFromDynamicDiscoveryResult(dynamicResult);
                yield return testMetadata;
            }
        }
    }

    [RequiresUnreferencedCode("Dynamic test metadata creation requires expression extraction and reflection")]
    private Task<TestMetadata> CreateMetadataFromDynamicDiscoveryResult(DynamicDiscoveryResult result)
    {
        if (result.TestClassType == null || result.TestMethod == null)
        {
            throw new InvalidOperationException("Dynamic test discovery result must have a test class type and method");
        }

        var methodInfo = ExpressionHelper.ExtractMethodInfo(result.TestMethod);

        var testName = methodInfo.Name;

        return Task.FromResult<TestMetadata>(new DynamicTestMetadata(result)
        {
            TestName = testName,
            TestClassType = result.TestClassType,
            TestMethodName = methodInfo.Name,
            Dependencies = AttributeHelpers.ExtractDependencies(result.Attributes),
            DataSources = [], // Dynamic tests don't use data sources in the same way
            ClassDataSources = [],
            PropertyDataSources = [],
            InstanceFactory = CreateAotDynamicInstanceFactory(result.TestClassType, result.TestClassArguments)!,
            TestInvoker = CreateAotDynamicTestInvoker(result),
            FilePath = result.CreatorFilePath ?? "Unknown",
            LineNumber = result.CreatorLineNumber ?? 0,
            MethodMetadata = ReflectionMetadataBuilder.CreateMethodMetadata(result.TestClassType, methodInfo),
            GenericTypeInfo = null,
            GenericMethodInfo = null,
            GenericMethodTypeArguments = null,
            AttributeFactory = () => GetDynamicTestAttributes(result),
            PropertyInjections = PropertySourceRegistry.DiscoverInjectableProperties(result.TestClassType)
        });
    }

    private static Attribute[] GetDynamicTestAttributes(DynamicDiscoveryResult result)
    {
        if (result.TestClassType == null)
        {
            return result.Attributes.ToArray();
        }

        // Merge explicitly provided attributes with inherited class/assembly attributes
        // Order matches GetAllAttributes: method-level first (explicit), then class, then assembly
        var attributes = new List<Attribute>(result.Attributes);

        attributes.AddRange(result.TestClassType.GetCustomAttributes());
        attributes.AddRange(result.TestClassType.Assembly.GetCustomAttributes());

        return attributes.ToArray();
    }

    [UnconditionalSuppressMessage("AOT", "IL3050:Calling members annotated with \'RequiresDynamicCodeAttribute\' may break functionality when AOT compiling.")]
    [UnconditionalSuppressMessage("Trimming", "IL2055:Either the type on which the MakeGenericType is called can\'t be statically determined, or the type parameters to be used for generic arguments can\'t be statically determined.")]
    private static Func<Type[], object?[], object>? CreateAotDynamicInstanceFactory([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type testClass, object?[]? predefinedClassArgs)
    {
        // Check if we have predefined args to use as defaults
        var hasPredefinedArgs = predefinedClassArgs is { Length: > 0 };

        return (typeArgs, args) =>
        {
            // Use provided args if available, otherwise fall back to predefined args
            var effectiveArgs = args is { Length: > 0 } ? args : predefinedClassArgs ?? [];

            if (testClass.IsGenericTypeDefinition && typeArgs.Length > 0)
            {
                var closedType = testClass.MakeGenericType(typeArgs);
                if (effectiveArgs.Length == 0)
                {
                    return Activator.CreateInstance(closedType)!;
                }

                return Activator.CreateInstance(closedType, effectiveArgs)!;
            }

            if (effectiveArgs.Length == 0)
            {
                return Activator.CreateInstance(testClass)!;
            }

            return Activator.CreateInstance(testClass, effectiveArgs)!;
        };
    }

    [RequiresUnreferencedCode("Dynamic test invocation requires LambdaExpression.Compile")]
    private static Func<object, object?[], Task> CreateAotDynamicTestInvoker(DynamicDiscoveryResult result)
    {
        return async (instance, args) =>
        {
            try
            {
                var methodInfo = ExpressionHelper.ExtractMethodInfo(result.TestMethod);

                var testInstance = instance ?? throw new InvalidOperationException("Test instance is null");

                // Use the provided args from TestMethodArguments instead of the expression's placeholder values
                var invokeResult = methodInfo.Invoke(testInstance, args);

                if (invokeResult is Task task)
                {
                    await task;
                }
                else if (invokeResult is ValueTask valueTask)
                {
                    await valueTask;
                }
            }
            catch (TargetInvocationException tie)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(tie.InnerException ?? tie).Throw();
                throw;
            }
        };
    }

    [RequiresUnreferencedCode("Failed metadata creation accesses Type.Name and assembly info")]
    private static TestMetadata CreateFailedTestMetadataForDynamicSource(IDynamicTestSource source, Exception ex)
    {
        var testName = $"[DYNAMIC SOURCE FAILED] {source.GetType().Name}";

        return new FailedDynamicTestMetadata(ex)
        {
            TestName = testName,
            TestClassType = source.GetType(),
            TestMethodName = "CollectDynamicTests",
            FilePath = "Unknown",
            LineNumber = 0,
            MethodMetadata = CreateDummyMethodMetadata(source.GetType(), "CollectDynamicTests"),
            AttributeFactory = () => [],
            DataSources = [],
            ClassDataSources = [],
            PropertyDataSources = []
        };
    }

    [RequiresUnreferencedCode("Dummy metadata creation accesses type and assembly information")]
    private static MethodMetadata CreateDummyMethodMetadata(Type type, string methodName)
    {
        return new MethodMetadata
        {
            Name = methodName,
            Type = type,
            Class = new ClassMetadata
            {
                Name = TypeNameFormatter.GetNameWithoutGenericArity(type),
                Type = type,
                TypeInfo = new ConcreteType(type),
                Namespace = type.Namespace ?? string.Empty,
                Assembly = new AssemblyMetadata
                {
                    Name = type.Assembly.GetName().Name ?? "Unknown"
                },
                Parameters = [],
                Properties = [],
                Parent = null
            },
            Parameters = [],
            GenericTypeCount = 0,
            ReturnTypeInfo = new ConcreteType(typeof(void)),
            ReturnType = typeof(void),
            TypeInfo = new ConcreteType(type)
        };
    }

    private sealed class FailedDynamicTestMetadata(Exception exception) : TestMetadata
    {
        public override Func<ExecutableTestCreationContext, TestMetadata, CancellationToken, AbstractExecutableTest> CreateExecutableTestFactory
        {
            get => (context, metadata, cancellationToken) => new FailedExecutableTest(exception)
            {
                TestId = context.TestId,
                Metadata = metadata,
                Arguments = context.Arguments,
                ClassArguments = context.ClassArguments,
                Context = context.Context
            };
        }
    }

}
