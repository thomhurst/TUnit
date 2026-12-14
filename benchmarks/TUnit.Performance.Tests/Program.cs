using BenchmarkDotNet.Running;
using TUnit.Performance.Tests;

if (!args.Contains("--filter") && !args.Contains("-f"))
{
    args = [.. args, "--filter", "*"];
}

if (!args.Contains("--runtimes") && !args.Contains("-r"))
{
    args = [.. args, "--runtimes", "net11.0", "nativeaot11.0"];
}

BenchmarkSwitcher.FromTypes([
    typeof(TestDiscoveryBenchmarks),
    typeof(TestExecutionBenchmarks),
    typeof(DataSourceBenchmarks)
]).Run(args);
