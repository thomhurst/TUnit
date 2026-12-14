using Microsoft.Testing.Platform.Builder;
using Microsoft.Testing.Platform.Services;

namespace TUnit.Impact;

public static class TestingPlatformBuilderHook
{
    public static void AddExtensions(ITestApplicationBuilder builder, string[] args)
    {
        builder.CommandLine.AddProvider(() => new ImpactCommandProvider());
#pragma warning disable TPEXP // MTP tool registration is experimental.
        if (builder is IArtifactPostProcessingApplicationBuilder tools)
        {
            builder.CommandLine.AddProvider(() => new ImpactTool());
            tools.Tools.AddTool(services => new ImpactTool(services.GetCommandLineOptions()));
        }
#pragma warning restore TPEXP
    }
}
