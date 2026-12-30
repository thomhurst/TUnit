# Build Performance

A TUnit test project usually takes longer to compile than the amount of test code in it suggests. Most of that time is spent compiling code you never wrote: the source generator emits a test registration for every test method, and the compiler has to parse, bind and emit all of it.

Two MSBuild properties can cut a cold test build by more than half. Neither needs a change to your tests, and neither is new. Both trade something away, and one of them is unsafe for Native AOT and trimming, so read [Before you turn anything off](#before-you-turn-anything-off) before you apply them.

## Where the time goes[​](#where-the-time-goes "Direct link to Where the time goes")

Three things happen inside `csc` when a TUnit project builds: your code is compiled, TUnit's source generator runs, and the analyzers run.

**Compiling the generated code is the biggest single cost.** The generator's output is much larger than the input. On a project with twenty test cases, 1.3 KB of test code produces 31.7 KB of generated C# across seven files. On a synthetic project with 5,000 data-driven tests, 1.0 MB of test code produces 9.7 MB of generated C#. Emitting that extra code took the emit phase from 1.2 s to 5.3 s and allocated an extra 575 MB.

**Running the generator itself is smaller than compiling what it produces**, and much of its first-run cost is JIT of the generator assembly plus symbol binding the compiler would have had to do anyway.

**Analyzers are the second cost.** TUnit's own analyzers skip generated code (they opt out of generated-code analysis), so their cost scales with the code you wrote; other analyzers may well analyze the generated code too, depending on how they are configured. On the same 5,000-test project, TUnit's analyzers accounted for 1.0 to 2.4 seconds of CPU time summed across threads, and the .NET analyzers for roughly as much again.

Both costs are paid per project and per build. A solution with ten test projects pays them ten times, and a CI agent with a cold compiler pays the full price on every run.

## The two properties[​](#the-two-properties "Direct link to The two properties")

### `EnableTUnitSourceGeneration`[​](#enabletunitsourcegeneration "Direct link to enabletunitsourcegeneration")

This is TUnit's own property and it defaults to `true`. Setting it to `false` removes `TUnit.Core.SourceGenerator` from the compilation entirely, so no test registrations are generated and the compiler has nothing extra to compile. The removal happens after the SDK resolves package analyzers, which means it applies to IDE design-time builds as well as command-line builds.

```
<PropertyGroup>

    <EnableTUnitSourceGeneration>false</EnableTUnitSourceGeneration>

</PropertyGroup>
```

At run time the engine notices that no generated registrations were made and falls back to reflection-based discovery on its own. You do not also need `[assembly: ReflectionMode]` for this; the property on its own is enough — with one exception. The fallback is process-wide: if any other assembly loaded into the test process was built with TUnit source generation enabled (a shared test library, for example), its registrations make the engine select source-generated mode for the run, and a project that disabled generation contributes no tests to it. In a mixed setup, either set the property for every project that references TUnit, or select reflection mode explicitly with `[assembly: ReflectionMode]`, `--reflection` or `TUNIT_EXECUTION_MODE`. See [Engine Modes](/docs/execution/engine-modes.md) for the other ways to select a mode and for cases, such as bUnit, where reflection mode is wanted for its own sake.

What it costs you:

* **Native AOT and trimming stop working.** This is the important one; see below.
* Discovery moves to startup. Reflection discovery is slower than reading generated registrations, so some of what you save in the build comes back in the test run.
* You lose the compile-time work the generator does. Problems that would have surfaced as generated code failing to compile now surface when the tests run.

TUnit's analyzers are unaffected and still run.

The two modes are meant to discover the same tests, and TUnit tests them against each other for exactly that. Confirm it for your own suite once with `dotnet run --project <your test project> -- --list-tests`, built each way: the names, the count and the data-driven expansion should match.

### `RunAnalyzers`[​](#runanalyzers "Direct link to runanalyzers")

This one is **not a TUnit property**. It belongs to the Roslyn MSBuild targets that ship with the .NET SDK, and TUnit has no control over what it does.

```
<PropertyGroup>

    <RunAnalyzers>false</RunAnalyzers>

</PropertyGroup>
```

Setting it to `false` makes the SDK pass `SkipAnalyzers` to the compiler, which disables **every** analyzer in the compilation. That is TUnit's analyzers, the .NET analyzers that come with the SDK, and any third-party analyzers you reference. It does not disable source generators: generators still run and still produce the same output, so the two properties are independent and can be used separately or together.

Compiler diagnostics are not affected. Your code still has to compile.

What it costs you: `TUnit.Analyzers` alone contains more than fifty rules, most of them error severity, and they exist because the mistakes they catch are easy to make and hard to spot. For example, putting `[Matrix]` values on parameters without a `[MatrixDataSource]` attribute on the method is reported as `TUnit0049`, an error. With `RunAnalyzers=false` that project compiles cleanly — and the test method is then discovered as a single case instead of the four it was meant to produce, and fails when it runs.

If you only want analyzers off for explicit builds while keeping them in the IDE, use `RunAnalyzersDuringBuild` instead. It leaves design-time builds alone.

## Before you turn anything off[​](#before-you-turn-anything-off "Direct link to Before you turn anything off")

### Never set `EnableTUnitSourceGeneration=false` for Native AOT or trimming[​](#never-set-enabletunitsourcegenerationfalse-for-native-aot-or-trimming "Direct link to never-set-enabletunitsourcegenerationfalse-for-native-aot-or-trimming")

On a runtime without dynamic code support, TUnit always selects source-generated mode — there is no reflection fallback available, because reflection is what AOT removes. If the assembly was built without source generation, there are no registrations to find.

Nothing in the build stops you from combining these. There is no MSBuild guard and no warning. What you get instead is a run that discovers nothing:

```
Test discovery summary: found 0 test(s) - MyTests.dll (net10.0|x64)
```

The process exits with code 8, the testing platform's "no tests ran" code, so a correctly configured pipeline fails rather than passing silently — but the failure does not point at the property that caused it.

Trimming is the same problem by a different route. Reflection discovery needs type and member metadata that the trimmer is free to remove, and it is the source-generated path that is annotated to survive trimming. Keep source generation enabled for `PublishTrimmed` as well as `PublishAot`.

Two things make this safe to live with:

* Condition the property so it cannot reach an AOT or trimmed job, as in the example below.
* Pass `--minimum-expected-tests` in CI. A suite that suddenly discovers zero tests then fails for a reason you can read.

### Analyzers you skip in CI have to run somewhere[​](#analyzers-you-skip-in-ci-have-to-run-somewhere "Direct link to Analyzers you skip in CI have to run somewhere")

If CI is the only place a full build happens, `RunAnalyzers=false` means those rules never run at all, and a test that silently does the wrong thing can reach `main`. Before you turn them off, make sure one of these is true:

* Developers build locally with analyzers enabled, and would see the diagnostic before pushing. `RunAnalyzersDuringBuild=false` keeps the IDE experience intact and is the safer choice if this is your situation.
* A separate CI job builds with analyzers enabled. It does not have to block the test run; it only has to exist and be required before merge.

Turning analyzers off in CI and nowhere running them is the one combination worth avoiding.

### Keep the properties on the test step too[​](#keep-the-properties-on-the-test-step-too "Direct link to Keep the properties on the test step too")

If you build with these properties and then run `dotnet test` without `--no-build`, MSBuild rebuilds with the default properties and you pay the cost you were trying to avoid — and, worse, test and build no longer agree on which discovery mode the assembly was built for. Build once, then run the tests with `--no-build --no-restore`.

## A worked example[​](#a-worked-example "Direct link to A worked example")

Scoping this to CI and to test projects keeps local and IDE builds exactly as they are. Put it in a `Directory.Build.targets` at the root of your repository:

```
<Project>



  <!--

    Faster test builds on CI only. Local and IDE builds keep source generation

    and all analyzers, so developers still see TUnit's diagnostics while typing.

  -->

  <PropertyGroup Condition="'$(GITHUB_ACTIONS)' == 'true' and '$(IsTestProject)' == 'true'">

    <RunAnalyzers>false</RunAnalyzers>



    <!-- Reflection discovery cannot work under Native AOT or trimming. -->

    <EnableTUnitSourceGeneration Condition="'$(PublishAot)' != 'true' and '$(PublishTrimmed)' != 'true'">false</EnableTUnitSourceGeneration>

  </PropertyGroup>



</Project>
```

It has to be `Directory.Build.targets`, not `Directory.Build.props`. `IsTestProject` is set by the test SDK, which is imported after `Directory.Build.props` is evaluated, so the same condition in a `.props` file is always false and the whole block silently does nothing. `Directory.Build.targets` is imported late enough to see it, and still early enough for both properties to take effect.

`GITHUB_ACTIONS` is an environment variable, which MSBuild exposes as a property. Substitute your provider's equivalent — `TF_BUILD` on Azure Pipelines, `CI` on many others.

The build and test steps then look like this:

```
dotnet restore

dotnet build -c Release --no-restore

dotnet test -c Release --no-build --no-restore -- --minimum-expected-tests 1
```

If any job in your pipeline publishes the tests with Native AOT or trimming, that job must not inherit the property. The condition above handles the common case where `PublishAot` is set in the project file; if you pass it on the command line to a publish step only, set `EnableTUnitSourceGeneration=true` explicitly on that step.

## The measured numbers[​](#the-measured-numbers "Direct link to The measured numbers")

Full cold builds, minimum of three runs, with `--no-incremental` and `UseSharedCompilation=false` so that every build starts without a warm compiler server, as on a fresh CI agent.

| 5,000 tests                            | TUnit plain | TUnit data-driven |
| -------------------------------------- | ----------- | ----------------- |
| default                                | 9.95 s      | 16.7 s            |
| `-p:RunAnalyzers=false`                | 7.5 s       | 12.9 s            |
| `-p:EnableTUnitSourceGeneration=false` | 6.3 s       | 9.3 s             |
| both                                   | 4.3 s       | 5.5 s             |

"Plain" is 5,000 `[Test]` methods without parameters; "data-driven" is 5,000 methods with three `[Arguments]` rows each. Both are synthetic projects generated for the measurement, 25 tests per class, with test bodies that do nothing.

Treat these as the shape of the effect, not as a prediction for your suite. They were measured on one Linux machine with 2 vCPU, and absolute times on that machine varied by 10 to 20 percent between rounds. How much you save depends on how many tests you have, how much data-driven expansion they do, and how much non-test code is in the same project. A project with a hundred tests has little to gain here; a project with thousands of data-driven cases has a lot.

Measure your own build before and after. Two cold builds are enough to tell whether this is worth the conditions attached to it.

## Other things that help[​](#other-things-that-help "Direct link to Other things that help")

* **Separate test projects from the code under test.** Only the test project pays the generation cost, so a large project with a handful of tests mixed in pays it on all of its code.
* **Build once, test many.** `dotnet build` followed by `dotnet test --no-build` avoids rebuilding per test step when you shard or split a run.
* **Keep an eye on how much the generator has to emit per test method.** Each `[Arguments]` attribute is compiled into the registration for its method, so a method with many rows costs more to build than one with few. Data sources that expand at run time, such as `[MatrixDataSource]` and `[MethodDataSource]`, emit one registration however many cases they produce, so switching between the two styles trades build time against run-time expansion rather than simply reducing work.

For making the tests themselves run faster once they are built, see [Performance Best Practices](/docs/guides/performance.md).
