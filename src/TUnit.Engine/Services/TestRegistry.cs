using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using TUnit.Core;
using TUnit.Core.Interfaces;
using TUnit.Core.Tracking;
using TUnit.Engine.Building;
using TUnit.Engine.Helpers;
using TUnit.Engine.Interfaces;
using TUnit.Engine.Logging;
using TUnit.Engine.Services.TestExecution;

namespace TUnit.Engine.Services;

/// <summary>
/// Service for registering and managing dynamically added tests during runtime execution.
/// </summary>
internal sealed class TestRegistry : ITestRegistry
{
    private readonly ConcurrentQueue<PendingDynamicTest> _pendingTests = new();
    private readonly TestBuilderPipeline? _testBuilderPipeline;
    private readonly ITestCoordinator _testCoordinator;
    private readonly IDynamicTestQueue _dynamicTestQueue;
    private readonly TestFilterService _testFilterService;
    private readonly ObjectTracker _objectTracker;
    private readonly TUnitFrameworkLogger _logger;
    private readonly CancellationToken _sessionCancellationToken;
    private readonly string? _sessionId;

    public TestRegistry(TestBuilderPipeline testBuilderPipeline,
        ITestCoordinator testCoordinator,
        IDynamicTestQueue dynamicTestQueue,
        TestFilterService testFilterService,
        ObjectTracker objectTracker,
        TUnitFrameworkLogger logger,
        string sessionId,
        CancellationToken sessionCancellationToken)
    {
        _testBuilderPipeline = testBuilderPipeline;
        _testCoordinator = testCoordinator;
        _dynamicTestQueue = dynamicTestQueue;
        _testFilterService = testFilterService;
        _objectTracker = objectTracker;
        _logger = logger;
        _sessionId = sessionId;
        _sessionCancellationToken = sessionCancellationToken;
    }

    [RequiresUnreferencedCode("Adding dynamic tests requires reflection which is not supported in native AOT scenarios.")]
    public async Task AddDynamicTest<[DynamicallyAccessedMembers(
        DynamicallyAccessedMemberTypes.PublicConstructors
        | DynamicallyAccessedMemberTypes.NonPublicConstructors
        | DynamicallyAccessedMemberTypes.PublicProperties
        | DynamicallyAccessedMemberTypes.PublicMethods
        | DynamicallyAccessedMemberTypes.NonPublicMethods
        | DynamicallyAccessedMemberTypes.PublicFields
        | DynamicallyAccessedMemberTypes.NonPublicFields)] T>(TestContext context, DynamicTest<T> dynamicTest) where T : class
    {
        if (context.IsFixtureInitializationCancelled) context.Execution.CancellationToken.ThrowIfCancellationRequested();

        // Create a dynamic test discovery result
        var discoveryResult = new DynamicDiscoveryResult
        {
            TestClassType = typeof(T),
            TestClassArguments = dynamicTest.TestClassArguments,
            TestMethodArguments = dynamicTest.TestMethodArguments,
            TestMethod = dynamicTest.TestMethod,
            Attributes = dynamicTest.Attributes,
            CreatorFilePath = dynamicTest.CreatorFilePath,
            CreatorLineNumber = dynamicTest.CreatorLineNumber
        };

        // Queue the test for processing
        _pendingTests.Enqueue(new PendingDynamicTest
        {
            DiscoveryResult = discoveryResult,
            SourceContext = context,
            TestClassType = typeof(T)
        });

        // Process pending tests immediately
        await ProcessPendingDynamicTests();
    }

    [RequiresUnreferencedCode("Processing dynamic tests requires reflection which is not supported in native AOT scenarios.")]
    private async Task ProcessPendingDynamicTests()
    {
        var testsToProcess = new List<PendingDynamicTest>();

        while (_pendingTests.TryDequeue(out var pendingTest))
        {
            testsToProcess.Add(pendingTest);
        }

        if (testsToProcess.Count == 0 || _sessionId == null)
        {
            return;
        }

        // Create metadata for each dynamic test
        var testMetadataList = new List<TestMetadata>();

        foreach (var pendingTest in testsToProcess)
        {
            var result = pendingTest.DiscoveryResult;
            var metadata = CreateMetadataFromDynamicDiscoveryResult(result, pendingTest.SourceContext);
            testMetadataList.Add(metadata);
        }

        // These are dynamic tests registered after discovery, so not in execution mode with a filter
        var buildingContext = new Building.TestBuildingContext(IsForExecution: false, Filter: null);

        // Other tests are running, so hold the shared instances these tests fetch until
        // registration has counted them (#7263).
        IEnumerable<AbstractExecutableTest> builtTests;
        await using (var holds = _objectTracker.BeginRegistrationScope())
        {
            builtTests = await _testBuilderPipeline!.BuildTestsFromMetadataAsync(testMetadataList, buildingContext);

            // Dynamic tests bypass the discovery pipeline's post-filter registration, so register them
            // here (event receivers + argument registration/reference counting) before they execute.
            await _testFilterService.RegisterTestsAsync(builtTests, isForExecution: true);
        }

        await EnqueueRegisteredTestsAsync(builtTests as IReadOnlyList<AbstractExecutableTest> ?? builtTests.ToArray()).ConfigureAwait(false);
    }

    [RequiresUnreferencedCode("Creating test variants requires reflection which is not supported in native AOT scenarios.")]
    [UnconditionalSuppressMessage("Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access",
        Justification = "Dynamic test variants require reflection")]
    [UnconditionalSuppressMessage("Trimming",
        "IL2067:Target parameter argument does not satisfy 'DynamicallyAccessedMembersAttribute' in call",
        Justification = "Dynamic test variants require reflection")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling",
        Justification = "Dynamic test variants require runtime compilation")]
    public async Task<TestVariantInfo> CreateTestVariant(
        TestContext currentContext,
        object?[]? methodArguments,
        object?[]? classArguments,
        IReadOnlyDictionary<string, object?>? properties,
        TUnit.Core.Enums.TestRelationship relationship,
        string? displayName)
    {
        var testDetails = currentContext.Metadata.TestDetails;
        var testClassType = testDetails.ClassType;
        var variantMethodArguments = methodArguments ?? testDetails.TestMethodArguments;
        var variantClassArguments = classArguments ?? testDetails.TestClassArguments;

        var methodMetadata = testDetails.MethodMetadata;

        // Validate argument count matches method parameter count
        if (variantMethodArguments.Length != methodMetadata.Parameters.Length)
        {
            throw new ArgumentException(
                $"Method '{methodMetadata.Name}' expects {methodMetadata.Parameters.Length} argument(s) but {variantMethodArguments.Length} were provided.",
                nameof(methodArguments));
        }

        var parameterTypes = Array.ConvertAll(methodMetadata.Parameters, p => p.Type);

        var methodInfo = methodMetadata.Type.GetMethod(
            methodMetadata.Name,
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static,
            null,
            parameterTypes,
            null);

        if (methodInfo == null)
        {
            throw new InvalidOperationException($"Cannot create test variant: method '{methodMetadata.Name}' not found");
        }

        var genericAddDynamicTestMethod = typeof(TestRegistry)
            .GetMethod(nameof(CreateTestVariantInternal), BindingFlags.NonPublic | BindingFlags.Instance)
            ?.MakeGenericMethod(testClassType);

        if (genericAddDynamicTestMethod == null)
        {
            throw new InvalidOperationException("Failed to resolve CreateTestVariantInternal method");
        }

        return await ((Task<TestVariantInfo>)genericAddDynamicTestMethod.Invoke(this,
            [currentContext, methodInfo, variantMethodArguments, variantClassArguments, properties, relationship, displayName])!);
    }

    [RequiresUnreferencedCode("Creating test variants requires reflection which is not supported in native AOT scenarios.")]
    [RequiresDynamicCode("Creating test variants builds Expression trees and may instantiate generic helpers at runtime which is not supported in native AOT scenarios.")]
    private async Task<TestVariantInfo> CreateTestVariantInternal<[DynamicallyAccessedMembers(
        DynamicallyAccessedMemberTypes.PublicConstructors
        | DynamicallyAccessedMemberTypes.NonPublicConstructors
        | DynamicallyAccessedMemberTypes.PublicProperties
        | DynamicallyAccessedMemberTypes.PublicMethods
        | DynamicallyAccessedMemberTypes.NonPublicMethods
        | DynamicallyAccessedMemberTypes.PublicFields
        | DynamicallyAccessedMemberTypes.NonPublicFields)] T>(
        TestContext currentContext,
        MethodInfo methodInfo,
        object?[] variantMethodArguments,
        object?[] classArguments,
        IReadOnlyDictionary<string, object?>? properties,
        TUnit.Core.Enums.TestRelationship relationship,
        string? displayName) where T : class
    {
        var parameter = Expression.Parameter(typeof(T), "instance");
        var methodParameters = methodInfo.GetParameters();
        var argumentExpressions = new Expression[methodParameters.Length];

        for (int i = 0; i < methodParameters.Length; i++)
        {
            argumentExpressions[i] = Expression.Constant(variantMethodArguments[i], methodParameters[i].ParameterType);
        }

        var methodCall = Expression.Call(parameter, methodInfo, argumentExpressions);

        Expression body;
        if (methodInfo.ReturnType == typeof(Task))
        {
            body = methodCall;
        }
        else if (methodInfo.ReturnType == typeof(void))
        {
            body = Expression.Block(methodCall, Expression.Constant(Task.CompletedTask));
        }
        else if (methodInfo.ReturnType.IsGenericType &&
                 methodInfo.ReturnType.GetGenericTypeDefinition() == typeof(Task<>))
        {
            body = Expression.Convert(methodCall, typeof(Task));
        }
        else if (methodInfo.ReturnType == typeof(ValueTask))
        {
            // Bridge through ValueTaskBridge so synchronously-completed ValueTasks avoid the
            // Task allocation that .AsTask() would force.
            body = Expression.Call(ValueTaskBridge.ToTaskNonGenericMethod, methodCall);
        }
        else if (methodInfo.ReturnType.IsGenericType &&
                 methodInfo.ReturnType.GetGenericTypeDefinition() == typeof(ValueTask<>))
        {
            // ValueTask<T> → Task via the generic helper. Helper returns Task.FromResult for sync
            // completion (runtime caches common results) instead of allocating a new Task.
            var toTaskGeneric = ValueTaskBridge.ToTaskGenericMethodDefinition
                .MakeGenericMethod(methodInfo.ReturnType.GenericTypeArguments[0]);
            body = Expression.Convert(Expression.Call(toTaskGeneric, methodCall), typeof(Task));
        }
        else
        {
            body = Expression.Block(methodCall, Expression.Constant(Task.CompletedTask));
        }

        var lambda = Expression.Lambda<Func<T, Task>>(body, parameter);
        var attributes = new List<Attribute>(currentContext.Metadata.TestDetails.GetAllAttributes());

        var discoveryResult = new DynamicDiscoveryResult
        {
            TestClassType = typeof(T),
            TestClassArguments = classArguments,
            TestMethodArguments = variantMethodArguments,
            TestMethod = lambda,
            Attributes = attributes,
            CreatorFilePath = currentContext.Metadata.TestDetails.TestFilePath,
            CreatorLineNumber = currentContext.Metadata.TestDetails.TestLineNumber,
            ParentTestId = currentContext.Metadata.TestDetails.TestId,
            Relationship = relationship,
            Properties = properties,
            DisplayName = displayName
        };

        // Process the variant inline (bypassing _pendingTests queue and ProcessPendingDynamicTests)
        // so we can capture the built test and return TestVariantInfo to the caller.
        // AddDynamicTest uses the queue-based path instead. If batching/ordering logic is added
        // to ProcessPendingDynamicTests, consider whether it should also apply here.
        if (_sessionId == null || _testBuilderPipeline == null)
        {
            throw new InvalidOperationException("Cannot create test variant: TestRegistry is not fully initialized");
        }

        var metadata = CreateMetadataFromDynamicDiscoveryResult(discoveryResult, currentContext);

        // Use IsForExecution: false to bypass filtering — this variant was explicitly requested
        // by the test and should always be registered, regardless of any active test filter.
        var buildingContext = new Building.TestBuildingContext(IsForExecution: false, Filter: null);

        // Other tests are running, so hold the shared instances the variant fetches until
        // registration has counted them (#7263).
        AbstractExecutableTest builtTest;
        await using (var holds = _objectTracker.BeginRegistrationScope())
        {
            var builtTests = await _testBuilderPipeline.BuildTestsFromMetadataAsync([metadata], buildingContext);

            builtTest = builtTests.FirstOrDefault()
                ?? throw new InvalidOperationException("Failed to build test variant");

            // Variants bypass the discovery pipeline's post-filter registration, so register here
            // (event receivers + argument registration/reference counting) before execution.
            await _testFilterService.RegisterTestsAsync([builtTest], isForExecution: true);
        }

        await EnqueueRegisteredTestsAsync([builtTest]).ConfigureAwait(false);

        return new TestVariantInfo(builtTest.TestId, builtTest.Context.GetDisplayName());
    }

    private async ValueTask EnqueueRegisteredTestsAsync(IReadOnlyList<AbstractExecutableTest> tests)
    {
        var index = 0;
        try
        {
            for (; index < tests.Count; index++)
            {
                _dynamicTestQueue.Enqueue(tests[index]);
            }
        }
        catch
        {
            // The scheduler owns only the prefix accepted before the queue closed.
            for (; index < tests.Count; index++)
            {
                try
                {
                    await TestOnDisposeRaiser.CleanupUnstartedTestAsync(tests[index], _objectTracker, _logger).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    await _logger.LogErrorAsync($"Error releasing unqueued dynamic test {tests[index].TestId}: {ex}").ConfigureAwait(false);
                }
            }
            throw;
        }
    }

    [RequiresUnreferencedCode("Dynamic test metadata creation requires reflection which is not supported in native AOT scenarios.")]
    private TestMetadata CreateMetadataFromDynamicDiscoveryResult(DynamicDiscoveryResult result, TestContext addedBy)
    {
        if (result.TestClassType == null || result.TestMethod == null)
        {
            throw new InvalidOperationException("Dynamic test discovery result must have a test class type and method");
        }

        var methodInfo = ExpressionHelper.ExtractMethodInfo(result.TestMethod);

        return new DynamicTestMetadata(result)
        {
            AddedBy = addedBy.InternalExecutableTest,
            TestName = methodInfo.Name,
            TestClassType = result.TestClassType,
            TestMethodName = methodInfo.Name,
            Dependencies = AttributeHelpers.ExtractDependencies(result.Attributes),
            DataSources = [],
            ClassDataSources = [],
            PropertyDataSources = [],
            InstanceFactory = CreateRuntimeInstanceFactory(result.TestClassType, result.TestClassArguments)!,
            TestInvoker = CreateRuntimeTestInvoker(result),
            FilePath = result.CreatorFilePath ?? "Unknown",
            LineNumber = result.CreatorLineNumber ?? 0,
            MethodMetadata = ReflectionMetadataBuilder.CreateMethodMetadata(result.TestClassType, methodInfo),
            GenericTypeInfo = null,
            GenericMethodInfo = null,
            GenericMethodTypeArguments = null,
            AttributeFactory = () => result.Attributes.ToArray(),
            PropertyInjections = PropertySourceRegistry.DiscoverInjectableProperties(result.TestClassType)
        };
    }

    [RequiresUnreferencedCode("Dynamic test instance creation requires Activator.CreateInstance which is not supported in native AOT scenarios.")]
    [UnconditionalSuppressMessage("Trimming",
        "IL2067:Target parameter argument does not satisfy 'DynamicallyAccessedMembersAttribute' in call",
        Justification = "Dynamic tests require reflection")]
    private static Func<Type[], object?[], object>? CreateRuntimeInstanceFactory(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
        Type testClass,
        object?[]? predefinedClassArgs)
    {
        var classArgs = predefinedClassArgs ?? [];

        return (typeArgs, args) =>
        {
            if (classArgs.Length == 0)
            {
                return Activator.CreateInstance(testClass)!;
            }
            return Activator.CreateInstance(testClass, classArgs)!;
        };
    }

    [RequiresUnreferencedCode("Dynamic test invocation requires LambdaExpression.Compile() which is not supported in native AOT scenarios.")]
    private static Func<object, object?[], Task> CreateRuntimeTestInvoker(DynamicDiscoveryResult result)
    {
        if (result.TestMethod == null)
        {
            throw new InvalidOperationException("Dynamic test method expression is null");
        }

        var lambdaExpression = result.TestMethod as LambdaExpression
            ?? throw new InvalidOperationException("Dynamic test method must be a lambda expression");

        var invoker = CompileRuntimeTestInvoker(lambdaExpression);

        return async (instance, args) =>
        {
            var testInstance = instance ?? throw new InvalidOperationException("Test instance is null");
            var invokeResult = invoker(testInstance);

            if (invokeResult is Task task)
            {
                await task.ConfigureAwait(false);
            }
            else if (invokeResult is ValueTask valueTask)
            {
                await valueTask.ConfigureAwait(false);
            }
        };
    }

    // DynamicTest<T>.TestMethod is an Expression<Action<T>>, so compiling it as-is would discard the
    // value of its body, such as the Task of an async test method (#7249). Re-type the body as the
    // lambda's return value and box it, so the invoker can await it.
    [RequiresUnreferencedCode("Dynamic test invocation requires LambdaExpression.Compile() which is not supported in native AOT scenarios.")]
    // Native AOT keeps no reflection metadata for ValueTask<T>.AsTask unless something asks for it, so
    // the GetMethod lookup below returns null there. This keeps it for every ValueTask<T> instantiation.
    [DynamicDependency(nameof(ValueTask<object>.AsTask), typeof(ValueTask<>))]
    private static Func<object, object?> CompileRuntimeTestInvoker(LambdaExpression lambdaExpression)
    {
        if (lambdaExpression.Parameters.Count != 1)
        {
            throw new InvalidOperationException("Dynamic test method must be a lambda expression with a single test class parameter");
        }

        var testClassParameter = lambdaExpression.Parameters[0];
        var instanceParameter = Expression.Parameter(typeof(object), "instance");
        var typedInstance = Expression.Variable(testClassParameter.Type, "testClass");
        var testBody = new ParameterReplacer(testClassParameter, typedInstance).Visit(lambdaExpression.Body);

        if (testBody.Type.IsGenericType && testBody.Type.GetGenericTypeDefinition() == typeof(ValueTask<>))
        {
            // A boxed ValueTask<T> matches neither Task nor ValueTask in the invoker, so convert it
            // to its Task<T>. AsTask is a member of the closed type the test method already returns,
            // so this needs no runtime generic instantiation.
            testBody = Expression.Call(testBody, testBody.Type.GetMethod(nameof(ValueTask<object>.AsTask), Type.EmptyTypes)!);
        }

        Expression result = testBody.Type == typeof(void)
            ? Expression.Block(testBody, Expression.Constant(null, typeof(object)))
            : Expression.Convert(testBody, typeof(object));

        var body = Expression.Block(
            typeof(object),
            [typedInstance],
            Expression.Assign(typedInstance, Expression.Convert(instanceParameter, testClassParameter.Type)),
            result);

        return Expression.Lambda<Func<object, object?>>(body, instanceParameter).Compile();
    }

    private sealed class ParameterReplacer(ParameterExpression parameter, Expression replacement) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
            => node == parameter ? replacement : base.VisitParameter(node);
    }

    private sealed class PendingDynamicTest
    {
        public required DynamicDiscoveryResult DiscoveryResult { get; init; }
        public required TestContext SourceContext { get; init; }
        public required Type TestClassType { get; init; }
    }

}
