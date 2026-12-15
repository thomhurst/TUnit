#if NET9_0_OR_GREATER

using Microsoft.Extensions.DependencyInjection;
using TUnit.Core.Interfaces;
using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._2075;

public class ServiceProviderFactory : IAsyncInitializer
{
    public ServiceProvider ServiceProvider { get; } = new ServiceCollection()
        .AddSingleton<IFirebaseClient, FirebaseClient>()
        .AddSingleton<DbContext>()
        .BuildServiceProvider();

    public ValueTask InitializeAsync(CancellationToken cancellationToken)
    {
        return ValueTask.CompletedTask;
    }
}

public class FromServiceProviderFactoryAttribute : UntypedDataSourceGeneratorAttribute, IAccessesInstanceData
{
    public Task InitializeAsync()
    {
        return Task.CompletedTask;
    }

    protected override IEnumerable<Func<object?[]?>> GenerateDataSources(DataGeneratorMetadata dataGeneratorMetadata)
    {
        if (dataGeneratorMetadata.ClassInstanceArguments is null)
        {
            throw new Exception("ClassInstanceArguments is null");
        }

        if (dataGeneratorMetadata.ClassInstanceArguments.OfType<ServiceProviderFactory>().FirstOrDefault() is not
            { } webApplicationFactory)
        {
            throw new Exception("WebApplicationFactory is not part of the class constructor arguments");
        }

        var serviceProvider = webApplicationFactory.ServiceProvider;

        yield return () =>
        {
            return dataGeneratorMetadata.MembersToGenerate.Select(x =>
            {
                var type = x switch
                {
                    PropertyMetadata prop => prop.Type,
                    ParameterMetadata param => param.Type,
                    ClassMetadata cls => cls.Type,
                    MethodMetadata method => method.Type,
                    _ => throw new InvalidOperationException($"Unknown member type: {x.GetType()}")
                };
                return ActivatorUtilities.GetServiceOrCreateInstance(serviceProvider, type);
            }).ToArray();
        };
    }
}

[EngineTest(ExpectedResult.Pass)]
[ClassDataSource<ServiceProviderFactory>(Shared = SharedType.PerTestSession)]
public class MyTests(ServiceProviderFactory factory)
{
    [FromServiceProviderFactory]
    public required DbContext DbContext { get; init; }

    [FromServiceProviderFactory]
    public required IFirebaseClient FirebaseClient { get; init; }

    [Test]
    public async Task Test()
    {
        await Assert.That(DbContext).IsSameReferenceAs(factory.ServiceProvider.GetRequiredService<DbContext>());
        await Assert.That(FirebaseClient).IsSameReferenceAs(factory.ServiceProvider.GetRequiredService<IFirebaseClient>());
    }
}

public class DbContext;

public interface IFirebaseClient;

public class FirebaseClient : IFirebaseClient;

#endif
