using TUnit.Engine.ImpactData;
using TUnit.Impact;

if (args.Length == 0 || args.Any(arg => arg is "-h" or "--help"))
{
    Console.WriteLine("Usage: tunit-impact <action> [options]");
    foreach (var option in ImpactOptions.All)
    {
        var suffix = option.Arity switch
        {
            ImpactArity.Zero => "",
            ImpactArity.ZeroOrOne => " <value>",
            _ => " <value>..."
        };
        Console.WriteLine($"  --{option.Name + suffix,-30} {option.Description}");
    }

    return 0;
}

// Normalize the positional action so both syntaxes use the same validation.
if (!args[0].StartsWith('-'))
{
    args = ["--action", .. args];
}

var options = new Dictionary<string, string[]>();
for (var i = 0; i < args.Length;)
{
    var arg = args[i++];
    var name = arg.StartsWith("--", StringComparison.Ordinal) ? arg[2..] : null;
    var option = ImpactOptions.All.FirstOrDefault(o => o.Name == name);
    if (option == null)
    {
        return Invalid($"Unexpected argument '{arg}'.");
    }

    var start = i;
    while (option.Arity != ImpactArity.Zero && i < args.Length && !args[i].StartsWith("--", StringComparison.Ordinal))
    {
        i++;
        if (option.Arity == ImpactArity.ZeroOrOne)
        {
            break;
        }
    }

    var values = args[start..i];
    if (ImpactOptions.ValidateValue(option, values) is { } error)
    {
        return Invalid(error);
    }

    if (options.TryGetValue(option.Name, out var existing))
    {
        if (option.Arity != ImpactArity.ZeroOrMore)
        {
            return Invalid($"Duplicate option --{option.Name}.");
        }

        options[option.Name] = [.. existing, .. values];
    }
    else
    {
        options.Add(option.Name, values);
    }
}

var action = options.Remove("action", out var actions) ? actions[0] : "list";
if (ImpactOptions.Validate(action, options.ContainsKey, options.GetValueOrDefault("cache")?.FirstOrDefault()) is { } message)
{
    return Invalid(message);
}

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};
try
{
    return await new ImpactRequest(action, options).RunAsync(cancellation.Token);
}
catch (OperationCanceledException)
{
    return 130;
}
catch (Exception error)
{
    Console.Error.WriteLine($"TUnit Impact failed. {error.Message}");
    return 1;
}

static int Invalid(string message)
{
    Console.Error.WriteLine($"{message} See tunit-impact --help.");
    return 5;
}
