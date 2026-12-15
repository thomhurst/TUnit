using Microsoft.Testing.Platform.Builder;
using Microsoft.Testing.Platform.Services;

namespace TUnit.Impact;

public static class TestingPlatformBuilderHook
{
    public static void AddExtensions(ITestApplicationBuilder builder, string[] args)
    {
        // Native AOT can compile a previously built managed host with this call already present.
        if (AppContext.TryGetSwitch("TUnit.Impact.DisableRegistration", out var disabled) && disabled)
        {
            return;
        }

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
