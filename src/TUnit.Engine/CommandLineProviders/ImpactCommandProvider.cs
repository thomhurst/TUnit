#if NET
using Microsoft.Testing.Platform.CommandLine;
using Microsoft.Testing.Platform.Extensions;
using Microsoft.Testing.Platform.Extensions.CommandLine;

namespace TUnit.Engine.CommandLineProviders;

internal sealed class ImpactCommandProvider(IExtension extension) : ICommandLineOptionsProvider
{
    public Task<bool> IsEnabledAsync() => extension.IsEnabledAsync();
    public string Uid => extension.Uid;
    public string Version => extension.Version;
    public string DisplayName => extension.DisplayName;
    public string Description => extension.Description;

    public IReadOnlyCollection<CommandLineOption> GetCommandLineOptions() =>
    [
        new CommandLineOption("impact", "Select tests from Git changes with the TUnit.Impact package (experimental)", ArgumentArity.Zero, false),
        new CommandLineOption("base", "Git revision for --impact (default origin/main)", ArgumentArity.ExactlyOne, false),
        new CommandLineOption("impact-semantic", "Analyze C# calls for --impact", ArgumentArity.Zero, false),
        new CommandLineOption("impact-explain", "Show why --impact selected each test", ArgumentArity.Zero, false),
        new CommandLineOption("impact-shadow", "Run all tests and report failures outside the Impact selection", ArgumentArity.Zero, false)
    ];

    public Task<ValidationResult> ValidateOptionArgumentsAsync(CommandLineOption commandOption, string[] arguments)
        => ValidationResult.ValidTask;

    public Task<ValidationResult> ValidateCommandLineOptionsAsync(ICommandLineOptions options)
    {
        if (!options.TryGetOptionArgumentList("impact", out _) &&
            (options.TryGetOptionArgumentList("base", out _) ||
             options.TryGetOptionArgumentList("impact-semantic", out _) ||
             options.TryGetOptionArgumentList("impact-explain", out _) ||
             options.TryGetOptionArgumentList("impact-shadow", out _)))
        {
            return ValidationResult.InvalidTask("Impact options require --impact.");
        }

        if (options.TryGetOptionArgumentList("impact-shadow", out _) &&
            (options.TryGetOptionArgumentList("treenode-filter", out _) || options.TryGetOptionArgumentList("list-tests", out _)))
        {
            return ValidationResult.InvalidTask("--impact-shadow requires an unfiltered test run.");
        }

        return ValidationResult.ValidTask;
    }
}
#endif
