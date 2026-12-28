using ModularPipelines;
using ModularPipelines.Context;
using File = ModularPipelines.FileSystem.FilePath;

namespace TUnit.Pipeline.Modules;

[ModuleCategory(PipelineCategories.Packaging)]
public class GetPackageProjectsModule : Module<List<File>>
{
    protected override async Task<List<File>> ExecuteAsync(IModuleContext context, CancellationToken cancellationToken)
    {
        await Task.CompletedTask;

        return
        [
            Sourcy.DotNet.Projects.TUnit_Assertions,
            Sourcy.DotNet.Projects.TUnit_Assertions_Should,
            Sourcy.DotNet.Projects.TUnit_Assertions_FSharp,
            Sourcy.DotNet.Projects.TUnit_Core,
            Sourcy.DotNet.Projects.TUnit_Engine,
            Sourcy.DotNet.Projects.TUnit,
            Sourcy.DotNet.Projects.TUnit_Playwright,
            Sourcy.DotNet.Projects.TUnit_Templates,
            Sourcy.DotNet.Projects.TUnit_Logging_Microsoft,
            Sourcy.DotNet.Projects.TUnit_AspNetCore,
            Sourcy.DotNet.Projects.TUnit_AspNetCore_Core,
            Sourcy.DotNet.Projects.TUnit_Aspire,
            Sourcy.DotNet.Projects.TUnit_Aspire_Core,
            Sourcy.DotNet.Projects.TUnit_OpenTelemetry,
            Sourcy.DotNet.Projects.TUnit_FsCheck,
            Sourcy.DotNet.Projects.TUnit_Mocks,
            Sourcy.DotNet.Projects.TUnit_Mocks_Assertions,
            Sourcy.DotNet.Projects.TUnit_Mocks_Http,
            Sourcy.DotNet.Projects.TUnit_Mocks_Logging,
            Sourcy.DotNet.Projects.TUnit_Impact,
            Sourcy.DotNet.Projects.TUnit_Impact_Cli,
            Sourcy.DotNet.Projects.TUnit_Reporting_Tool
        ];
    }
}
