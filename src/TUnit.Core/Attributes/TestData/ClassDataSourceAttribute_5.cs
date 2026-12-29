using System.Diagnostics.CodeAnalysis;
using TUnit.Core.Helpers;

namespace TUnit.Core;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class ClassDataSourceAttribute<
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties)] T1,
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties)] T2,
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties)] T3,
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties)] T4,
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties)] T5>
    : DataSourceGeneratorAttribute<T1, T2, T3, T4, T5>, ITraceScopeProvider
    where T1 : new()
    where T2 : new()
    where T3 : new()
    where T4 : new()
    where T5 : new()
{
    public SharedType[] Shared { get; set; } = [SharedType.None, SharedType.None, SharedType.None, SharedType.None, SharedType.None];
    public string[] Keys { get; set; } = [string.Empty, string.Empty, string.Empty, string.Empty, string.Empty];

    /// <summary>
    /// Gets or sets whether TUnit starts to initialize the shared instances before the first test runs.
    /// See <see cref="ClassDataSourceAttribute{T}.Eager"/>. Applies to every instance whose
    /// <see cref="Shared"/> value is not <see cref="SharedType.None"/>.
    /// </summary>
    public bool Eager { get; set; }

    protected override IEnumerable<Func<(T1, T2, T3, T4, T5)>> GenerateDataSources(DataGeneratorMetadata dataGeneratorMetadata)
    {
        yield return () =>
        {
            var testClassType = TestClassTypeHelper.GetTestClassType(dataGeneratorMetadata);
            var item1 = ClassDataSources.Get(dataGeneratorMetadata.TestSessionId)
                .GetItemForIndexAsync<T1>(0, testClassType, Shared, Keys, dataGeneratorMetadata, Eager);
            var item2 = ClassDataSources.Get(dataGeneratorMetadata.TestSessionId)
                .GetItemForIndexAsync<T2>(1, testClassType, Shared, Keys, dataGeneratorMetadata, Eager);
            var item3 = ClassDataSources.Get(dataGeneratorMetadata.TestSessionId)
                .GetItemForIndexAsync<T3>(2, testClassType, Shared, Keys, dataGeneratorMetadata, Eager);
            var item4 = ClassDataSources.Get(dataGeneratorMetadata.TestSessionId)
                .GetItemForIndexAsync<T4>(3, testClassType, Shared, Keys, dataGeneratorMetadata, Eager);
            var item5 = ClassDataSources.Get(dataGeneratorMetadata.TestSessionId)
                .GetItemForIndexAsync<T5>(4, testClassType, Shared, Keys, dataGeneratorMetadata, Eager);

            return (item1.Item1, item2.Item1, item3.Item1, item4.Item1, item5.Item1);
        };
    }

    public IEnumerable<SharedType> GetSharedTypes() => Shared;

    public IEnumerable<string> GetKeys() => Keys;
}
