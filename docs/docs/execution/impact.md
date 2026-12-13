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
- Changes to the test project or one of its build dependencies run the entire suite. Normal TUnit rules for explicit tests still apply.
- An attribute alone cannot select a project. Keep the project links in the configuration up to date.

## Inspect the plan

| Command | Output |
| --- | --- |
| `dotnet tunit impact` | Selected project paths, one per line |
| `dotnet tunit impact explain` | A reason for each selection |
| `dotnet tunit impact list --json` | Project paths, test flags, reasons and excluded components |
| `dotnet tunit impact list --format github-matrix` | A GitHub Actions matrix with a project per selected test suite. Running these projects directly runs whole suites. |
| `dotnet tunit impact graph` | JSON with project references and component definitions |
| `dotnet tunit impact validate` | Checks configuration and project links without running tests |

## Limits of the beta

An unmapped file, project file, build props or targets change widens the plan to the whole repository. A missing baseline, invalid configuration or MSBuild evaluation error fails the command. Treat a failure as a failed check or run your full suite.

Impact uses the current checkout and the default MSBuild configuration. Conditional references in other configurations, generated inputs, services outside the repository and runtime calls can be invisible to it. Declare those links explicitly where possible. Impact does not infer dependencies from code coverage or traces.
