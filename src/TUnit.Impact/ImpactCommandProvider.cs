using Microsoft.Testing.Platform.CommandLine;
using Microsoft.Testing.Platform.Extensions;
using Microsoft.Testing.Platform.Extensions.CommandLine;

namespace TUnit.Impact;

internal sealed class ImpactCommandProvider : ICommandLineOptionsProvider
{
    public Task<bool> IsEnabledAsync() => Task.FromResult(true);
    public string Uid => "TUnit.Impact";
    public string Version => typeof(ImpactCommandProvider).Assembly.GetName().Version?.ToString() ?? "1.0.0";
    public string DisplayName => "TUnit Impact";
    public string Description => "Select TUnit tests from Git changes";

    public IReadOnlyCollection<CommandLineOption> GetCommandLineOptions() =>
    [
        new CommandLineOption("impact", "Select tests from Git changes (experimental)", ArgumentArity.Zero, false),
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
