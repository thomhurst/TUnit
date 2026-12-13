using Microsoft.Testing.Platform.CommandLine;
using Microsoft.Testing.Platform.Extensions;
using Microsoft.Testing.Platform.Extensions.CommandLine;

namespace TUnit.Engine.CommandLineProviders;

internal class ReflectionModeCommandProvider(IExtension extension) : ICommandLineOptionsProvider
{
    public const string ReflectionMode = "reflection";

    public Task<bool> IsEnabledAsync()
    {
        return extension.IsEnabledAsync();
    }

    public string Uid => extension.Uid;

    public string Version => extension.Version;

    public string DisplayName => extension.DisplayName;

    public string Description => extension.Description;

    public IReadOnlyCollection<CommandLineOption> GetCommandLineOptions()
    {
        return
        [
#if NET
            new CommandLineOption("impact", "Experimental. Select tests with the installed TUnit.Cli tool", ArgumentArity.Zero, false),
            new CommandLineOption("base", "Git revision for --impact (default origin/main)", ArgumentArity.ExactlyOne, false),
#endif
            new CommandLineOption(ReflectionMode, "Enable reflection mode for test discovery and execution (defaults to AOT-optimized mode)", ArgumentArity.Zero, false)
        ];
    }

    public Task<ValidationResult> ValidateOptionArgumentsAsync(CommandLineOption commandOption, string[] arguments)
    {
        return ValidationResult.ValidTask;
    }

    public Task<ValidationResult> ValidateCommandLineOptionsAsync(ICommandLineOptions commandLineOptions)
    {
        return ValidationResult.ValidTask;
    }
}