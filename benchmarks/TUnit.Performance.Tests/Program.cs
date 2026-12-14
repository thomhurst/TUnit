using BenchmarkDotNet.ConsoleArguments;
using BenchmarkDotNet.Loggers;
using BenchmarkDotNet.Running;
using TUnit.Performance.Tests;

// Let BenchmarkDotNet expand response files and interpret option aliases.
// The switcher reports help and parse errors, so keep this first pass silent.
var (_, _, options) = ConfigParser.Parse(args, NullLogger.Instance);
if (options is not null)
{
    // Select every suite without prompting when no filter was supplied.
    if (!options.Filters.Any())
    {
        args = [.. args, "--filter", "*"];
    }

    if (!options.Runtimes.Any())
    {
        args = [.. args, "--runtimes", "net11.0", "nativeaot11.0"];
    }
}

BenchmarkSwitcher.FromTypes([
    typeof(TestDiscoveryBenchmarks),
    typeof(TestExecutionBenchmarks),
    typeof(DataSourceBenchmarks)
]).Run(args);
