using Microsoft.Testing.Platform.CommandLine;
using Microsoft.Testing.Platform.Extensions;
using Microsoft.Testing.Platform.Extensions.CommandLine;

namespace TUnit.Engine.CommandLineProviders;

internal class ShardCommandProvider(IExtension extension) : ICommandLineOptionsProvider
{
    public const string Shard = "shard";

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
            new CommandLineOption(Shard, "Experimental. Run shard i/n of the filtered tests (1 <= i <= n)", ArgumentArity.ExactlyOne, false)
        ];
    }

    public Task<ValidationResult> ValidateOptionArgumentsAsync(CommandLineOption commandOption, string[] arguments)
    {
        if (commandOption.Name == Shard && TestShard.Parse(arguments) is null)
        {
            return ValidationResult.InvalidTask("--shard requires i/n with positive integers 1 <= i <= n (for example, 2/4).");
        }
        return ValidationResult.ValidTask;
    }

    public Task<ValidationResult> ValidateCommandLineOptionsAsync(ICommandLineOptions commandLineOptions)
    {
        if (commandLineOptions.TryGetOptionArgumentList("impact-shadow", out _) &&
            TestShard.FromOptions(commandLineOptions) is { Count: > 1 })
        {
            return ValidationResult.InvalidTask("--impact-shadow requires an unfiltered test run. Omit --shard or use --shard 1/1.");
        }

        return ValidationResult.ValidTask;
    }
}