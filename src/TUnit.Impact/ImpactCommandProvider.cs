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
        new CommandLineOption("impact-export", "Write a selection plan with --impact --list-tests", ArgumentArity.ExactlyOne, false),
        new CommandLineOption("impact-plan", "Replay an exported selection without repository analysis", ArgumentArity.ExactlyOne, false),
        new CommandLineOption("impact-shadow", "Run all matching tests and report failures outside the Impact selection", ArgumentArity.Zero, false)
    ];

    public Task<ValidationResult> ValidateOptionArgumentsAsync(CommandLineOption commandOption, string[] arguments)
        => ValidationResult.ValidTask;

    public Task<ValidationResult> ValidateCommandLineOptionsAsync(ICommandLineOptions options)
    {
        var analyze = options.TryGetOptionArgumentList("impact", out _);
        var replay = options.TryGetOptionArgumentList("impact-plan", out _);
        var shadow = options.TryGetOptionArgumentList("impact-shadow", out _);
        var list = options.TryGetOptionArgumentList("list-tests", out _);
        if (replay && analyze)
        {
            return ValidationResult.InvalidTask("Use either --impact or --impact-plan.");
        }

        if (options.TryGetOptionArgumentList("impact-export", out _) &&
            (!analyze || !list || options.TryGetOptionArgumentList("treenode-filter", out _)))
        {
            return ValidationResult.InvalidTask("--impact-export requires an unfiltered --impact --list-tests.");
        }

        if (!analyze && (options.TryGetOptionArgumentList("base", out _) ||
                         options.TryGetOptionArgumentList("impact-semantic", out _) ||
                         options.TryGetOptionArgumentList("impact-explain", out _) ||
                         (shadow && !replay)))
        {
            return ValidationResult.InvalidTask("Impact analysis options require --impact.");
        }

        if (shadow && list)
        {
            return ValidationResult.InvalidTask("--impact-shadow requires a test run.");
        }

        return ValidationResult.ValidTask;
    }
}
