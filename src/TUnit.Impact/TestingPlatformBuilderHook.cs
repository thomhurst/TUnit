using Microsoft.Testing.Platform.Builder;

namespace TUnit.Impact;

public static class TestingPlatformBuilderHook
{
    public static void AddExtensions(ITestApplicationBuilder builder, string[] args)
        => builder.CommandLine.AddProvider(() => new ImpactCommandProvider());
}
