using Microsoft.Testing.Platform.CommandLine;
using Microsoft.Testing.Platform.Extensions;
using Microsoft.Testing.Platform.Extensions.CommandLine;

namespace TUnit.Engine.CommandLineProviders;

internal class AdaptiveParallelismCommandProvider(IExtension extension) : ICommandLineOptionsProvider
{
    public const string AdaptiveParallelism = "adaptive-parallelism";
    public const string ConstraintReport = "parallel-constraint-report";
    public const string AuditConstraints = "audit-parallel-constraints";
    public const string AdaptiveProfile = "adaptive-profile";
    public const string AdaptiveMinParallelTests = "adaptive-min-parallel-tests";
    public const string AdaptiveMaxParallelTests = "adaptive-max-parallel-tests";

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
            new CommandLineOption(ConstraintReport, "Experimental. Report contention for each parallel constraint in this run", ArgumentArity.Zero, false),
            new CommandLineOption(AuditConstraints, "Experimental. Run with [NotInParallel] and [ParallelLimiter] disabled to identify load-only constraints vs real state conflicts", ArgumentArity.Zero, false),
            new CommandLineOption(AdaptiveProfile, "Experimental. Path to a cross-run adaptive profile file (or 'auto') for warm-start concurrency and longest-first scheduling", ArgumentArity.ExactlyOne, false),
            new CommandLineOption(AdaptiveParallelism, "Experimental. Adjust parallelism using machine load and throughput, and favor tests holding keys needed by other tests", ArgumentArity.Zero, false),
            new CommandLineOption(AdaptiveMinParallelTests, "Experimental. The lowest number of parallel tests --adaptive-parallelism goes to (defaults to a quarter of the starting limit)", ArgumentArity.ExactlyOne, false),
            new CommandLineOption(AdaptiveMaxParallelTests, "Experimental. The highest number of parallel tests --adaptive-parallelism goes to (defaults to --maximum-parallel-tests, or 8 per processor)", ArgumentArity.ExactlyOne, false)
        ];
    }

    public Task<ValidationResult> ValidateOptionArgumentsAsync(CommandLineOption commandOption, string[] arguments)
    {
        if (commandOption.Name is AdaptiveMinParallelTests or AdaptiveMaxParallelTests
            && (arguments.Length != 1 || !int.TryParse(arguments[0], out var bound) || bound < 1))
        {
            return ValidationResult.InvalidTask($"--{commandOption.Name} takes a single positive integer");
        }

        return ValidationResult.ValidTask;
    }

    public Task<ValidationResult> ValidateCommandLineOptionsAsync(ICommandLineOptions commandLineOptions)
    {
        if (commandLineOptions.TryGetOptionArgumentList(AdaptiveMinParallelTests, out var minimum)
            && commandLineOptions.TryGetOptionArgumentList(AdaptiveMaxParallelTests, out var maximum)
            && minimum.Length == 1
            && maximum.Length == 1
            && int.TryParse(minimum[0], out var lowest)
            && int.TryParse(maximum[0], out var highest)
            && lowest > highest)
        {
            return ValidationResult.InvalidTask($"--{AdaptiveMinParallelTests} ({lowest}) must not be higher than --{AdaptiveMaxParallelTests} ({highest})");
        }

        return ValidationResult.ValidTask;
    }
}
