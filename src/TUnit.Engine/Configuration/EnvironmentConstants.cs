namespace TUnit.Engine.Configuration;

internal static class EnvironmentConstants
{
    // TUnit-specific: Reporters
    public const string DisableGithubReporter = "TUNIT_DISABLE_GITHUB_REPORTER";
    public const string DisableJUnitReporter = "TUNIT_DISABLE_JUNIT_REPORTER";
    public const string DisableHtmlReporter = "TUNIT_DISABLE_HTML_REPORTER";
    public const string EnableJUnitReporter = "TUNIT_ENABLE_JUNIT_REPORTER";
    public const string GitHubReporterStyle = "TUNIT_GITHUB_REPORTER_STYLE";

    // TUnit-specific: how long (in days) the auto-uploaded HTML report artifact is kept
    public const string ArtifactRetentionDays = "TUNIT_ARTIFACT_RETENTION_DAYS";

    // TUnit-specific: keep generating the html report, but skip the automatic GitHub Actions artifact-upload.
    public const string DisableArtifactUpload = "TUNIT_DISABLE_ARTIFACT_UPLOAD";

    // TUnit-specific: cross-process report aggregation (issue #4522).
    // ON by default wherever a shared directory is resolvable (GitHub Actions, or explicit
    // TUNIT_AGGREGATE_DIR). Values: off/false/0/no/disabled/none = disable;
    // defer = persist sidecars + merged HTML only (final summary via `tunit-report merge`);
    // anything else (or unset) = cooperative merge.
    public const string AggregateReports = "TUNIT_AGGREGATE_REPORTS";
    // Shared directory for sidecars/merged outputs; auto-derived on GitHub Actions when unset.
    public const string AggregateDirectory = "TUNIT_AGGREGATE_DIR";
    // Opts out of the machine-readable JSON sidecar written next to the HTML report.
    public const string DisableJsonReport = "TUNIT_DISABLE_JSON_REPORT";

    // TUnit-specific: Execution
    public const string ExecutionMode = "TUNIT_EXECUTION_MODE";
    public const string MaxParallelTests = "TUNIT_MAX_PARALLEL_TESTS";
    // Opts in to resizing the parallel test limit from machine load and throughput while tests run.
    public const string AdaptiveParallelism = "TUNIT_ADAPTIVE_PARALLELISM";
    // The lowest and highest limits adaptive parallelism moves between.
    public const string AdaptiveMinParallelTests = "TUNIT_ADAPTIVE_MIN_PARALLEL_TESTS";
    public const string AdaptiveMaxParallelTests = "TUNIT_ADAPTIVE_MAX_PARALLEL_TESTS";
    // Experimental. Path to a cross-run adaptive profile file (or "auto") for warm-start concurrency and LPT ordering.
    public const string AdaptiveProfile = "TUNIT_ADAPTIVE_PROFILE";
    // Experimental. Runs with [NotInParallel] and [ParallelLimiter] disabled to audit load-only constraints.
    public const string AuditParallelConstraints = "TUNIT_AUDIT_PARALLEL_CONSTRAINTS";
    // Experimental. Names a parallel test budget that this process splits with the other test
    // processes on the machine that name the same one.
    public const string SharedParallelBudget = "TUNIT_SHARED_PARALLEL_BUDGET";

    // Set by a test process for the processes it starts: the name of the budget it is a
    // member of. Not for users to set.
    public const string SharedParallelBudgetMember = "TUNIT_SHARED_PARALLEL_BUDGET_MEMBER";
    // Opts out of the thread pool starvation monitor (raises min worker threads when tests block).
    // Takes precedence over TUnitSettings.Execution.ThreadPoolTuningEnabled.
    public const string DisableThreadPoolTuning = "TUNIT_DISABLE_THREADPOOL_TUNING";
    // Opts out of compiling the engine's startup methods on a background thread (JitWarmup).
    public const string DisableJitWarmup = "TUNIT_DISABLE_JIT_WARMUP";
    // Maintenance: path to write the startup methods this run compiled, for JitWarmupMethods.txt.
    public const string JitWarmupRecord = "TUNIT_JIT_WARMUP_RECORD";

    // TUnit-specific: Display and diagnostics
    public const string DisableLogo = "TUNIT_DISABLE_LOGO";
    public const string EnableIdeStreaming = "TUNIT_ENABLE_IDE_STREAMING";
    // The minimum log level when --log-level is not passed, so CI can turn diagnostics on
    // without changing the test arguments.
    public const string LogLevel = "TUNIT_LOG_LEVEL";
    public const string DiscoveryDiagnostics = "TUNIT_DISCOVERY_DIAGNOSTICS";
    public const string MaxOtelExternalSpans = "TUNIT_OTEL_MAX_EXTERNAL_SPANS";

    // TUnit-specific: JUnit output
    public const string JUnitXmlOutputPath = "JUNIT_XML_OUTPUT_PATH";

    // Legacy/deprecated (kept for backwards compatibility)
    public const string DisableGithubReporterLegacy = "DISABLE_GITHUB_REPORTER";

    // External CI environment variables
    public const string GitHubActions = "GITHUB_ACTIONS";
    public const string GitHubStepSummary = "GITHUB_STEP_SUMMARY";
    public const string GitLabCi = "GITLAB_CI";
    public const string CiServer = "CI_SERVER";

    // GitHub Actions runtime (for artifact upload)
    public const string ActionsRuntimeToken = "ACTIONS_RUNTIME_TOKEN";
    public const string ActionsResultsUrl = "ACTIONS_RESULTS_URL";
    public const string GitHubRepository = "GITHUB_REPOSITORY";
    public const string GitHubRunId = "GITHUB_RUN_ID";

    // GitHub REST API (for publishing the report as a pull request artifact).
    // GITHUB_TOKEN is only present when the workflow passes it to the step.
    public const string GitHubToken = "GITHUB_TOKEN";
    public const string GitHubApiUrl = "GITHUB_API_URL";
    public const string GitHubEventPath = "GITHUB_EVENT_PATH";

    // Repository/organization maximum artifact retention (set by GitHub on the runner).
    // Used to clamp TUNIT_ARTIFACT_RETENTION_DAYS so the API does not reject the request.
    public const string GitHubRetentionDays = "GITHUB_RETENTION_DAYS";

    // GitHub Actions context (for report aggregation scoping)
    public const string RunnerTemp = "RUNNER_TEMP";
    public const string GitHubRunAttempt = "GITHUB_RUN_ATTEMPT";
    public const string GitHubJob = "GITHUB_JOB";

    // GitHub Actions context (for CI metadata in reports)
    public const string GitHubSha = "GITHUB_SHA";
    public const string GitHubRef = "GITHUB_REF";
    public const string GitHubHeadRef = "GITHUB_HEAD_REF";
    public const string GitHubEventName = "GITHUB_EVENT_NAME";
    public const string GitHubWorkspace = "GITHUB_WORKSPACE";
    public const string GitHubServerUrl = "GITHUB_SERVER_URL";

    // Default GitHub server (overridden by GITHUB_SERVER_URL on GitHub Enterprise)
    public const string GitHubDefaultServerUrl = "https://github.com";
    public const string GitHubDefaultApiUrl = "https://api.github.com";

    // GitLab CI context (for source links in reports)
    public const string GitLabServerUrl = "CI_SERVER_URL";
    public const string GitLabProjectPath = "CI_PROJECT_PATH";
    public const string GitLabCommitSha = "CI_COMMIT_SHA";
    public const string GitLabProjectDir = "CI_PROJECT_DIR";
    public const string GitLabBranch = "CI_COMMIT_REF_NAME";

    // Bitbucket Pipelines context (for source links in reports)
    public const string BitbucketBuildNumber = "BITBUCKET_BUILD_NUMBER";
    public const string BitbucketRepoFullName = "BITBUCKET_REPO_FULL_NAME";
    public const string BitbucketCommit = "BITBUCKET_COMMIT";
    public const string BitbucketCloneDir = "BITBUCKET_CLONE_DIR";
    public const string BitbucketBranch = "BITBUCKET_BRANCH";
    public const string BitbucketServerUrl = "https://bitbucket.org";
}
