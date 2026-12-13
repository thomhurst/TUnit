# TUnit Impact (beta)

TUnit Impact finds projects and tests that a Git change can affect. It follows MSBuild project references and lets you link integration tests to services they call over HTTP, databases they query or contracts they consume.

:::warning Experimental
The CLI, configuration format and attributes may change or be removed based on feedback, including in minor releases. Keep a regular full test run while evaluating selection in CI.
:::

## Try it on a branch

Use a trusted Git checkout with the .NET 10 or later SDK. Restore your projects first so MSBuild can see package imports. Fetch your base branch and enough history to find its common ancestor with the current commit.

```bash
dotnet tool install --global TUnit.Cli --prerelease
dotnet tunit impact explain --base origin/main
dotnet tunit impact run --base origin/main
```

The default base is `origin/main`. Use `--base HEAD` to check local edits only. Impact compares the working tree with the merge base, including staged, unstaged and untracked files that Git does not ignore. Renames count as both paths.

Impact evaluates C#, F# and Visual Basic projects across the repository for each declared target framework. It follows project references from a changed project to its consumers. For example, changing a domain class selects its API and any unit test projects referencing that API. This works without a configuration file.

`run` starts `dotnet test --project` for each selected test project, in order, stopping on the first failure. For this command, set `test.runner` to `Microsoft.Testing.Platform` in `global.json`. The CLI never runs tests for an empty selection.

## Link an integration suite

Suppose `Checkout.Tests` makes HTTP requests to Orders and Payments. It has no project reference to either API. Create `tunit.impact.json` in the Git root.

```json
{
  "components": {
    "orders": {
      "projects": ["src/Orders.Api/Orders.Api.csproj"],
      "files": ["database/orders/**"],
      "tests": ["tests/Checkout.Tests/Checkout.Tests.csproj"]
    },
    "payments": {
      "projects": ["src/Payments.Api/Payments.Api.csproj"],
      "files": ["contracts/payments/**/*.json"],
      "tests": ["tests/Checkout.Tests/Checkout.Tests.csproj"]
    },
    "checkout": {
      "dependsOn": ["orders", "payments"],
      "tests": ["tests/Checkout.Tests/Checkout.Tests.csproj"]
    }
  }
}
```

Use repository-relative paths with forward slashes. Give each component a unique name using letters, digits, dots, underscores or hyphens. Any matching project, file glob or component dependency activates the component. List every integration test project in `tests` for each component it exercises. This link lets the CLI select a project before starting its test host.

With this configuration, editing an Orders migration runs the checkout suite. To narrow the run, add `[CoversComponent("orders")]` to an Orders test class and `[CoversComponent("payments")]` to a Payments test class. Mark tests that exercise both services with `[CoversComponent("checkout")]`. Opt in by suppressing diagnostic `TUNITEXP002` around the declarations.

The migration now selects Orders and Checkout tests. A test linked only to Payments stays out. These rules apply to `impact run` with an Impact-aware TUnit engine.

- Links on the assembly, class and method add together. Any active link includes the test.
- Tests with no links or an unrecognised link in the selected suite still run. Required test dependencies are included.
- A change to test inputs normally runs the whole suite. With `--semantic`, an edit confined to known test method bodies can select those tests individually. For a build dependency, project selection takes priority over component links. Type links and opt-in method analysis can narrow that set.
- Normal rules for explicit tests still apply.

## Declare other links

| Attribute | What selects the test |
| --- | --- |
| `[CoversProject("src/Orders.Api/Orders.Api.csproj")]` | A change in the project or its build dependencies |
| `[CoversFiles("contracts/orders/**/*.json")]` | A matching repository-relative path |
| `[Covers<OrderService>]` | A change in the type |
| `[Covers(typeof(OrderService), nameof(OrderService.Cancel))]` | A change in any overload of the member |
| `[CoversResource("orders")]` | A change in an imported Aspire resource |
| `[AlwaysRun]` | Every selection, including an empty diff |

Use these at assembly, class or method scope. The C# analyzer reports `TUnit0078` for invalid paths, empty links and unknown member names. Use `nameof` for member names so the compiler also checks renames.

To reference a project without loading its assembly, generate identifiers from the repository root.

```bash
dotnet tunit impact generate > tests/Checkout.Tests/ImpactProjects.g.cs
```

Use `[CoversProject<TUnit.Impact.Projects.Orders_Api>]` in the test project. Regenerate after moving projects. The generator reports a collision if two paths would produce the same identifier. Generic project identifiers require a modern .NET target.

## Inspect test selection

```bash
dotnet tunit impact index --project tests/Checkout.Tests/Checkout.Tests.csproj
dotnet tunit impact explain --base origin/main
dotnet tunit impact run --shadow --base origin/main
```

`index` runs test discovery with `--list-tests`, which can execute discovery hooks and data sources. Omit `--project` to index all test projects. Impact stores test IDs and declared links in the Git worktree's private metadata directory under `tunit-impact`. It checks a fingerprint of test sources, project files and build imports before reusing the manifest. Refresh the index explicitly if the environment or dynamic test data changes.

`run` automatically discovers candidate projects when it sees link attributes in source. Without an index, `list` and `explain` can include an entire candidate project. Index projects explicitly for generated attributes or links from another assembly. Keep configuration links for dependencies the CLI cannot see. Discovery and selection by ID require an Impact-aware TUnit engine on .NET 8 or later.

Shadow mode executes the whole suite, reports failures that would have been skipped and returns a failing exit code if any tests failed. Use it before enabling selection in CI.

For an individual project, the installed CLI also works through the test host.

```bash
dotnet test --project tests/Checkout.Tests/Checkout.Tests.csproj --impact --base origin/main
```

This discovers the project's tests first and passes their IDs and links to the CLI. The test host must run inside the Git checkout. Use `impact run` to avoid starting unselected test hosts and to handle an empty plan without the platform's zero-test exit code.

## Try method analysis and historical coverage

```bash
dotnet tunit impact run --semantic --shadow
dotnet tunit impact record --project tests/Checkout.Tests/Checkout.Tests.csproj
dotnet tunit impact explain --coverage
dotnet tunit impact run --coverage --shadow
```

`--semantic` uses Roslyn to follow direct C# method calls transitively. It compares method bodies with the merge base. Unsupported source changes widen selection. The analysis builds a combined view of source files with platform references. It cannot fully model dependency injection, reflection, generated code, configuration-specific compilation or runtime dispatch.

`record` builds and executes the selected projects. It instruments temporary copies of unsigned managed application assemblies and associates method calls with the current test. Signed and native application images are skipped. The copied test executable must run with `dotnet`. Tests that rely on their output directory or external files may behave differently. Run this command on a clean baseline before making edits.

Recorded calls and correlated service names can add tests. Only `--coverage` allows prior method hits to narrow project selection, and only with a matching clean baseline and test fingerprint. Observations represent paths taken on that run. Refresh them when runtime behavior changes. The cache can contain test IDs, method names and service addresses, so treat it like test results.

## Aspire, OpenTelemetry and deployments

Add these top-level settings to `tunit.impact.json` to import an existing Aspire deployment manifest and name deployment targets.

```json
{
  "aspireManifest": "app/manifest.json",
  "deployments": {
    "checkout-stack": ["orders", "payments"]
  }
}
```

Impact reads project resources and resource expressions such as `{orders.bindings.http.url}`. Resource names become component names. During recording, Impact observes .NET activities with service, server or messaging tags. When the TUnit OpenTelemetry receiver is enabled, it can also associate incoming service names with tests using their registered trace IDs. Match service names to components in your configuration.

`dotnet tunit impact deploy --json` lists targets with an active component. Your deployment pipeline controls publishing and deployment.

## Other outputs

| Command | Output |
| --- | --- |
| `dotnet tunit impact` | Selected project paths, one per line |
| `dotnet tunit impact list --json` | Projects, reasons and indexed test selections |
| `dotnet tunit impact list --format github-matrix` | GitHub Actions matrix of test projects |
| `dotnet tunit impact list --solution Shop.sln > impact.slnf` | Solution filter for a solution containing the selected projects |
| `dotnet tunit impact graph` | JSON project references, components and deployments |
| `dotnet tunit impact graph --html > impact.html` | Offline, searchable graph with clickable inputs and consumers |
| `dotnet tunit impact validate` | Configuration and project link checks without test discovery |

Write generated reports and filters outside the checkout or ignore them in Git. Otherwise the next run will see them as new inputs.

## Limits of the beta

Unmapped paths, deletions, project files and most build configuration changes widen selection to the repository. For a pure version edit in `Directory.Packages.props`, Impact can follow direct package consumers and their dependents. It falls back to a full run for structural changes, unknown consumers or transitive pinning.

Impact evaluates the current checkout with the default build configuration. A missing baseline, invalid configuration or MSBuild evaluation error fails the command. Treat a failure as a failed check or run your full suite. Keep a full run alongside the beta while evaluating it.
