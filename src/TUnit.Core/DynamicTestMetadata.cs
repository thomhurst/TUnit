using System.Diagnostics.CodeAnalysis;
using TUnit.Core.Interfaces;

namespace TUnit.Core;

/// <summary>
/// Unified metadata class for dynamic tests.
/// Used by both AOT/source-generated mode and reflection mode for tests created via
/// DynamicTestBuilderAttribute or runtime test variant creation.
/// </summary>
public sealed class DynamicTestMetadata : TestMetadata, IDynamicTestMetadata
{
    private readonly DynamicDiscoveryResult _dynamicResult;

    public DynamicTestMetadata(DynamicDiscoveryResult dynamicResult)
    {
        _dynamicResult = dynamicResult;
    }

    public int DynamicTestIndex => _dynamicResult.DynamicTestIndex;

    public string? DisplayName => _dynamicResult.DisplayName;

    /// <summary>
    /// Parent test ID for test variants created at runtime.
    /// </summary>
    public string? ParentTestId => _dynamicResult.ParentTestId;

    /// <summary>
    /// Relationship to parent test for test variants.
    /// </summary>
    public Enums.TestRelationship? Relationship => _dynamicResult.Relationship;

    /// <summary>
    /// Custom properties for test variants.
    /// </summary>
    public IReadOnlyDictionary<string, object?>? Properties => _dynamicResult.Properties;

    [field: AllowNull, MaybeNull]
    public override Func<ExecutableTestCreationContext, TestMetadata, AbstractExecutableTest> CreateExecutableTestFactory
    {
        get => field ??= CreateExecutableTest;
    }

    private AbstractExecutableTest CreateExecutableTest(ExecutableTestCreationContext context, TestMetadata metadata)
    {
        var modifiedContext = new ExecutableTestCreationContext
        {
            TestId = context.TestId,
            DisplayName = _dynamicResult.DisplayName ?? context.DisplayName,
            Arguments = _dynamicResult.TestMethodArguments ?? context.Arguments,
            ClassArguments = _dynamicResult.TestClassArguments ?? context.ClassArguments,
            Context = context.Context,
            TestClassInstanceFactory = context.TestClassInstanceFactory
        };

        // Apply runtime test variant properties
        if (_dynamicResult.ParentTestId != null)
        {
            modifiedContext.Context.ParentTestId = _dynamicResult.ParentTestId;
        }

        if (_dynamicResult.Relationship.HasValue)
        {
            modifiedContext.Context.Relationship = _dynamicResult.Relationship.Value;
        }

        if (_dynamicResult.Properties != null)
        {
            foreach (var kvp in _dynamicResult.Properties)
            {
                modifiedContext.Context.StateBag.Items[kvp.Key] = kvp.Value;
            }
        }

        // Create instance factory
        var createInstance = async (TestContext testContext) =>
        {
            if (testContext.InternalDiscoveredTest?.TestExecutor is ITestInstanceExecutor executor)
            {
                return await CreateWithExecutor(executor, testContext);
            }

            // If we have a factory from discovery, use it
            if (modifiedContext.TestClassInstanceFactory != null)
            {
                return await modifiedContext.TestClassInstanceFactory();
            }

            // Check if there's a ClassConstructor to use
            if (testContext.ClassConstructor != null)
            {
                var testBuilderContext = TestBuilderContext.FromTestContext(testContext, null);
                var classConstructorMetadata = new ClassConstructorMetadata
                {
                    TestSessionId = metadata.TestSessionId,
                    TestBuilderContext = testBuilderContext
                };

                return await testContext.ClassConstructor.Create(metadata.TestClassType, classConstructorMetadata);
            }

            // Fall back to default instance factory
            var instance = metadata.InstanceFactory(Type.EmptyTypes, modifiedContext.ClassArguments);

            // Handle property injections
            foreach (var propertyInjection in metadata.PropertyInjections)
            {
                var value = propertyInjection.ValueFactory();
                propertyInjection.Setter(instance, value);
            }

            return instance;
        };

        // Dynamic tests bypass the normal builder's constructor-argument initialization and use
        // its simple factory. Keep dispatch here, where the correct test context is explicit.
        async Task<object> CreateWithExecutor(ITestInstanceExecutor executor, TestContext testContext)
        {
            if (modifiedContext.TestClassInstanceFactory is { } factory)
            {
                return await testContext.CreateTestInstanceAsync(executor, () => new(factory()));
            }

            if (testContext.ClassConstructor is { } constructor)
            {
                var classConstructorMetadata = new ClassConstructorMetadata
                {
                    TestSessionId = metadata.TestSessionId,
                    TestBuilderContext = TestBuilderContext.FromTestContext(testContext, null)
                };
                return await testContext.CreateTestInstanceAsync(executor,
                    () => new(constructor.Create(metadata.TestClassType, classConstructorMetadata)));
            }

            var instance = await testContext.CreateTestInstanceAsync(executor,
                () => new ValueTask<object>(metadata.InstanceFactory(Type.EmptyTypes, modifiedContext.ClassArguments)));

            // Keep the original value-factory/setter ordering. Only each setter is dispatched;
            // resolving a later property's value must still observe the preceding assignment.
            foreach (var property in metadata.PropertyInjections)
            {
                var value = property.ValueFactory();
                await executor.SetTestInstanceProperties(testContext, () =>
                {
                    property.Setter(instance, value);
                    return default;
                }, testContext.SessionCancellationToken);
            }
            return instance;
        }

        var invokeTest = metadata.TestInvoker ?? throw new InvalidOperationException("Test invoker is null");

        return new ExecutableTest(createInstance,
            async (instance, args, ctx, ct) =>
            {
                await invokeTest(instance, args);
            })
        {
            TestId = modifiedContext.TestId,
            Metadata = metadata,
            Arguments = modifiedContext.Arguments,
            ClassArguments = modifiedContext.ClassArguments,
            Context = modifiedContext.Context
        };
    }
}
