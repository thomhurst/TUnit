using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using TUnit.Core.Interfaces;
using TUnit.TestProject.Attributes;

namespace TUnit.TestProject;

public class MicrosoftDependencyInjectionDataSourceAttribute : DependencyInjectionDataSourceAttribute<IServiceScope>
{
    private static readonly IServiceProvider ServiceProvider = CreateServiceProvider();

    public override IServiceScope CreateScope(DataGeneratorMetadata dataGeneratorMetadata)
    {
        return ServiceProvider.CreateAsyncScope();
    }

    public override object? Create(IServiceScope scope, Type type)
    {
        return scope.ServiceProvider.GetService(type);
    }

    private static IServiceProvider CreateServiceProvider()
    {
        return new ServiceCollection()
            .AddTransient<MEDIClass>()
            .BuildServiceProvider();
    }
}

[EngineTest(ExpectedResult.Pass)]
[MicrosoftDependencyInjectionDataSource]
[UnconditionalSuppressMessage("Usage", "TUnit0042:Global hooks should not be mixed with test classes to avoid confusion. Place them in their own class.")]
public class MEDITest(MEDIClass mediClass)
{
    [Test]
    public async Task Test()
    {
        await Assert.That(mediClass.IsInitialized).IsTrue();
        await Assert.That(mediClass.IsDisposed).IsFalse();
    }

    [After(TestSession)]
    public static async Task CheckDisposed(TestSessionContext testSessionContext)
    {
        var test = testSessionContext.TestClasses
            .FirstOrDefault(x => x.ClassType == typeof(MEDITest))
            ?.Tests
            .FirstOrDefault();

        if (test?.Execution.Result == null)
        {
            // If the test did not run, we cannot check if the class was disposed.
            return;
        }

        var mediClass = test
            .Metadata
            .TestDetails
            .TestClassArguments
            .OfType<MEDIClass>()
            .First();

        if (mediClass == null)
        {
            return;
        }

        await Assert.That(mediClass.IsDisposed).IsTrue();
        await Assert.That(mediClass.DisposeCount).IsEqualTo(1);
    }
}

public class MEDIClass : IAsyncInitializer, IAsyncDisposable
{
    public bool IsInitialized { get; private set; }
    public bool IsDisposed { get; private set; }
    public int DisposeCount { get; private set; }

    public ValueTask InitializeAsync(CancellationToken cancellationToken)
    {
        IsInitialized = true;
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        if (++DisposeCount != 1)
        {
            throw new InvalidOperationException("Scope-owned service disposed more than once");
        }
        IsDisposed = true;
        return default(ValueTask);
    }
}
