using BenchmarkDotNet.Running;
using TUnit.Performance.Tests;

if (!HasOption("--filter", "-f"))
{
    args = [.. args, "--filter", "*"];
}

if (!HasOption("--runtimes", "-r"))
{
    args = [.. args, "--runtimes", "net11.0", "nativeaot11.0"];
}

BenchmarkSwitcher.FromTypes([
    typeof(TestDiscoveryBenchmarks),
    typeof(TestExecutionBenchmarks),
    typeof(DataSourceBenchmarks)
]).Run(args);

bool HasOption(string longName, string shortName) =>
    args.Any(arg => arg == longName ||
                    arg.StartsWith(longName + "=", StringComparison.Ordinal) ||
                    arg.StartsWith(shortName, StringComparison.Ordinal));
