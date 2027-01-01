# TUnit Impact (beta)

TUnit Impact finds projects and tests that a Git change can affect. It follows MSBuild project references and lets you link integration tests to services they call over HTTP, databases they query or contracts they consume.

Experimental

The package, command-line options, configuration format and attributes may change or be removed based on feedback, including in minor releases. Keep a regular full test run while evaluating selection in CI.

Use a trusted Git checkout with the .NET 10 or later SDK. Restore your projects first so MSBuild can see package imports. Fetch your base branch and enough history to find its common ancestor with the current commit.

## Select projects before building[​](#select-projects-before-building "Direct link to Select projects before building")

Install the standalone tool to plan a run without building a test host first. Run it from the repository root. For test execution, set `test.runner` to `Microsoft.Testing.Platform` in `global.json`.

```
dotnet tool install --global TUnit.Impact.Cli --prerelease

tunit-impact list --base origin/main --json

tunit-impact explain --base origin/main

tunit-impact run --base origin/main
```

For CI, install the tool locally and commit the tool manifest to pin its version. Run `dotnet new tool-manifest` first if the repository has no manifest.

```
dotnet tool install --local TUnit.Impact.Cli --prerelease

dotnet tool restore

dotnet tool run tunit-impact -- run --base origin/main
```

`list` and `explain` can evaluate the project graph without compiling test projects. During `run`, Impact may need to build candidates for discovery before it can exclude individual tests, for example when link attributes have no cached index. Shadow validation runs the full scope.

The NuGet tool uses a portable .NET launcher. To publish a native launcher from the TUnit source tree, run `dotnet publish src/TUnit.Impact.Cli -c Release -f net10.0 -r osx-arm64 -p:PublishAot=true` with your target runtime identifier. Keep the published `TUnit.Impact` directory alongside the executable. Both launchers use the same managed analysis worker and require the SDK.

If you already have a built test DLL with the `TUnit.Impact` package, the MTP tool remains available. Replace `tunit-impact run` with `dotnet Shop.Tests.dll impact --action run` and likewise for other actions. Use a separate output directory for the host if the action rebuilds that project.

The default base is `origin/main`. Use `--base HEAD` to check local edits only. Impact compares the working tree with the merge base, including staged, unstaged and untracked files that Git does not ignore. Renames count as both paths.

Impact evaluates C#, F# and Visual Basic projects across the repository for each declared target framework. It follows project references from a changed project to its consumers. For example, changing a domain class selects its API and any unit test projects referencing that API. This works without a configuration file.

If a harness launches a test executable as a fixture, set `<TUnitImpactBuildOnly>true</TUnitImpactBuildOnly>` in an unconditional `PropertyGroup` in the fixture project. Keep the harness's `ProjectReference` to the fixture, even when it uses `ReferenceOutputAssembly="false"`. Fixture edits still select the harness. Impact lists the fixture with `isTest: false` and omits it from standalone test runs and the GitHub test matrix. This setting applies to all target frameworks and takes precedence over component test links.

By default `run` starts one `dotnet test --project` at a time and stops on the first failure. An empty selection runs nothing.

## Filter inside a test host[​](#filter-inside-a-test-host "Direct link to Filter inside a test host")

`dotnet test --impact` applies selection after the test hosts have built and discovered their tests. In a TUnit test project targeting .NET 8 or later, add the matching beta package. The package registers the Impact options with Microsoft.Testing.Platform and bundles the analyzer. After a rebuild, only test projects that reference the package show these options in `--help`. No .NET tool installation is required.

```
dotnet add package TUnit.Impact --prerelease

dotnet test --impact --base origin/main --impact-explain

dotnet test --impact --base origin/main --impact-shadow
```

* `--impact` runs selected tests and their prerequisites. Use `--base HEAD` to check local edits only.
* `--impact-explain` shows selection reasons before normal filters and prerequisites. With `--impact-semantic`, it also reports the repository projects in scope, workspace loads and call-index cache hits and misses. Combine it with `--list-tests` to inspect the plan without executing tests.
* `--impact-shadow` runs all matching tests and reports failures selection would have missed. It keeps the normal test exit code. Use `tunit-impact run --shadow` for persistent validation history.
* `--impact-semantic` enables the same C# call analysis as the repository tool's `--semantic`.

Each test host discovers tests and sends their IDs, links, build configuration and runtime identifier to a separate analyzer process. Run inside the Git checkout. If build configuration metadata is missing, the host runs all matching tests. For a solution run, add the package to each participating test project.

Impact works with source-generated and reflection discovery. Native AOT publishes skip the Impact command-line options and analyzer directory by default. Managed builds still support `dotnet test --impact` even when the project sets `PublishAot=true`.

To enable Impact in the native executable itself, publish inside the checkout with `-p:PublishAot=true -p:TUnitImpactEnableNative=true`. Native AOT uses source-generated discovery. Keep the published `TUnit.Impact` directory beside the executable when running it with `--impact`. The analyzer still needs Git and the .NET SDK.

## Reuse a selection across runners[​](#reuse-a-selection-across-runners "Direct link to Reuse a selection across runners")

Export once per built host and target framework, inside the build checkout. Use an unfiltered listing so the plan covers every shard. Add `--impact-semantic` here if you want C# call analysis. Set `RUNNER_TEMP` to an absolute directory outside the checkout so the plan does not become a changed input.

```
dotnet Shop.Tests.dll --impact --base origin/main --list-tests --impact-export "$RUNNER_TEMP/selection.json"
```

To analyze once across many test projects without reloading the workspace per project, export per-project plans from the repository tool into a directory (accepting one or more `--project` arguments, or omitting `--project` for the whole repository):

```
tunit-impact list --base origin/main --configuration Release --no-build --semantic --reachable --impact-export "$RUNNER_TEMP/plans" --json
```

This writes one replayable `<project>.json` plan file (or `<project>.<tfm>.json` for multi-targeted projects) per test host in the format `--impact-plan` accepts. When two hosts would get the same file name, a later one gets a short digest of its project path added. Always read each file's path from the `plan` value rather than predicting it.

Each result describes one host:

* `plan` set: copy that file to the runners and replay it. `empty: true` means the plan excludes every test.
* `plan: null` and `empty: true`: Impact selected no tests from this host, because its project is unaffected or only needs a build check. No file is written. The exporter does not start an unaffected host without a cached test list, so `totalTests` can be 0. Skip that host, as `tunit-impact list` would.
* `plan: null` and `empty: false`: no plan could be written, for example because the host is not built or its tests could not be discovered. Run that host without a plan; `reason` says why.

Upload only the paths from non-null `plan` values. Do not expect one file per host.

Copy the plan and the same test output together to each runner. For Native AOT, invoke the same published executable in both steps. Replay needs no checkout, Git, SDK or analyzer directory. A framework-dependent host still needs its .NET runtime.

```
dotnet Shop.Tests.dll --impact-plan "$RUNNER_TEMP/selection.json" --treenode-filter '/*/*/*/*[Category=Smoke]'
```

Every replay discovers the full test inventory before applying the shard filter. Allow for this discovery cost on each runner. If discovery finds no tests during export, the host logs a message and writes no plan. Use a fresh output path for each build.

Export and replay both log the SHA-256 digest of the plan file. For CI gating, save the export digest separately in trusted build metadata and verify the file against it before invoking the runner. Anyone who can replace both the plan and the expected digest can change the selection.

Replay checks the plan version, assembly name, SHA-256 of the host binary, target framework and discovered test IDs. Missing, unreadable or incompatible plans run the full matching shard. Use trusted artifacts from the same build and comparison base. The host cannot verify the Git diff or detect changes to external inputs on an offline runner.

The host applies the selection to matching tests before adding prerequisites, including those outside the shard. When tests match the filter but the plan excludes all of them, the host prints `Impact plan: empty intersection with matching tests.` Microsoft.Testing.Platform still returns exit code 8 for zero tests. Only treat 8 as an intentional empty shard with that message. An unmatched filter or empty discovery does not produce it.

Add `--impact-shadow` to either `--impact` or `--impact-plan` with a tree filter to run the whole shard. The summary names the filter, counts missed failures and reports summed test durations for the shard and for tests outside the selection. These durations can overlap for parallel tests. Both populations include their own prerequisites. Shard comparisons never count towards `minimumVerifiedRuns`.

## Build once and run shards[​](#build-once-and-run-shards "Direct link to Build once and run shards")

```
tunit-impact build --base origin/main --configuration Release

tunit-impact run --base origin/main --configuration Release --no-build --parallel 2 --treenode-filter "/*/*/*/*[Category=Smoke]"
```

`build` compiles the selected projects, including build-only checks, and their project references. Multiple roots share a temporary solution. With an explicit runtime the SDK requires individual builds. Use `--no-build` only when all required outputs already exist for the same commit, configuration and runtime. This also skips builds during discovery and build-only checks. Build the entire scope before using it with shadow validation.

`--parallel` accepts 1 to 32 simultaneous test projects. Above one, Impact builds the test projects together before starting hosts unless you supplied `--no-build`. On failure it stops scheduling new projects and waits for active hosts. Shadow runs finish every project. Allow for concurrency inside each test host when choosing the limit. Keep suites that share fixed ports or other exclusive resources in separate jobs.

`--treenode-filter` intersects the normal TUnit filter with the Impact selection. The engine still includes prerequisites. An empty intersection is successful. Filtered repository tool runs cannot use `--shadow` because a shard cannot verify the whole selection.

## Declare file inputs[​](#declare-file-inputs "Direct link to Declare file inputs")

Impact follows MSBuild `RepositoryInput` items automatically. For example, put `<RepositoryInput Include="../contracts/**/*.json" />` in an item group in the project that reads those files. For other file-based item names, add `"inputItems": ["ContractFile", "FixtureFile"]` to `tunit.impact.json`. Impact evaluates the items at both revisions. Use items available during evaluation, since build targets have not run yet.

## Link an integration suite[​](#link-an-integration-suite "Direct link to Link an integration suite")

Suppose `Checkout.Tests` makes HTTP requests to Orders and Payments. It has no project reference to either API. Create `tunit.impact.json` in the Git root.

```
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

Use repository-relative paths with forward slashes. Give each component a unique name using letters, digits, dots, underscores or hyphens. Any matching project, file glob or component dependency activates the component. List every integration test project in `tests` for each component it exercises. This link lets Impact select a project before starting its test host.

With this configuration, editing an Orders migration runs the checkout suite. To narrow the run, add `[CoversComponent("orders")]` to an Orders test class and `[CoversComponent("payments")]` to a Payments test class. Mark tests that exercise both services with `[CoversComponent("checkout")]`. Opt in by suppressing diagnostic `TUNITEXP002` around the declarations.

The migration now selects Orders and Checkout tests. A test linked only to Payments stays out. These rules apply to `tunit-impact run` with an Impact-aware TUnit engine.

* Links on the assembly, class and method add together. Any active link includes the test.
* Tests with no links or an unrecognised link in the selected suite still run. Required test dependencies are included.
* A change to test inputs normally runs the whole suite. With `--semantic`, a change confined to the suite's C# files can select tests individually, as [Edit, add or remove tests](#edit-add-or-remove-tests) describes. For a build dependency, project selection takes priority over component links. Opt-in method analysis can narrow that set.
* Normal rules for explicit tests still apply.

### Route shared files and plan test shards[​](#route-shared-files-and-plan-test-shards "Direct link to Route shared files and plan test shards")

Use `fallbackFiles` for the shared part of a directory. Impact checks each changed file separately. If any component claims it through `files` or as a direct input to one of its `projects`, Impact skips fallback globs for that file. Otherwise every matching fallback component activates. Both kinds of glob take priority over `ignore`. The usual rules for deleted files and build configuration still apply.

```
{

  "components": {

    "Chat": { "files": ["web/chat/**"], "tests": ["Browser/Browser.csproj"] },

    "Shell": { "fallbackFiles": ["web/**"], "tests": ["Browser/Browser.csproj"] }

  }

}
```

Both `tunit-impact list --json` and `tunit-impact list --format github-matrix` report the active components linked to each selected test project through `tests`, including components activated through Aspire discovery or dependencies. For `Browser/Browser.csproj` the results are as follows.

| Changed files                                | `activeComponents`  | `runAll` |
| -------------------------------------------- | ------------------- | -------- |
| `web/chat/message.ts`                        | `["Chat"]`          | `false`  |
| `web/router.ts`                              | `["Shell"]`         | `false`  |
| Both web files                               | `["Chat", "Shell"]` | `false`  |
| `web/chat/message.ts` and `Browser/Setup.cs` | `["Chat"]`          | `true`   |

Check `buildOnly` first. If `runAll` is true, schedule every shard of the test project even when the component list is empty. Otherwise use the names to map component shards and keep tests that run independently of component links, including unmarked tests. These fields describe component selection before any finer test filtering.

## Ignore files that cannot affect tests[​](#ignore-files-that-cannot-affect-tests "Direct link to Ignore files that cannot affect tests")

A changed file that no project, component glob or test declaration uses widens selection to the whole repository. Add `ignore` globs for files that can never affect a test, such as documentation, a website or agent instructions. `tunit-impact init` adds `**/*.md` and a glob for each of `docs`, `website`, `.agents`, `.claude`, `.codex`, `.cursor`, `.idea` and `.vscode` that exists. Remove any of them that tests read at run time, such as documentation snippets that a test project loads from disk.

```
{

  "ignore": ["docs/**", "website/**", ".agents/**", "**/*.md"]

}
```

An ignored file only drops out when nothing else claims it. A project input such as a packed `README.md` or a component glob still selects its tests. A `[CoversFiles]` declaration does too, but `list` and `explain` only see it in a cached index, so do not ignore paths that tests declare. Project files, `.props`, `.targets`, `global.json`, `nuget.config` and `tunit.impact.json` are never ignored. Leave CI configuration such as `.github/**` out of `ignore` if a workflow change should run the full suite.

## Declare other links[​](#declare-other-links "Direct link to Declare other links")

| Attribute                                                     | What selects the test                             |
| ------------------------------------------------------------- | ------------------------------------------------- |
| `[CoversProject("src/Orders.Api/Orders.Api.csproj")]`         | A change in the project or its build dependencies |
| `[CoversFiles("contracts/orders/**/*.json")]`                 | A matching repository-relative path               |
| `[Covers<OrderService>]`                                      | A change in the type                              |
| `[Covers(typeof(OrderService), nameof(OrderService.Cancel))]` | A change in any overload of the member            |
| `[CoversResource("orders")]`                                  | A change in an imported Aspire resource           |
| `[AlwaysRun]`                                                 | Every selection, including an empty diff          |

Use these at assembly, class or method scope. The C# analyzer reports `TUnit0078` for invalid paths, empty links and unknown member names. Use `nameof` for member names so the compiler also checks renames.

To reference a project without loading its assembly, generate identifiers from the repository root.

```
tunit-impact generate > tests/Checkout.Tests/ImpactProjects.g.cs
```

Use `[CoversProject<TUnit.Impact.Projects.Orders_Api>]` in the test project. Regenerate after moving projects. The generator reports a collision if two paths would produce the same identifier. Generic project identifiers require a modern .NET target.

## Inspect test selection[​](#inspect-test-selection "Direct link to Inspect test selection")

```
tunit-impact index --project tests/Checkout.Tests/Checkout.Tests.csproj

tunit-impact explain --base origin/main

tunit-impact run --shadow --base origin/main
```

`index` runs test discovery with `--list-tests`, which can execute discovery hooks and data sources. Omit `--project` to index all test projects. Impact stores test IDs and declared links in the Git worktree's private metadata directory under `tunit-impact`. It checks a fingerprint of sources, project files and build imports for the test project and its in-repository project references before reusing the manifest. Refresh the index explicitly if the environment or dynamic test data changes.

`run` automatically discovers candidate projects when it sees link attributes in source. Without an index, `list` and `explain` can include an entire candidate project. Index projects explicitly for generated attributes or links from another assembly. Keep configuration links for dependencies Impact cannot see. Discovery and selection by ID require an Impact-aware TUnit engine on .NET 8 or later.

Shadow mode executes the whole suite, reports failures that would have been skipped and returns a failing exit code if any tests failed. Use it before enabling selection in CI.

## Try method analysis and historical coverage[​](#try-method-analysis-and-historical-coverage "Direct link to Try method analysis and historical coverage")

```
tunit-impact run --semantic --shadow

tunit-impact record --project tests/Checkout.Tests/Checkout.Tests.csproj

tunit-impact explain --coverage

tunit-impact run --coverage --shadow
```

`--semantic` uses Roslyn to follow direct C# method calls transitively. It compares method bodies with the merge base. An edit that it cannot compare keeps every test of the projects that use the file, directly or through a reference. A changed file that a test project cannot use, such as a front-end file that only a component claims, does not affect how Impact judges that project. Impact loads C# compilations through an MSBuild workspace, including generated trees available to the workspace. A test host loads its own project and transitive references. For edits confined to test sources, Impact limits semantic analysis to affected suites and their dependencies. For application edits, repository-wide plans also check suites outside the build plan for additional callers. If a project fails to load or compile, Impact keeps project-level selection for that project and everything that depends on it. NuGet restore warnings do not widen selection. Runtime dispatch, reflection, shared fixtures and dynamic data still warrant full validation.

To select individual tests, `list` and `explain` need an index that matches the current sources. Editing application code makes the index of every dependent test project stale. Run `tunit-impact index` again after the edit. Impact skips semantic analysis for test projects without a current index and prints their names. `run` refreshes the index itself.

For application edits, `--semantic` alone keeps every test with a call it cannot follow, such as a call into a library or an `await`. Most tests that use assertions fall into this group, so expect little narrowing. [`--reachable`](#select-tests-by-what-they-can-run) goes further. Adding `--coverage` can still exclude such a test when a complete, matching recording shows that it does not reach the change. The recording also covers hooks that several tests share, so a session hook that did not run the changed method does not keep the suite. A recorded test that called no application code is excluded too, unless it was skipped or the test project starts processes, containers or Aspire resources, which a recording cannot see into. When a call is the reason, `explain` names the member that contains it. For an edit that it cannot compare, it names the file and why. For shared setup, it gives a general reason.

### Select tests by what they can run[​](#select-tests-by-what-they-can-run "Direct link to Select tests by what they can run")

`--reachable` narrows application edits further. It is experimental and needs `--semantic`.

```
tunit-impact run --semantic --reachable --shadow
```

Impact starts at each test and follows everything the test can run, including hooks, data sources, fixtures and constructors. An interface or virtual call leads only to types that the test creates, or passes to a library as a type argument, `typeof` or attribute. When the test looks up members by reflection or passes on the result of `GetType()`, every member of those types counts, except other tests of a test class: TUnit runs each of those as a test of its own. Code that a module initializer only hands to a library method named `Register…` for a type, such as a TUnit.Mocks factory or the formatter factory that MessagePack generates, counts for the tests that use that type. That includes a library type closed over a type of yours, such as the factory of a mock of `ILogger<Widget>`, which counts for the tests that use `Widget`. A registration for library types only, such as the `List<Guid>` that MessagePack registers for a property of a message type, counts for the tests that ask a library for that type, as a type argument or with `typeof`, and like the registrations that pass the same arguments for a type of yours. Without such a registration, it counts for every test. A method that only returns something chosen by the `Type` it is given counts the same way, branch by branch: the `CreateFormatter` of that MessagePack factory, made of `if (type == typeof(Summary)) return …;` for each type and then `return null;`, runs the branch for `Summary` only for the tests that use `Summary`. Other code in a module initializer counts for every test. When a module initializer only registers code, a change to it counts for the tests that use a type it registers, unless a changed `using` directive can make a registration name another type or a non-registration statement changed. When the change only adds or removes registrations or such branches (preserving the order of surviving statements), only the added or removed registrations' types count as changed, along with any registration whose `[CallerLineNumber]`, `[CallerArgumentExpression]` or `[CallerFilePath]` value the compiler supplies. An object that a static field holds counts as handed over only when creating it runs none of your code, also through the constructor of a library base type or a `params` collection that C# creates for it. A test is skipped only when none of that code changed.

One change can edit application code and its tests. Impact follows both, and selects the tests that can run either edit.

Adding an unused method, property without initializer, event without initializer, or `const` to a class or record counts at member level: only callers that bind to the new member and code that reflects over or serializes the type's members are kept. Adding an instance field or an auto-property with an initializer marks the type's constructors as changed. Changing the declaration of a method in a class, record or struct, such as its parameters, return type, accessibility or `async`, counts for its callers, for calls that can bind to another type now, and for code that reflects over the type. Changing a `virtual`, `abstract`, `override`, `partial` or extension method, its attributes, or a method that no longer implements an interface member still marks the whole type. Editing or adding a member of an interface marks callers of that member (and, for an added interface member, implementers of the interface) without marking classes that only name the interface as a generic base argument (such as `Hub<IClient>`). Structural edits—changing a type's base list, generic parameters, constraints, attributes, or adding fields to a `struct` or `[StructLayout]` type—still mark the whole type as changed.

Compile-time-only analyzer inputs (`AdditionalFiles`, `.editorconfig`, `.globalconfig`, `GlobalAnalyzerConfigFiles`) that are not also runtime inputs (`EmbeddedResource`, `Content`, `None` with `CopyToOutputDirectory`, or declared `[CoversFiles]`) select no tests when no source generator output in the consuming projects differs from the merge base. Embedded `.resx` resource files are compared by `<data>` entry name and value (ignoring comments and entry order), keeping only tests that can reach readers of the changed key (`ResourceManager.GetString`/`GetObject`/`GetStream`, `IStringLocalizer`, or strongly typed `*.Designer.cs` properties) or dynamic-key readers of that neutral resource base name (including culture-specific `.resx` files such as `Messages.fr.resx`).

Changed `using` directives only matter where they change what a name refers to. An added, removed or renamed static member also marks the code that mentions its name, in the projects that can use the file. Unless it is an extension method or a member of an interface, that is only code that can name its type: a file that also mentions the type, or a type derived from it, or that declares a type inside one of those. A generated mock of a library interface that has a member of the same name, or a call such as `progress.Report(…)`, is not marked. A global `using static` directive or global alias for the type marks every file that mentions the name. For a private member, it is only its own type. The assembly attributes of such a file count only when they mention the name themselves. When an edit adds or removes lines, a call below it that leaves out a `[CallerLineNumber]` argument passes another line, so the method that makes the call counts as edited. So does a call that leaves out a `[CallerArgumentExpression]` argument when the text of an argument changed, even if only by spaces or comments. A moved attribute that takes `[CallerLineNumber]`, other than TUnit's own, which only report where a test is, marks the member it is on; on a type or the assembly, it keeps every test of the projects that use the file. An edit of only comments, blank lines or other whitespace changes nothing else, so it selects only the tests that can run such a call, unless a project embeds or copies the file. Moving the closing quotes of a multi-line `$"""` string is not such an edit: it can change the text of the string, so the member that holds it counts as edited. Code that `#if` leaves out is not whitespace: an edit there keeps every test of the projects that use the file. These edits keep every test of the projects that use the file, because they can affect code that names no changed type:

* Global usings, assembly attributes, adding or removing all top-level statements, and files with conditional compilation. `#region`, `#pragma warning` and `#nullable` are fine. Edits to existing top-level statements are compared as the body of `Program.<Main>$`, keeping only tests that can reach the entry point (for example through `WebApplicationFactory<Program>`, `typeof(Program)` or `Assembly.EntryPoint`).
* Removed session, assembly, `BeforeEvery` and `AfterEvery` hooks, and removed module initializers, also behind an alias. Other attributes are fine.
* Removed implicit conversions and Entity Framework type configurations. A removed type, nested or not, whose base type could be such a configuration counts too, and `explain` names it.

A project can also embed or copy a C# file: as `EmbeddedResource`, `Content` or a [declared input](#declare-file-inputs), or as `None` or `Compile` with `CopyToOutputDirectory` or `CopyToPublishDirectory`. Code can then read the text of the file. When such a file changes, even only in a comment, Impact keeps every test of that project and of the projects that reference it. Projects that only compile the file are narrowed as usual. Impact does not see a file that only a build target copies, or that the project copies only as `ContentWithTargetPath`.

Impact does not follow the XML documentation file that the compiler writes, or the line numbers in a stack trace. A comment can change both. A test that reads one of them needs a [declared link](#declare-other-links) to the C# files, such as `[CoversFiles("src/Orders/**/*.cs")]`.

Impact keeps a test when it cannot follow the code and its project depends on the change:

* The code passes an assembly or module to a library outside .NET, or looks up a type by a computed name.
* The code lists the types of an assembly, such as with `Assembly.GetTypes()`, unless the edit only changes method bodies and the test only looks at what it finds, such as names, base types or attributes. Listing the types of referenced assemblies always keeps the test. A body that gains or loses a lambda, a local function, an anonymous type, an array or a `switch` case can change the list, because the compiler writes types for those. So can a body that changes a statement which passes on a method, or a member that can be one. Impact does not see the types that it writes for some `params` spans, or for operations on a `dynamic` value that another file declares.
* The code uses `dynamic`, unless only arguments are dynamic, the methods of that name are yours and not generic, and the result is dropped or gets a static type at once.
* The test starts a process, an Aspire project or a `WebApplicationFactory`.
* The code calls a registration method of a library, an `IServiceCollection` extension that takes no type arguments, and that library or one it references can search assemblies or look up types by name. Impact reads that from the compiled library.
* The code adds MVC or Razor, and the edit removes a type or changes its bases, attributes or modifiers, or your code decides itself what MVC finds, such as with an `IApplicationFeatureProvider` or an `IApplicationModelConvention`. Other edits only count when a controller, page, view component, tag helper or component of the test project or its references can reach them.

A test that starts an application without a project reference to it needs a [declared link](#declare-other-links), as without this option.

An edit to a source generator that the tests build with keeps the whole project. Some generators can depend on types that their output does not name. After an edit outside a method body, Impact runs those on the merge base too, and counts the generated files whose output differs as changed: the types whose declarations differ, and the methods whose bodies differ. When the output cannot be compared that way, such as when it changes an assembly attribute, or leaves out a `[CallerLineNumber]`, `[CallerArgumentExpression]` or `[CallerFilePath]` argument, every type it declares counts as changed. So does a changed file that is not C# and that the project or its references use. An edit that touches static mutable state is judged by `--semantic` alone.

Impact can skip a test that runs the change only through shared state. Examples are an object that another test created and a process-wide event. It can also miss types that a library finds by a naming convention. Use `--shadow` until you trust the selection, and run all tests regularly. With `--reachable`, a [recording](#try-method-analysis-and-historical-coverage) can only add tests to the selection, so it covers some of these cases. When Impact falls back to `--semantic`, `--coverage` can still exclude tests.

### Edit, add or remove tests[​](#edit-add-or-remove-tests "Direct link to Edit, add or remove tests")

With `--semantic`, when a test project uses no other changed file than its own C# files, Impact selects individual tests:

* An edited or added test runs. So does every test whose direct calls reach an edited or added method.
* Removing only ordinary instance tests or unused instance helpers can leave no tests to run. The project is still built, so a removed member that is still in use fails the run. `list --json` and the GitHub matrix mark such a project with `buildOnly`, and `explain` shows `Build check (no affected tests)`.
* Adding or deleting a whole file of tests works the same way for simple test classes. Adding or removing a type with an explicit constructor, field, property, nested type or base list keeps the whole suite selected. For simple classes, Impact also keeps the suite when the current code references the same name. Adding or removing the class can change how a constructor call, type pattern or `typeof` expression binds.

The whole suite still runs when the framework could reach the change without a direct call: a hook, a constructor or initializer of a test class or of a type an attribute names, a data source, a virtual or interface member, a method stored as a delegate, or a member whose name appears in an attribute such as `[DependsOn]`. It also runs when an edited method is in a class with static mutable fields or uses one. Removing a hook, an override or a method from a partial class or a class with a base type keeps project selection too. Removing a static method or an extension method keeps the whole suite because an unchanged call can bind to a different type through `using static` or extension lookup. Impact also keeps the suite when a removed instance method shares a name with an extension used in the current call graph.

A build-only project has no tests to run. `tunit-impact run` builds it. With `dotnet test --impact`, the platform reports exit code 8 for zero tests: check `buildOnly` and build instead, or pass `--ignore-exit-code 8`. Reflection, and dynamic binding in other assemblies, can call test code without a visible call. Keep shadow validation on while you rely on this.

`record` builds and executes the selected projects. It instruments temporary copies of managed application assemblies and associates method calls with the current test. For signed assemblies supply a matching local strong-name key with `--signing-key path/to/key.snk`. Keep keys out of untrusted builds. Native images, assemblies with no matching key and assemblies whose string literals already fill the 16 MB that .NET metadata allows make the recording partial. Partial observations can only add tests. Use `record --incremental` to reuse complete recordings on a clean baseline. Across commits, reuse requires the same fingerprint for the test and its entire build dependency closure, at least one runtime dependency, no unresolved projects and no recorded service signals. Use a fresh recording after changing external services, runtime settings or dynamically supplied inputs. The copied test executable must run with `dotnet`. Tests that rely on their output directory or external files may behave differently. Run this command on a clean baseline before making edits.

Recorded calls and correlated service names can add tests. Only `--coverage` allows prior method hits to narrow project selection, and only with a matching clean baseline and test fingerprint. Observations represent paths taken on that run. Refresh them when runtime behavior changes. The cache can contain test IDs, method names and service addresses, so treat it like test results.

## Aspire, OpenTelemetry and deployments[​](#aspire-opentelemetry-and-deployments "Direct link to Aspire, OpenTelemetry and deployments")

Add these top-level settings to `tunit.impact.json` to import an existing Aspire deployment manifest and name deployment targets.

```
{

  "aspireManifest": "app/manifest.json",

  "deployments": {

    "checkout-stack": ["orders", "payments"]

  }

}
```

Impact reads project resources and resource expressions such as `{orders.bindings.http.url}`. Resource names become component names. During recording, Impact observes .NET activities with service, server or messaging tags. When the TUnit OpenTelemetry receiver is enabled, it can also associate incoming service names with tests using their registered trace IDs. Match service names to components in your configuration.

`tunit-impact deploy --json` lists targets with an active component. Your deployment pipeline controls publishing and deployment.

## Connect services across deployments[​](#connect-services-across-deployments "Direct link to Connect services across deployments")

Use the [version 1 schema](/assets/files/tunit.impact.v1.schema-fe781473df3c2bf469bed0e92bc9dd2e.json) for editor completion. The following configuration enables discovery and pairs a local Compose service with a contract repository and a message destination.

```
{

  "$schema": "https://tunit.dev/tunit.impact.v1.schema.json",

  "version": 1,

  "discoverServices": true,

  "composeFiles": ["compose.yaml"],

  "components": {

    "orders": {

      "repositories": ["shop/contracts"],

      "files": ["migrations/orders/**", "contracts/orders/**"],

      "signals": ["orders.created", "shop.Orders", "/orders/{id}"],

      "tests": ["tests/Checkout.Tests/Checkout.Tests.csproj"]

    }

  }

}
```

Compose service names become components. Impact follows local build contexts, Dockerfiles and `depends_on` edges. A build context at the repository root activates the service for any change, but does not claim files: an unmapped file still forces a full run and `ignore` globs still apply. Supply concrete paths and declare additional dependencies explicitly for interpolated or remote builds. Trigger `tunit-impact run --upstream shop/contracts` when the other repository changes. Supply multiple repository names after the same flag. An unknown upstream forces a full plan.

With `discoverServices` enabled, Impact reads C# in projects referencing `Aspire.Hosting.AppHost`. It follows literal resource names, `AddProject<Projects.Api>`, `AddDotnetProject`, chained database resources, `WithReference` and `WaitFor` calls without starting the AppHost. It also recognizes calls such as `AddRole("api")` when a local function directly returns `builder.AddDotnetProject(name, "../Api/Api.csproj")` with its single parameter as the name and a fixed project path. It looks for signal names in the old and new versions of changed C# files, including queue declarations, database migrations, route mappings and hosted worker registrations. Computed names and custom wrappers can require manual links.

During recording, registered traces can associate tests with HTTP route templates, RPC services and methods, database namespaces and collections, queues, consumer groups and job names. Use `signals` for aliases. Propagate W3C trace context across processes or emit span links back to the test trace. Impact collects linked traces across batches and credits every registered owner, including when a queue consumer reports before the producer. Finish exporting spans before the test host exits. Separate test hosts write distinct files and uncorrelated child identities cannot exclude tests in their parent. Changes to Protobuf services, routes in OpenAPI or Swagger JSON/YAML files and simple SQL table references can add matching recorded tests. These matches are best effort. Keep explicit links for migrations, workers and requests that lose trace context. Impact does not collect raw SQL or request bodies for this matching.

## Roll out selection[​](#roll-out-selection "Direct link to Roll out selection")

Start with `tunit-impact init` in a repository without a configuration. Run `tunit-impact doctor` to check the checkout and built hosts. Choose a policy and use the same flags when inspecting its history.

| Mode           | Behavior                                                                      |
| -------------- | ----------------------------------------------------------------------------- |
| `conservative` | Default. Follow build dependencies, declared links and positive observations. |
| `balanced`     | Also use semantic analysis to find additional tests.                          |
| `aggressive`   | Allow semantic and matching historical method data to exclude tests.          |

`--semantic` and `--coverage` independently opt into narrowing. Validate the exact policy before relying on it.

```
tunit-impact run --mode balanced --shadow --report ../impact.json

tunit-impact history --mode balanced

tunit-impact suggest --mode balanced

tunit-impact explain --why Checkout --mode balanced

tunit-impact watch --base HEAD
```

The versioned report counts each selectable test ID once per target framework. Deferred cases share their parent ID. A failed case marks that ID failed. The report includes selected, total and skipped counts, missed failures, failure recall and total and avoidable test durations. Durations sum test time, so parallel runs can have much shorter wall time. `executionWallMs` measures the host phase, excluding planning, discovery and any separate prebuild. `estimatedAvoidableWallMs` replays the same project durations at the configured concurrency with and without omitted projects. It gives no credit for individual tests skipped inside retained projects. Host contention and scheduling can change actual savings. Recall is null if nothing failed. Review the suggested links against the actual cause of each failure.

Set `minimumVerifiedRuns` to require consecutive complete shadow runs without a missed failure. A miss or incomplete result forces a full selection until validation succeeds again, even with the default threshold of zero. Impact writes an incomplete entry before discovery. Fail-fast termination, cancellation, missing framework receipts or missing outcomes keep it incomplete. Test projects without Impact metadata, such as xUnit or MSTest projects, still run in full but do not count toward completeness. Ordinary skips are distinct from cancellation. While a shadow run is active, selection stays conservative. Overlapping validations are ordered by completion time. The engine and repository tool must be upgraded together.

Set `TUNIT_IMPACT_CACHE` to a dedicated trusted directory to relocate the cache, including default history. Each checkout path has its own subdirectory. Otherwise history defaults to the Git worktree and is separated by configuration, operating system, runtime, policy and project scope. Set `TUNIT_IMPACT_HISTORY` to a dedicated absolute directory outside the checkout to reuse validation across jobs. Restore this directory before selection and save it even on failure. Use a trusted cache scoped to the repository and branch. Archive isolated suites under separate keys to avoid concurrent jobs overwriting one another. A fresh checkout without a restored cache starts with no history. Keep running shadow validation independently of the selection gate.

After `tunit-impact cache`, use `--cache stats`, `--cache clear`, `--cache export --archive ../hits.br` or `--cache import --archive ../hits.br`. Cache commands default to the Debug configuration and read and write only the entries for their configuration and runtime, so pass the same `--configuration` and `--runtime` that planning uses, for example `tunit-impact cache --cache export --archive ../hits.br --configuration Release` and the matching `--cache import`. Import multiple trusted recordings to union positive observations. The archive also includes portable per-project semantic call indexes (`symbols-*.bin`), keyed by repository-relative paths and assembly MVIDs rather than checkout paths or file timestamps, so a base-branch archive can be restored into a fresh CI checkout. To prime the semantic call index on a clean base branch before exporting, run `tunit-impact index --semantic --configuration Release` (both `--semantic` and `--semantic --reachable` share the same persisted index). When caching directly with `actions/cache`, the `symbols-*.bin` files under `<cache>/v2/<variant>/` are checkout-independent and safe to restore across runners, while `spec-*.bin` and `graph-*.bin` are local to a checkout path. Concurrent runs sharing a cache serialize per-project index population through per-project lock files so shared dependencies are indexed once. The archive contains no validation history. Export replaces an existing archive only after compression finishes. Binary entries expire after `retentionDays` (default 30). Clearing entries keeps validation history. Use `--verbose` for graph diagnostics and semantic analysis phase timings (MSBuild evaluation, workspace load, compilation, source generators, binding, and reachability/selection). Option validation errors return 5, analysis errors return 1 and cancellation returns 130. Test runs propagate a failing child exit code.

## Explore and measure[​](#explore-and-measure "Direct link to Explore and measure")

```
tunit-impact explore --project tests/Checkout.Tests/Checkout.Tests.csproj --open

tunit-impact explore --report ../impact.html

tunit-impact benchmark --project tests/Checkout.Tests/Checkout.Tests.csproj
```

The offline explorer filters projects, test IDs and selection reasons. Expand a project to inspect included and excluded tests. A scoped explorer can invoke discovery. Run `index` first for a repository-wide view of per-test choices. The history panel summarizes the last 100 runs, including missed tests and cumulative test durations. In the TUnit repository, VS Code's Run Task menu includes **TUnit Impact: Explore selection** and **TUnit Impact: Watch changes**.

The benchmark measures repository graph evaluation, fresh discovery of the specified test project and semantic indexing of its dependency closure. It emits JSON with times in milliseconds (including `workspaceLoadMs`, `compilationMs`, `generatorMs`, and `bindingMs`) and counts of projects, tests and indexed symbols. Compare `scopedProjects` with the repository total (`projects`). `workspaceLoads` counts MSBuild project or solution opens; warm runs with unchanged project files and restore assets reuse cached per-project design-time specs (`workspaceLoads: 0`) and skip creating compilations or running source generators for unchanged projects. Compare `cacheHits` and `cacheMisses` across two runs in the same checkout. Impact caches a call index per project and tracks each file and its declaration surface in it. A hit reuses the index and binds only files that changed or mention a changed declaration's simple name, falling back to project-level reindexing when it cannot tell which declarations a change affects. Examples include edits to global usings, `extern alias` directives, assembly attributes, operators or conversions, or preprocessor directives, changed compilation options, a changed file with syntax errors, and a file without a recorded declaration surface. `filesIndexed` counts the files that were bound. Discovery runs hooks and data sources. Benchmark results depend on SDKs, hardware and the project's dependency graph.

## CI examples[​](#ci-examples "Direct link to CI examples")

Only evaluate trusted checkouts. MSBuild, analyzers, discovery and tests can execute repository code. Use read-only credentials, fetch full history and keep cache archives outside the checkout. Do not share trusted cache storage with untrusted builds.

These examples assume a committed tool manifest and restored projects. In GitHub Actions, install the SDK selected by TUnit's `global.json` and the target runtime. Pin the action to a reviewed commit before enabling it. Set the action input `parallel` to limit concurrent shadow projects. Shadow outputs include `execution-wall-ms` and `estimated-avoidable-wall-ms`. The action emits `matrix`, `projects`, `all-projects`, `count`, `confidence` and, in shadow mode, `report` and `avoided-test-ms`. Use the `all-projects` JSON array to check whether a library or executable needs a separate job. The `projects` array, `count` and `matrix` cover only test projects. Each matrix entry has `project`, `buildOnly`, `targetFrameworks`, `activeComponents` and `runAll`. Build a `buildOnly` project instead of testing it, and skip downstream matrix jobs when the count is zero. The optional `observations` input points to a restored archive to import and re-export.

```
permissions:

  contents: read

steps:

  - uses: actions/checkout@v7

    with:

      fetch-depth: 0

      persist-credentials: false

  - run: dotnet tool restore

  - uses: thomhurst/TUnit/.github/actions/impact@REVIEWED_COMMIT

    id: impact

    with:

      base: origin/main

      shadow: 'true'
```

For GitLab CI, restore the pinned tool from your manifest.

```
impact:

  variables:

    GIT_DEPTH: "0"

  script:

    - dotnet tool restore

    - dotnet tool run tunit-impact -- run --base "$CI_MERGE_REQUEST_DIFF_BASE_SHA" --shadow --report impact.json

  rules:

    - if: '$CI_PIPELINE_SOURCE == "merge_request_event"'

  artifacts:

    when: always

    paths: [impact.json]
```

For Azure Pipelines, fetch the base and keep reports in the artifact staging directory.

```
steps:

  - checkout: self

    fetchDepth: 0

  - script: dotnet tool restore

  - script: dotnet tool run tunit-impact -- run --base origin/main --shadow --report "$(Build.ArtifactStagingDirectory)/impact.json"

  - publish: $(Build.ArtifactStagingDirectory)

    condition: always()

    artifact: impact
```

## Other outputs[​](#other-outputs "Direct link to Other outputs")

| Command                                                  | Output                                                                               |
| -------------------------------------------------------- | ------------------------------------------------------------------------------------ |
| `tunit-impact list`                                      | Selected project paths, one per line                                                 |
| `tunit-impact list --json`                               | Projects, reasons and indexed test selections                                        |
| `tunit-impact list --format github-matrix`               | GitHub Actions matrix of test projects                                               |
| `tunit-impact list --solution Shop.sln > ../impact.slnf` | Solution filter containing only affected projects in the specified `.sln` or `.slnx` |
| `tunit-impact graph`                                     | JSON project references, components and deployments                                  |
| `tunit-impact graph --html > ../impact.html`             | Offline, searchable graph with clickable inputs and consumers                        |
| `tunit-impact validate`                                  | Configuration and project link checks without test discovery                         |

Each project in `list --json` and each `--format github-matrix` entry includes `targetFrameworks`. For example, when only a central package version with `Condition="'$(TargetFramework)' == 'net10.0'"` changes, a direct consumer can report `["net10.0"]`. Impact checks the package reference in each evaluated target framework. It keeps one entry per project and combines frameworks when multiple versions change.

Treat `["*"]` or a missing field from an older host as **all frameworks**. This covers complex conditions, transitive changes, mixed file edits and full runs. The field helps CI choose framework jobs. It does not change which frameworks `tunit-impact run` executes.

Write generated reports and filters outside the checkout or ignore them in Git. Otherwise the next run will see them as new inputs.

## Limits of the beta[​](#limits-of-the-beta "Direct link to Limits of the beta")

Unmapped paths that `ignore` does not cover widen selection to the repository. A changed project file, or a `.props` or `.targets` file that projects import, selects the projects that evaluate it at the merge base or in the checkout, and their dependents. A build file that no evaluated project imports, such as one imported only under another configuration, and changes to `global.json`, `nuget.config` or `tunit.impact.json` widen selection to the repository. A deleted file selects the projects that listed it as an input at the merge base, and their dependents. If only a component glob matches a deleted file, and the file is not a build file, the deletion activates the component, as an edit does. Any other deletion widens selection to the repository. Impact reads the inputs of the configuration that you select. If a project uses a file only under another configuration and a component also claims that file, editing or deleting it selects only the component. For a pure version edit in `Directory.Packages.props`, Impact can follow direct package consumers and their dependents. It selects every project that imports the file for structural changes, unknown consumers or transitive pinning.

Impact evaluates the current checkout in Debug by default. Use `--configuration Release`, `--runtime linux-x64` or `--workers 2` to control evaluation. A clean `list --base HEAD` primes a baseline graph. On a cache miss, Impact extracts a temporary Git archive of the merge base and evaluates it without switching branches. It combines previous and current project inputs and dependencies. A baseline evaluation failure widens selection to all projects. Repeat the command for each configuration and runtime you ship. A missing baseline, invalid configuration or MSBuild evaluation error fails the command. Treat a failure as a failed check or run your full suite. Keep a full run alongside the beta while evaluating it.
