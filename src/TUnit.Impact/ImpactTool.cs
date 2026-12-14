using Microsoft.Testing.Platform.CommandLine;
using Microsoft.Testing.Platform.Extensions;
using Microsoft.Testing.Platform.Extensions.CommandLine;
using Microsoft.Testing.Platform.Tools;
using TUnit.Engine.ImpactData;

namespace TUnit.Impact;

#pragma warning disable TPEXP // MTP tools are experimental.
internal sealed class ImpactTool(ICommandLineOptions? options = null) : ITool, IToolCommandLineOptionsProvider
#pragma warning restore TPEXP
{
    public string Name => "impact";
    public string ToolName => Name;
    public string Uid => "TUnit.Impact.Tool";
    public string Version => typeof(ImpactTool).Assembly.GetName().Version?.ToString() ?? "1.0.0";
    public string DisplayName => "TUnit Impact";
    public string Description => "Plan and validate test selection across a Git repository";
    public Task<bool> IsEnabledAsync() => Task.FromResult(true);

    // MTP treats a nonzero minimum as a required tool option. Validate supplied values below.
    public IReadOnlyCollection<CommandLineOption> GetCommandLineOptions() =>
        ImpactOptions.All.Select(option => new CommandLineOption(option.Name, option.Description, option.Arity switch
        {
            ImpactArity.Zero => ArgumentArity.Zero,
            ImpactArity.ZeroOrOne => ArgumentArity.ZeroOrOne,
            _ => ArgumentArity.ZeroOrMore
        }, false)).ToArray();

    public Task<ValidationResult> ValidateOptionArgumentsAsync(CommandLineOption option, string[] arguments)
        => Result(ImpactOptions.ValidateValue(ImpactOptions.All.First(o => o.Name == option.Name), arguments));

    public Task<ValidationResult> ValidateCommandLineOptionsAsync(ICommandLineOptions options)
        => Result(ImpactOptions.Validate(
            options.TryGetOptionArgumentList("action", out var values) ? values[0] : "list",
            name => options.IsOptionSet(name),
            options.TryGetOptionArgumentList("cache", out var cache) ? cache.FirstOrDefault() : null));

    private static Task<ValidationResult> Result(string? error)
        => error == null ? ValidationResult.ValidTask : ValidationResult.InvalidTask(error);

    public Task<int> RunAsync(CancellationToken cancellationToken)
    {
        if (options!.IsOptionSet("help"))
        {
            foreach (var option in ImpactOptions.All)
            {
                Console.WriteLine($"  --{option.Name}  {option.Description}");
            }

            return Task.FromResult(0);
        }

        var arguments = new Dictionary<string, string[]>();
        foreach (var option in ImpactOptions.All)
        {
            if (options.TryGetOptionArgumentList(option.Name, out var values))
            {
                arguments.Add(option.Name, values);
            }
        }

        var action = arguments.Remove("action", out var actions) ? actions[0] : "list";
        return new ImpactRequest(action, arguments).RunAsync(cancellationToken);
    }
}
