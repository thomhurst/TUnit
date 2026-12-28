namespace TUnit.Core.Interfaces;

/// <summary>
/// Async version of IDataSource for data sources that need asynchronous operations
/// </summary>
[Obsolete("Implement TUnit.Core.IDataSourceAttribute for custom data sources. This type will be removed in TUnit v2.")]
public interface IAsyncDataSource
{
    /// <summary>
    /// Returns factory functions that produce test data when invoked asynchronously.
    /// Each factory produces a single test case's arguments when called.
    /// </summary>
    /// <param name="context">Context providing information about where the data is being used</param>
    /// <param name="cancellationToken">Cancellation token for the async operation</param>
    /// <returns>Async enumerable of factory functions that produce test data sets</returns>
    IAsyncEnumerable<Func<object?[]>> GenerateDataFactoriesAsync(DataSourceContext context, CancellationToken cancellationToken = default);
}

/// <summary>
/// Marker interface for async data sources that are compatible with AOT compilation.
/// </summary>
[Obsolete("Implement TUnit.Core.IDataSourceAttribute for custom data sources. This type will be removed in TUnit v2.")]
public interface IAotCompatibleAsyncDataSource : IAsyncDataSource
{
    // Marker interface - no additional members
}
