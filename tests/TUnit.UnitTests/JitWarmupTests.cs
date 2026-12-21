using System.Diagnostics;
using System.Reflection;
using TUnit.Engine.Helpers;
using TUnit.Tests.Shared;

namespace TUnit.UnitTests;

public class JitWarmupTests
{
    [Test]
    [Arguments("TUnit.Engine.TestExecutor", "ExecuteAsync", "TUnit.Engine.TestExecutor::ExecuteAsync")]
    [Arguments("TUnit.Core.TestContext", ".ctor", "TUnit.Core.TestContext::.ctor")]
    [Arguments("TUnit.Engine.Building.TestBuilder+TestData", "get_Arguments", "TUnit.Engine.Building.TestBuilder+TestData::get_Arguments")]
    // Lambdas, local functions and state machines map to the method that declares them.
    [Arguments("TUnit.Engine.TestExecutor", "<ExecuteAsync>g__Local|3_0", "TUnit.Engine.TestExecutor::ExecuteAsync")]
    [Arguments("TUnit.Engine.TestExecutor+<>c", "<ExecuteAsync>b__3_0", "TUnit.Engine.TestExecutor::ExecuteAsync")]
    [Arguments("TUnit.Engine.TestExecutor+<>c__DisplayClass3_0", "<ExecuteAsync>b__1", "TUnit.Engine.TestExecutor::ExecuteAsync")]
    [Arguments("TUnit.Engine.TestExecutor+<ExecuteAsync>d__3", "MoveNext", "TUnit.Engine.TestExecutor::ExecuteAsync")]
    [Arguments("TUnit.Engine.TestExecutor+<<ExecuteAsync>g__Local|3_0>d", "MoveNext", "TUnit.Engine.TestExecutor::ExecuteAsync")]
    [Arguments("TUnit.Engine.TestExecutor+<>c__DisplayClass3_0+<<ExecuteAsync>b__0>d", "MoveNext", "TUnit.Engine.TestExecutor::ExecuteAsync")]
    [Arguments("TUnit.Core.GlobalContext+<>c", "<.cctor>b__2_0", "TUnit.Core.GlobalContext::.cctor")]
    // The platform's bootstrap is warmed too.
    [Arguments("Microsoft.Testing.Platform.Builder.TestApplication", "RunAsync", "Microsoft.Testing.Platform.Builder.TestApplication::RunAsync")]
    public async Task ToEntry_Maps_Compiled_Method_To_Source_Method(string typeName, string methodName, string expected)
    {
        await Assert.That(JitWarmup.ToEntry(typeName, methodName)).IsEqualTo(expected);
    }

    [Test]
    // Other assemblies, including generated test sources.
    [Arguments("System.String", "Concat")]
    [Arguments("Microsoft.Testing.Extensions.TrxReport.TrxReportEngine", "GenerateReportAsync")]
    [Arguments("TUnit.Generated.MyTests__TestSource", ".cctor")]
    // Generic instantiations cannot be prepared from an open type.
    [Arguments("TUnit.Core.TestEntry`1[System.__Canon]", ".ctor")]
    // Closure plumbing.
    [Arguments("TUnit.Engine.TestExecutor+<>c", ".ctor")]
    // The warm-up itself.
    [Arguments("TUnit.Engine.Helpers.JitWarmup", "Start")]
    [Arguments("TUnit.Engine.Helpers.JitWarmup+Recorder", "OnEventWritten")]
    public async Task ToEntry_Skips_Methods_That_Cannot_Be_Warmed(string typeName, string methodName)
    {
        await Assert.That(JitWarmup.ToEntry(typeName, methodName)).IsNull();
    }

    // Renames and removals only make entries stop matching, so this is what notices the list
    // going stale. Re-record it with TUNIT_JIT_WARMUP_RECORD when this fails.
    [Test]
    public async Task Embedded_Entries_Still_Match_The_Code()
    {
        var membersByType = new Dictionary<Type, JitWarmup.TypeMembers>();
        var entries = JitWarmup.ReadEntries().ToList();
        var resolved = entries.Count(entry => JitWarmup.ResolveEntry(entry, membersByType).Any());

        await Assert.That(entries.Count).IsGreaterThan(0);
        await Assert.That((double) resolved / entries.Count).IsGreaterThanOrEqualTo(0.9);
    }

    [Test]
    public async Task ReadEntriesByType_Keeps_Every_Entry_In_One_Group_Per_Type()
    {
        var groups = JitWarmup.ReadEntriesByType();
        var types = groups.Select(group => group.Select(TypeName).Distinct().Single()).ToList();

        await Assert.That(groups.SelectMany(group => group).Order(StringComparer.Ordinal)
            .SequenceEqual(JitWarmup.ReadEntries().Order(StringComparer.Ordinal))).IsTrue();
        // One group per type, in the order the list first mentions them.
        await Assert.That(types.SequenceEqual(JitWarmup.ReadEntries().Select(TypeName).Distinct())).IsTrue();

        static string TypeName(string entry) => entry[..entry.IndexOf("::", StringComparison.Ordinal)];
    }

    // New startup code is not in the list until it is re-recorded, and then compiles on the main
    // thread. This records a real run and compares, so the list cannot quietly fall behind.
    [Test]
    public async Task Embedded_Entries_Cover_What_A_Run_Compiles()
    {
        var directory = Directory.CreateTempSubdirectory("tunit-jit-warmup-");

        try
        {
            var recordPath = Path.Combine(directory.FullName, "recorded.txt");
            var startInfo = new ProcessStartInfo(DotNetCli.Path)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                ArgumentList =
                {
                    typeof(JitWarmupTests).Assembly.Location,
                    "--treenode-filter", $"/*/*/{nameof(JitWarmupTests)}/{nameof(ToEntry_Maps_Compiled_Method_To_Source_Method)}*",
                    "--results-directory", directory.FullName,
                },
            };
            // Settings for this run are not the child's: Impact recording adds startup methods that a
            // plain run does not compile, and a shared report directory would collect its results.
            foreach (var name in startInfo.Environment.Keys.Where(name => name.StartsWith("TUNIT_", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                startInfo.Environment.Remove(name);
            }

            startInfo.Environment["TUNIT_JIT_WARMUP_RECORD"] = recordPath;
            startInfo.Environment["TESTINGPLATFORM_TELEMETRY_OPTOUT"] = "1";
            // The child must not add its own results to the CI job's summary.
            startInfo.Environment.Remove("GITHUB_ACTIONS");
            startInfo.Environment.Remove("GITHUB_STEP_SUMMARY");

            using var process = Process.Start(startInfo)!;
            // Only bounds a hang; a healthy run takes a second or two.
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            string output;

            try
            {
                var standardOutput = process.StandardOutput.ReadToEndAsync(timeout.Token);
                var standardError = process.StandardError.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                output = await standardOutput + await standardError;
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }

            await Assert.That(process.ExitCode).IsEqualTo(0).Because($"the recorded run should pass. Output:\n{output}");

            var embedded = JitWarmup.ReadEntries().ToHashSet();
            var recorded = await File.ReadAllLinesAsync(recordPath);
            var missing = recorded.Where(entry => !embedded.Contains(entry)).ToList();

            await Assert.That(recorded).IsNotEmpty();
            await Assert.That((double) missing.Count / recorded.Length).IsLessThanOrEqualTo(0.1)
                .Because($"JitWarmupMethods.txt should be re-recorded; {missing.Count} of {recorded.Length} startup methods are missing:\n{string.Join('\n', missing)}");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    public async Task FindMethods_Includes_State_Machines_Nested_In_Closures()
    {
        // Local() captures a local, so its iterator state machine is nested inside the closure class.
        var stateMachineMethods = GeneratedTypes(typeof(Sample))
            .SelectMany(type => type.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
            .Where(method => method.Name == "MoveNext")
            .ToList();

        var found = JitWarmup.FindMethods(new JitWarmup.TypeMembers(typeof(Sample)), nameof(Sample.Numbers)).ToList();

        await Assert.That(stateMachineMethods).IsNotEmpty();
        await Assert.That(stateMachineMethods.All(found.Contains)).IsTrue();
        await Assert.That(found).Contains(typeof(Sample).GetMethod(nameof(Sample.Numbers))!);
    }

    private static IEnumerable<Type> GeneratedTypes(Type type)
        => type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
            .SelectMany(nested => GeneratedTypes(nested).Prepend(nested));

    private static class Sample
    {
        public static List<int> Numbers(int seed)
        {
            var captured = seed;
            return Local().ToList();

            IEnumerable<int> Local()
            {
                yield return captured;
                yield return captured + 1;
            }
        }
    }
}
