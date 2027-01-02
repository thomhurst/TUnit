# Command Line Flags

:::info

Please note that for the coverage and trx report, you need to install [additional extensions](../extending/built-in-extensions.md)

:::

<pre>
    --ansi
        Control whether ANSI escape characters are emitted.
        Valid values are 'auto' (default), 'on' or 'off'.
        'on' forces ANSI escape codes even when stdout is redirected; pair it with --progress off if you only want colors.

    --diagnostic
        Enable the diagnostic logging. The default log level is 'Trace'.
        The file will be written in the output directory with the name log_[MMddHHssfff].diag

    --diagnostic-file-prefix
        Prefix for the log file name that will replace '[log]_.'

    --diagnostic-output-directory
        Output directory of the diagnostic logging.
        If not specified the file will be generated inside the default 'TestResults' directory.

    --diagnostic-synchronous-write
        Force the built-in file logger to write the log synchronously.
        Useful for scenario where you don't want to lose any log (i.e. in case of crash).
        Note that this is slowing down the test execution.

    --diagnostic-verbosity
        Define the level of the verbosity for the --diagnostic.
        The available values are 'Trace', 'Debug', 'Information', 'Warning', 'Error', and 'Critical'.

    --exit-on-process-exit
        Exit the test process if dependent process exits. PID must be provided.

    --help
        Show the command line help.

    --ignore-exit-code
        Do not report non successful exit value for specific exit codes
        (e.g. '--ignore-exit-code 8;9' ignore exit code 8 and 9 and will return 0 in these case)

    --info
        Display .NET test application information.

    --list-tests
        List available tests.

    --log-level
        Controls framework logging and diagnostic features.
        The available values are:
        - 'Trace' or 'Debug': Enable detailed stack traces, discovery diagnostics, timing details
        - 'Information' (default): Normal framework behavior
        - 'Warning', 'Error', 'Critical', or 'None': Minimal framework output

    --minimum-expected-tests
        Specifies the minimum number of tests that are expected to run.

    --progress
        Control whether progress is reported to screen.
        Valid values are 'auto' (default), 'on' or 'off'.
        'auto' shows progress unless the terminal cannot update in place (for example with --ansi off or in CI).

    --results-directory
        The directory where the test results are going to be placed.
        If the specified directory doesn't exist, it's created.
        The default is TestResults in the directory that contains the test application.

    --timeout
        A global test execution timeout.
        Takes one argument as string in the format [h|m|s] where 'value' is float.

    --parallel-constraint-report
        Experimental. Report contention for each parallel constraint in this run

    --audit-parallel-constraints
        Experimental. Run with [NotInParallel] and [ParallelLimiter] disabled to identify load-only constraints vs real state conflicts

    --adaptive-profile
        Experimental. Path to a cross-run adaptive profile file (or 'auto') for warm-start concurrency and longest-first scheduling

    --adaptive-parallelism
        Experimental. Adjust parallelism using machine load and throughput, and favor tests holding keys needed by other tests
        Programmatic equivalent: context.Settings.Parallelism.Adaptive

    --adaptive-min-parallel-tests
        Experimental. The lowest number of parallel tests --adaptive-parallelism goes to (defaults to a quarter of the starting limit)
        Programmatic equivalent: context.Settings.Parallelism.AdaptiveMinimumParallelTests

    --adaptive-max-parallel-tests
        Experimental. The highest number of parallel tests --adaptive-parallelism goes to (defaults to --maximum-parallel-tests, or 8 per processor)
        Programmatic equivalent: context.Settings.Parallelism.AdaptiveMaximumParallelTests

    --coverage
        Collect the code coverage using dotnet-coverage tool

    --coverage-output
        Output file

    --coverage-output-format
        Output file format. Supported values: 'coverage', 'xml' and 'cobertura'

    --coverage-settings
        XML code coverage settings

    --disable-logo
        Disables the TUnit logo when starting a test session.
        Can also be set via TUNIT_DISABLE_LOGO environment variable.

    --fail-fast
        Cancel the test run after the first test failure
        Programmatic equivalent: context.Settings.Execution.FailFast

    --fail-on-unobserved-task-exceptions
        Fail the test run when a task faults and nothing observes its exception
        Programmatic equivalent: context.Settings.Execution.FailOnUnobservedTaskExceptions

    --maximum-parallel-tests
        Maximum Parallel Tests
        Programmatic equivalent: context.Settings.Parallelism.MaximumParallelTests

    --output
        Controls test result detail level AND real-time console output buffering.
        - 'Normal': Show failures only + buffer test output (no real-time spam)
        - 'Detailed': Show all tests + real-time test output

        Smart defaults: 'Normal' for console environments, 'Detailed' for IDE environments.
        This prevents console spam while keeping IDEs responsive (each test has its own output window).

    --reflection
        Enable reflection mode for test discovery and execution (defaults to AOT-optimized mode)

    --report-trx
        Enable generating TRX report

    --report-trx-filename
        The name of the generated TRX report

    --shard
        Experimental. Run one shard of the filtered tests. Use i/n, starting at 1.

    --test-parameter
        Custom parameters to pass to TUnit

    --treenode-filter
        Use a tree filter to filter down the tests to execute

    --github-reporter-style
        Style for GitHub Actions test reporter output.
        Valid values are 'collapsible' (default) or 'full'.
        'collapsible' wraps detailed test results in expandable HTML blocks.
        'full' displays all test details directly.

    --detailed-stacktrace
        Display TUnit internals within stack traces.
        By default, TUnit frames are hidden to keep failure output focused on user code.
        Programmatic equivalent: context.Settings.Display.DetailedStackTrace

    --report-html
        Available when Microsoft.Testing.Extensions.HtmlReport is not referenced.
        (Deprecated) The TUnit HTML report is now generated by default.
        Disable it with TUNIT_DISABLE_HTML_REPORTER or set
        context.Settings.Reporting.HtmlReportEnabled = false.

    --report-html-filename
        Available when Microsoft.Testing.Extensions.HtmlReport is not referenced.
        Path for the TUnit HTML test report file
        (default: TestResults/{'{AssemblyName}'}-report.html).

    --tunit-report-html-filename
        Available when Microsoft.Testing.Extensions.HtmlReport is referenced.
        Path for the TUnit HTML test report file
        (default: TestResults/{'{AssemblyName}'}-report.html).

    --junit-output-path
        Path to output JUnit XML file
        (default: TestResults/{'{AssemblyName}'}-junit.xml).
        The JUnit reporter is also togglable via TUNIT_ENABLE_JUNIT_REPORTER /
        TUNIT_DISABLE_JUNIT_REPORTER environment variables.
</pre>

## Split a test run across CI machines

**`--shard` is experimental.**

Run the same build with the same filters on every machine. Give each machine a different
one-based index. For example, run one of these commands on each of two machines.

```shell
dotnet run -- --shard 1/2 --ignore-exit-code 8
dotnet run -- --shard 2/2 --ignore-exit-code 8
```

Microsoft.Testing.Platform returns exit code 8 when no tests run. The examples use
`--ignore-exit-code 8` so an empty shard succeeds. This also hides a filter that matches
nothing on any machine. Omit the flag if every shard must run tests.

TUnit applies filters, includes prerequisites, then assigns each class to one shard using a
stable hash of its fully qualified name. Classes connected by `[DependsOn]` stay together,
including classes that share a prerequisite. This keeps class fixtures and data rows together.
Sharding does not balance by duration. Large classes can make shards uneven, and
some shards may be empty. Use `--list-tests`
with `--shard` to preview a selection.

`--impact-shadow` needs the full test run to check for missed failures. Omit
`--shard` or use `--shard 1/1` in shadow mode.

Session and assembly hooks run independently on each shard. `[NotInParallel]` keys and
`[ParallelGroup]` affect scheduling only within a process. Isolate external resources per
machine if tests share them.

The HTML report names the shard and shows `TUnit.Shard` in each test's properties.
For processes sharing a directory, set `TUNIT_AGGREGATE_REPORTS=true` and point
`TUNIT_AGGREGATE_DIR` at a fresh directory for the run. On separate machines, upload
each shard's JSON sidecars and [merge the artifacts](../guides/report-aggregation.md)
with `tunit-report merge`. Give each shard a unique path if overriding the HTML filename.
