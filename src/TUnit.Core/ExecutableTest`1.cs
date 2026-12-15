using System.Diagnostics.CodeAnalysis;
using TUnit.Core.Helpers;
using TUnit.Core.Interfaces;

namespace TUnit.Core;

/// <summary>
/// Strongly typed executable test that stores the per-test delegates from
/// <see cref="TestMetadata{T}"/> as fields instead of capturing them in closures. This avoids the
/// two closure allocations (<c>createInstance</c> and <c>invokeTest</c>) that the generic factory
/// would otherwise allocate per test invocation — on a 1000-test run that is 2000 delegates saved.
/// Inherits directly from <see cref="AbstractExecutableTest"/> so <see cref="ExecutableTest"/>
/// can remain sealed (public API surface).
/// </summary>
/// <typeparam name="T">The test class type.</typeparam>
internal sealed class ExecutableTest<
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicMethods)]
    T> : AbstractExecutableTest where T : class
{
    // Fields that the previous closures captured. ClassArguments and Arguments live on the
    // base AbstractExecutableTest, so only the metadata reference plus the two ExecutableTestCreationContext
    // values that aren't mirrored on the base need to be stored here.
    private readonly TestMetadata<T> _metadata;
    private readonly Func<Task<object>>? _testClassInstanceFactory;
    private readonly Type[] _resolvedClassGenericArguments;

    public ExecutableTest(
        TestMetadata<T> metadata,
        ExecutableTestCreationContext context)
    {
        _metadata = metadata;
        _testClassInstanceFactory = context.TestClassInstanceFactory;
        _resolvedClassGenericArguments = context.ResolvedClassGenericArguments;
    }

    public override Task<object> CreateInstanceAsync(CancellationToken cancellationToken) => CreateInstanceCoreAsync(dispatchConstruction: true, cancellationToken);

    private async Task<object> CreateInstanceCoreAsync(bool dispatchConstruction, CancellationToken cancellationToken)
    {
        if (_testClassInstanceFactory != null)
        {
            // Factories supplied by the builder dispatch only the actual construction,
            // after initializing constructor arguments in their ordinary environment.
            return await _testClassInstanceFactory();
        }

        if (dispatchConstruction && Context.InternalDiscoveredTest?.TestExecutor is ITestInstanceExecutor executor)
        {
            return await Context.CreateTestInstanceAsync(executor, CreateInstanceForExecutorAsync);
        }
        var attributes = _metadata.GetOrCreateAttributes();
        // TestSessionId defaults to string.Empty for allocation reasons — callers in the
        // engine must overwrite it before reaching test-variant generation. This is the
        // primary consumer, so upgrade from Debug.Assert to a release-mode guard: any caller
        // reaching here without assigning a session id indicates an engine bug, and silently
        // propagating an empty string into data-generation code would poison partition keys.
        if (string.IsNullOrEmpty(_metadata.TestSessionId))
        {
            throw new InvalidOperationException(
                $"TestSessionId was not assigned before creating a test instance for {_metadata.TestName}. This is a TUnit engine bug.");
        }
        var instance = await ClassConstructorHelper.TryCreateInstanceWithClassConstructor(
            attributes,
            _metadata.TestClassType,
            _metadata.TestSessionId,
            Context,
            cancellationToken);

        if (instance != null)
        {
            return instance;
        }

        return _metadata.InstanceFactory!(_resolvedClassGenericArguments, ClassArguments);
    }

    private ValueTask<object> CreateInstanceForExecutorAsync(CancellationToken cancellationToken) => new(CreateInstanceCoreAsync(dispatchConstruction: false, cancellationToken));

    public override async Task InvokeTestAsync(object instance, CancellationToken cancellationToken)
    {
        var indexed = _metadata.IndexedInvokeBody;
        if (indexed is not null)
        {
            await indexed((T)instance, _metadata.MethodIndex, Arguments, cancellationToken).ConfigureAwait(false);
            return;
        }

        await _metadata.InvokeTypedTest!((T)instance, Arguments, cancellationToken).ConfigureAwait(false);
    }
}
