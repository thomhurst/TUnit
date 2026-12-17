using System.Diagnostics.CodeAnalysis;
using TUnit.Core;
using TUnit.Core.Services;
using TUnit.Engine.Logging;

namespace TUnit.Engine.Services;

/// <summary>
/// Initializes static properties using both source-generated initializers and reflection-based discovery.
/// This implementation requires reflection and is NOT AOT-compatible.
/// </summary>
[RequiresUnreferencedCode("Uses reflection to discover and initialize static properties")]
internal sealed class ReflectionStaticPropertyInitializer : IStaticPropertyInitializer
{
    private readonly TUnitFrameworkLogger _logger;

    public ReflectionStaticPropertyInitializer(TUnitFrameworkLogger logger)
    {
        _logger = logger;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (Sources.GlobalInitializers.TryDequeue(out var initializer))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await initializer();
            }

            // Static values and their nested fixtures are initialized together by StaticPropertyHandler.
        }
        catch (Exception ex)
        {
            await _logger.LogErrorAsync($"Error during static property initialization: {ex}");
            throw;
        }
    }
}
