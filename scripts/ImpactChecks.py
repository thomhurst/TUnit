"""Run Impact mutation checks or report cold and warm graph and semantic timings in isolated Git repos."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import hashlib
import json
import os
import shutil
import subprocess
import tempfile
import time
import uuid
from pathlib import Path
from unittest.mock import patch
from xml.sax.saxutils import escape, quoteattr

ROOT = Path(__file__).resolve().parents[1]
HOST: Path


def run(directory, *args, expected=0):
    result = subprocess.run(args, cwd=directory, capture_output=True, text=True, encoding="utf-8", errors="replace")
    if result.returncode not in (expected if isinstance(expected, tuple) else (expected,)):
        raise RuntimeError(f"{args} exited {result.returncode}, expected {expected}\n{result.stdout}\n{result.stderr}")
    return result.stdout


def commit(repo):
    run(repo, "git", "init", "-q")
    run(repo, "git", "config", "--local", "user.name", "Impact")
    run(repo, "git", "config", "--local", "user.email", "test@example.invalid")
    run(repo, "git", "add", ".")
    run(repo, "git", "commit", "-qm", "baseline")


def project(repo, index):
    directory = repo / str(index)
    directory.mkdir()
    reference = (f'<ItemGroup><ProjectReference Include="../{index-1}/P{index-1}.csproj"/></ItemGroup>'
                 if index else "")
    (directory / f"P{index}.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework>'
        f'</PropertyGroup>{reference}</Project>')
    (directory / "A.cs").write_text(f"public static class A{index} {{ public static int Value() => 1; }}")


def build_host(temp):
    # A unique version prevents NuGet reusing a package from a previous run.
    version = "1.0.0-check." + uuid.uuid4().hex
    feed = temp / "feed"
    run(ROOT, "dotnet", "pack", "src/TUnit.Impact", "-c", "Release", "-o", str(feed),
        f"-p:PackageVersion={version}")
    host = temp / "host"
    host.mkdir()
    for file in ("global.json", "Directory.Packages.props"):
        shutil.copy(ROOT / file, host)
    project_file = host / "Host.csproj"
    project_file.write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
        <PropertyGroup>
          <TargetFrameworks>net10.0</TargetFrameworks>
          <RestoreAdditionalProjectSources>{escape(feed.as_posix())}</RestoreAdditionalProjectSources>
          <ImplicitUsings>enable</ImplicitUsings>
        </PropertyGroup>
        <ItemGroup><PackageReference Include="TUnit.Impact" VersionOverride="{version}-beta" /></ItemGroup>
        <Import Project={quoteattr(str(ROOT / "eng/TestProject.props"))}/>
        <Import Project={quoteattr(str(ROOT / "eng/TestProject.targets"))}/>
        </Project>""")
    (host / "Guard.cs").write_text('public class Guard { [Test] public void MustNotRun() => throw new Exception(); }')
    run(host, "dotnet", "build", str(project_file), "-c", "Release")
    dll = host / "bin/Release/net10.0/Host.dll"
    help_text = run(host, "dotnet", str(dll), "impact", "--help")
    if "--action" not in help_text or "--cache" not in help_text:
        raise RuntimeError(f"Missing Impact tool options: {help_text}")
    run(host, "dotnet", str(dll), "impact", "--action", "select", expected=5)
    run(host, "dotnet", str(dll), "impact", "--action", "benchmark", expected=5)
    run(host, "dotnet", str(dll), "impact", "--action", "cache", "--cache", "import", expected=5)
    return dll, feed, version


def impact(repo, action, *args, expected=0):
    return run(repo, "dotnet", str(HOST), "impact", "--action", action, *args, "--base", "HEAD", expected=expected)


def standalone_cli(temp, feed, version):
    run(ROOT, "dotnet", "pack", "src/TUnit.Impact.Cli", "-c", "Release", "-o", str(feed),
        f"-p:PackageVersion={version}")
    tools = temp / "tools"
    run(temp, "dotnet", "tool", "install", "TUnit.Impact.Cli", "--tool-path", str(tools),
        "--source", str(feed), "--version", version + "-beta")
    cli = str(tools / ("tunit-impact.exe" if os.name == "nt" else "tunit-impact"))
    repo = temp / "standalone"
    repo.mkdir()
    for file in ("global.json", "Directory.Packages.props"):
        shutil.copy(ROOT / file, repo)
    (repo / ".gitignore").write_text("bin/\nobj/\nTestResults/\n")
    for name in ("Changed", "Unrelated"):
        directory = repo / name
        directory.mkdir()
        shutil.copy(temp / "host/Host.csproj", directory / f"{name}.csproj")
        (directory / "Tests.cs").write_text("public class Tests { [Test] public void Pass() { } }")
        run(repo, "dotnet", "restore", str(directory / f"{name}.csproj"))
    commit(repo)

    run(repo, cli, "select", expected=5)
    run(repo, cli, "run", "--action", "list", expected=5)
    run(repo, cli, "run", "--parallel", "0", expected=5)
    run(repo, cli, "run", "--base", expected=5)
    run(repo, cli, "run", "--shadow", "--treenode-filter", "/*/*/*/*", expected=5)
    run(repo, cli, "run", "--base", "HEAD")
    (repo / "Changed/Tests.cs").write_text("public class Tests { [Test] public void Edited() { } }")
    plan = json.loads(run(repo, cli, "list", "--base", "HEAD", "--json"))
    if [item["project"] for item in plan] != ["Changed/Changed.csproj"]:
        raise RuntimeError(f"Wrong standalone selection: {plan}")
    if os.name == "posix":
        native = temp / "native"
        run(ROOT, "dotnet", "publish", "src/TUnit.Impact.Cli", "-c", "Release", "-f", "net10.0",
            "--use-current-runtime", "-p:PublishAot=true", "-o", str(native))
        native_plan = run(repo, str(native / "TUnit.Impact.Cli"), "list", "--base", "HEAD", "--json")
        if json.loads(native_plan) != plan:
            raise RuntimeError(f"Native launcher returned a different plan: {native_plan}")
    if list(repo.glob("*/bin/**/*.dll")):
        raise RuntimeError("Empty run or list built a project before selection")
    run(repo, cli, "run", "--base", "HEAD")
    if not list(repo.glob("Changed/bin/**/Changed.dll")) or list(repo.glob("Unrelated/bin/**/*.dll")):
        raise RuntimeError("Standalone run must build only the changed project")
    (repo / "Changed/Tests.cs").write_text("public class Tests { [Test] public void Fail() => throw new Exception(); }")
    run(repo, cli, "run", "--base", "HEAD", expected=2)
    print("Verified standalone Impact selection before build.", flush=True)


def benchmark_leaf(temp, size=70):
    # Use the packaged host with two transitive dependencies and unrelated test projects.
    repo = temp / "leaf"
    repo.mkdir()
    for file in ("global.json", "Directory.Packages.props"):
        shutil.copy(ROOT / file, repo)
    (repo / ".gitignore").write_text("bin/\nobj/\nTestResults/\n")
    project(repo, 0)
    project(repo, 1)
    leaf = repo / "Leaf"
    leaf.mkdir()
    template = (temp / "host/Host.csproj").read_text()
    (leaf / "Leaf.csproj").write_text(template.replace("</Project>",
        '<ItemGroup><ProjectReference Include="../1/P1.csproj"/></ItemGroup></Project>'))
    code = leaf / "Leaf.cs"
    code.write_text("""public class LeafTests
{
    [Test] public void Edited() { var value = A1.Value(); Console.WriteLine(value); }
    [Test] public void Unchanged() { }
}
""")
    for i in range(3, size):
        other = repo / str(i)
        other.mkdir()
        (other / f"Other{i}.csproj").write_text(
            '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework>'
            '<IsTestProject>true</IsTestProject></PropertyGroup></Project>')
    commit(repo)
    run(repo, "dotnet", "build", "Leaf/Leaf.csproj", "-c", "Release")
    code.write_text(code.read_text().replace("var value", "int value"))
    for trial, extra in [("project", []), ("cold", ["--impact-semantic"]), ("warm", ["--impact-semantic"])]:
        start = time.perf_counter()
        with patch.dict(os.environ, TUNIT_IMPACT_CACHE=str(temp / ("project" if not extra else "semantic"))):
            result = run(repo, "dotnet", "Leaf/bin/Release/net10.0/Leaf.dll", "--impact", "--base", "HEAD",
                         "--list-tests", "--impact-explain", *extra)
        duration = time.perf_counter() - start
        if not extra:
            expected = ["Impact selected 2 of 2"]
        else:
            expected = [f"3 of {size} projects in scope", "Impact selected 1 of 2", ".Edited."]
            if trial == "cold":
                expected.extend(["workspace loads 1", "cache hits 0, cache misses 3"])
            else:
                expected.extend(["workspace loads 0", "cache hits 3, cache misses 0"])
        if any(text not in result for text in expected) or (extra and ".Unchanged." in result):
            raise RuntimeError(f"Unexpected {trial} leaf selection: {result}")
        progress = [line for line in result.splitlines() if "Impact semantic analysis" in line]
        print(json.dumps(dict(projects=size, leaf=trial, seconds=duration, progress=progress)), flush=True)

    # An application edit keeps every suite eligible for repository-wide analysis.
    # Native discovery must still limit the workspace to the calling host.
    run(repo, "git", "restore", "Leaf/Leaf.cs")
    library = repo / "1/A.cs"
    library.write_text(library.read_text().replace("=> 1;", "=> 2;"))
    result = run(repo, "dotnet", "Leaf/bin/Release/net10.0/Leaf.dll", "--impact", "--base", "HEAD",
                 "--list-tests", "--impact-explain", "--impact-semantic")
    if f"3 of {size} projects in scope" not in result or ".Edited." not in result:
        raise RuntimeError(f"Unexpected native workspace for library edit: {result}")


def component_plan(temp):
    repo = temp / "component-plan"
    repo.mkdir()
    shutil.copy(ROOT / "global.json", repo)
    project(repo, 0)
    project(repo, 1)
    suite = "0/P0.csproj"
    (repo / "tunit.impact.json").write_text(json.dumps({"components": {
        "Shell": {"fallbackFiles": ["web/**"], "tests": [suite]},
        "Chat": {"files": ["web/chat/**"], "tests": [suite]}}}))
    (repo / "web/chat").mkdir(parents=True)
    chat = repo / "web/chat/message.ts"
    chat.write_text("initial")
    commit(repo)

    def action():
        output = temp / "plan-output"
        output.write_text("")
        with patch.dict(os.environ, IMPACT_HOST=str(HOST), IMPACT_BASE="HEAD", IMPACT_MODE="conservative",
                        IMPACT_SHADOW="false", RUNNER_TEMP=str(temp), GITHUB_OUTPUT=str(output),
                        GITHUB_STEP_SUMMARY=str(temp / "summary")):
            run(repo, "pwsh", "-File", str(ROOT / ".github/actions/impact/Invoke-Impact.ps1"))
        return {key: json.loads(value) for key, value in
                (line.split("=", 1) for line in output.read_text().splitlines())}

    source = repo / "1/A.cs"
    source.write_text(source.read_text().replace("=> 1;", "=> 2;"))
    plan = action()
    if (plan["all-projects"] != ["1/P1.csproj"] or plan["projects"] or plan["count"] != 0
            or plan["matrix"]["include"]):
        raise RuntimeError(plan)

    chat.write_text("changed")
    entry = {"project": suite, "buildOnly": False, "activeComponents": ["Chat"], "runAll": False, "targetFrameworks": ["*"]}
    plan = action()
    if (plan["matrix"]["include"] != [entry] or plan["projects"] != [suite] or plan["count"] != 1
            or plan["all-projects"] != [suite, "1/P1.csproj"]):
        raise RuntimeError(plan)
    (repo / "web/router.ts").write_text("shared")
    entry["activeComponents"].append("Shell")
    for run_all in (False, True):
        if run_all:
            (repo / "0/A.cs").write_text("public class Changed {}")
        entry["runAll"] = run_all
        matrix = json.loads(impact(repo, "list", "--format", "github-matrix"))
        rows = json.loads(impact(repo, "list", "--json"))
        if matrix["include"] != [entry] or {key: rows[0][key] for key in entry} != entry:
            raise RuntimeError((matrix, rows))

    config = repo / "tunit.impact.json"
    data = json.loads(config.read_text())
    data["components"]["Chat"]["fallbackFiles"] = ["web/chat/**"]
    config.write_text(json.dumps(data))
    validation = impact(repo, "validate")
    if "component 'Chat' lists 'web/chat/**' in both files and fallbackFiles" not in validation:
        raise RuntimeError(validation)


def benchmark(temp):
    benchmark_leaf(temp)
    for size, target in [(10, .25), (100, 1), (500, 3), (1000, 5)]:
        repo = temp / str(size)
        repo.mkdir()
        shutil.copy(ROOT / "global.json", repo)
        for index in range(size):
            project(repo, index)
        commit(repo)
        (repo / "0/A.cs").write_text("public static class A0 { public static int Value() => 2; }")
        for trial in ("cold", "warm"):
            start = time.perf_counter()
            paths = impact(repo, "list").splitlines()
            duration = time.perf_counter() - start
            if set(paths) != {f"{i}/P{i}.csproj" for i in range(size)}:
                raise RuntimeError(f"Invalid {trial} plan for {size} projects")
            print(json.dumps(dict(projects=size, trial=trial, seconds=duration, warmTarget=target)), flush=True)


def package_frameworks(temp):
    repo = temp / "package-frameworks"
    repo.mkdir()
    shutil.copy(ROOT / "global.json", repo)
    props = repo / "Directory.Packages.props"
    baseline = """<Project>
      <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>
      <ItemGroup>
        <PackageVersion Include="A" Version="1.0.0" Condition="'$(TargetFramework)' == 'NET10.0'" />
        <PackageVersion Include="A" Version="2.0.0" Condition="'$(TargetFramework)' == 'net11.0'" />
        <PackageVersion Include="B" Version="3.0.0" Condition="'$(Configuration)' == 'Debug'" />
      </ItemGroup>
    </Project>"""
    props.write_text(baseline)
    for name, items in [("Direct", '<PackageReference Include="A"/><PackageReference Include="B"/>'),
                        ("Indirect", '<ProjectReference Include="../Direct/Direct.csproj"/>')]:
        (repo / name).mkdir()
        (repo / name / f"{name}.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup><TargetFrameworks>net10.0;net11.0</TargetFrameworks><IsTestProject>true</IsTestProject></PropertyGroup>
          <ItemGroup>{items}</ItemGroup>
        </Project>""")
    commit(repo)
    changed = baseline.replace("1.0.0", "1.0.1")
    for contents, direct in [(changed, ["net10.0"]), (changed.replace("2.0.0", "2.0.1"), ["net10.0", "net11.0"]),
                             (changed.replace("3.0.0", "3.0.1"), ["*"])]:
        props.write_text(contents)
        for rows in [json.loads(impact(repo, "list", "--json")),
                     json.loads(impact(repo, "list", "--format", "github-matrix"))["include"]]:
            if {row["project"]: row["targetFrameworks"] for row in rows} != {
                    "Direct/Direct.csproj": direct, "Indirect/Indirect.csproj": ["*"]}:
                raise RuntimeError(f"Wrong framework scope for {contents}: {rows}")


def native_registration(host):
    # Evaluate the restored package without requiring a native compiler on every CI runner.
    publish = "-p:_IsPublishing=true"
    for options, enabled in [
        ((), True),  # Managed build of a project that sets PublishAot.
        ((publish,), False),
        ((publish, "-p:TUnitImpactEnableNative=true"), True),
    ]:
        items = json.loads(run(host, "dotnet", "msbuild", "-p:PublishAot=true", *options,
                               "-getItem:TestingPlatformBuilderHook,None"))["Items"]
        hook = any(item.get("TypeFullName") == "TUnit.Impact.TestingPlatformBuilderHook"
                   for item in items["TestingPlatformBuilderHook"])
        worker = any(item["Filename"] == "TUnit.Impact.Analysis" and item["Extension"] == ".dll"
                     for item in items["None"])
        if hook != enabled or worker != enabled:
            raise RuntimeError(f"Unexpected Native AOT registration for {options}: hook={hook}, worker={worker}")


def native_publish(temp, feed, version):
    if os.name != "posix":
        return  # Match the native launcher check in standalone_cli.

    host = temp / "native-host"
    host.mkdir()
    shutil.copy(ROOT / "global.json", host)
    (host / "Example.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
        <PropertyGroup>
          <TargetFramework>net11.0</TargetFramework>
          <OutputType>Exe</OutputType>
          <PublishAot>true</PublishAot>
          <RestoreAdditionalProjectSources>{escape(feed.as_posix())}</RestoreAdditionalProjectSources>
        </PropertyGroup>
        <ItemGroup>
          <PackageReference Include="TUnit" Version="1.94.0" />
          <PackageReference Include="TUnit.Impact" Version="{version}-beta" />
        </ItemGroup>
        </Project>""")
    (host / "Tests.cs").write_text("public class Tests { [Test] public void Smoke() { } }")
    rid = run(host, "dotnet", "msbuild", "-getProperty:NETCoreSdkRuntimeIdentifier").strip()

    def check(directory, enabled):
        exe = str(directory / "Example")
        help_text = run(host, exe, "--help")
        worker = directory / "TUnit.Impact" / "TUnit.Impact.Analysis.dll"
        if ("--impact" in help_text) != enabled or worker.is_file() != enabled:
            raise RuntimeError(f"Unexpected Impact registration in {directory}, worker={worker.is_file()}: {help_text}")
        tests = run(host, exe, "--list-tests")
        if "Smoke" not in tests:
            raise RuntimeError(f"Missing native smoke test in {directory}: {tests}")

    run(host, "dotnet", "build", "-c", "Release", "-r", rid)
    check(host / "bin/Release/net11.0" / rid, True)
    run(host, "dotnet", "publish", "-c", "Release", "-r", rid, "--no-build", "-o", "bin/reused")
    check(host / "bin/reused", False)
    for name, enabled in [("direct", False), ("opt-in", True)]:
        run(host, "dotnet", "msbuild", "-t:Publish", "-p:Configuration=Release", f"-p:RuntimeIdentifier={rid}",
            f"-p:PublishDir=bin/{name}/", f"-p:TUnitImpactEnableNative={str(enabled).lower()}")
        check(host / "bin" / name, enabled)


def semantic_release(temp, feed, version):
    repo = temp / "semantic-release"
    repo.mkdir()
    shutil.copy(ROOT / "global.json", repo)
    (repo / ".gitignore").write_text("bin/\nobj/\nTestResults/\n")
    (repo / "Example.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
        <PropertyGroup>
          <TargetFramework>net11.0</TargetFramework>
          <OutputType>Exe</OutputType>
          <IsTestProject>true</IsTestProject>
          <Nullable>enable</Nullable>
          <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
          <RestoreAdditionalProjectSources>{escape(feed.as_posix())}</RestoreAdditionalProjectSources>
        </PropertyGroup>
        <ItemGroup>
          <PackageReference Include="TUnit" Version="1.94.0" />
          <PackageReference Include="TUnit.Impact" Version="{version}-beta" />
          <PackageReference Include="Microsoft.EntityFrameworkCore" Version="11.0.1" />
        </ItemGroup>
        </Project>""")
    generated = """
using System.Text.RegularExpressions;
public static partial class Patterns
{
#if DEBUG
#error Expected the host's Release configuration
#endif
    [GeneratedRegex("test")] public static partial Regex Pattern();
}
"""
    context = """
using Microsoft.EntityFrameworkCore;
public class Row { public int Id { get; set; } }
public class ExampleContext : DbContext
{
    public DbSet<Row> Rows { get; set; }
}
"""
    namesake = "file static class LocalExtensions { public static void Print(this int value) { } }"
    source = repo / "Example.cs"
    baseline = """
using System;
using TUnit.Core;
public static class PublicExtensions
{
    public static void Print(this string value) => Console.WriteLine(value);
}
public class Cases
{
    static void Invoke(Action action) => action();
    [Test] public void Edited() { Console.WriteLine(1); }
    [Test] public void Other() { Invoke("text".Print); }
}
"""
    edited = baseline.replace("WriteLine(1)", "WriteLine(3)")
    host = ("dotnet", "bin/Release/net11.0/Example.dll", "--impact", "--base", "HEAD",
            "--impact-semantic", "--impact-explain", "--list-tests")
    for case, code in [("generated regex", generated), ("file-local extension", namesake), ("DbSet", context)]:
        (repo / "Extra.cs").write_text(code)
        source.write_text(baseline)
        commit(repo)
        source.write_text(edited)
        run(repo, "dotnet", "build", "-c", "Release")
        result = run(repo, *host)
        if "Impact selected 1 of 2" not in result or ".Edited." not in result or ".Other." in result:
            raise RuntimeError(f"Expected only the edited test with {case}: {result}")

    native_registration(repo)
    # Keep the same host and introduce an unsuppressed nullable warning alongside the suppressed one.
    source.write_text(edited.replace("WriteLine(3)", "WriteLine(((string?)null).Length)"))
    result = run(repo, *host)
    if "Impact selected 2 of 2" not in result:
        raise RuntimeError(f"Expected conservative selection for a real compilation error: {result}")


def build_variants(temp, feed, version):
    repo = (temp / "variants").resolve()
    repo.mkdir()
    for file in ("global.json", "Directory.Packages.props"):
        shutil.copy(ROOT / file, repo)
    (repo / ".gitignore").write_text("bin/\nobj/\nTestResults/\n")
    project(repo, 0)
    project(repo, 1)
    names = repo / "0/A.cs"
    names.write_text('public static class Names { public const string Service = "old"; }')
    tests = repo / "Tests"
    tests.mkdir()
    imports = "".join(f'<Import Project={quoteattr(str(ROOT / "eng" / file))}/>'
                      for file in ["TestProject.props", "TestProject.targets"])
    csproj = tests / "Tests.csproj"
    csproj.write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
        <PropertyGroup>
          <TargetFrameworks>net10.0;net10.0-windows</TargetFrameworks>
          <EnableWindowsTargeting>true</EnableWindowsTargeting>
          <RestoreAdditionalProjectSources>{escape(feed.as_posix())}</RestoreAdditionalProjectSources>
          <DefineConstants Condition="'$(ImpactAlwaysRun)' == 'true'">$(DefineConstants);IMPACT_ALWAYS</DefineConstants>
          <ImplicitUsings>enable</ImplicitUsings>
        </PropertyGroup>
        <ItemGroup>
          <PackageReference Include="TUnit.Impact" VersionOverride="{version}-beta"
            Condition="'$(WithoutImpact)' != 'true'" />
          <ProjectReference Include="../0/P0.csproj" />
          <ProjectReference Include="../1/P1.csproj"
            Condition="'$(Configuration)' == 'Release' and '$(RuntimeIdentifier)' != ''" />
        </ItemGroup>
        {imports}</Project>""")
    (tests / "Tests.cs").write_text("""
#pragma warning disable TUNITEXP002
public class Checks
{
    [Test, CoversComponent(Names.Service)] public void Linked() { }
#if IMPACT_ALWAYS
    [AlwaysRun]
#endif
    [Test] public void Conditional()
    {
        if (Environment.GetEnvironmentVariable("IMPACT_MARKER") is { } marker)
            File.WriteAllText(marker, "ran");
        if (Environment.GetEnvironmentVariable("IMPACT_FAIL_CONDITIONAL") == "true")
            throw new InvalidOperationException("Expected shadow failure");
    }
}
""")
    marker = temp / "ran.txt"
    (repo / "tunit.impact.json").write_text(json.dumps({"components": {
        "old": {"files": ["old/**"]}, "new": {"projects": ["1/P1.csproj"]}}}))
    commit(repo)
    # Invoke the host directly so SDK help cannot hide an incorrectly registered extension.
    host_help = ("dotnet", "run", "--project", str(csproj), "-f", "net10.0")
    options = ("--impact", "--base", "--impact-explain", "--impact-shadow", "--impact-semantic",
               "--impact-plan", "--impact-export")
    plain = run(repo, *host_help, "-p:WithoutImpact=true", "--", "--help")
    if "--reflection" not in plain or any(option in plain for option in options):
        raise RuntimeError(f"Unexpected TUnit options without the Impact package: {plain}")
    enabled = run(repo, *host_help, "--", "--help")
    if not all(option in enabled for option in options):
        raise RuntimeError(f"Missing Impact options with the package installed: {enabled}")

    # Only an environment property changes. The same source now declares AlwaysRun.
    with patch.dict(os.environ, ImpactAlwaysRun="false"):
        impact(repo, "index")
    with patch.dict(os.environ, ImpactAlwaysRun="true"):
        plan = impact(repo, "run")
        if "Tests/Tests.csproj" not in plan:
            raise RuntimeError(f"Reused discovery after changing DefineConstants: {plan}")
    impact(repo, "index")
    names.write_text(names.read_text().replace('"old"', '"new"'))
    run(repo, "git", "commit", "-qam", "change declaration in dependency")
    source = repo / "1/A.cs"
    source.write_text(source.read_text().replace("=> 1;", "=> 2;"))
    report = temp / "variants.json"
    impact(repo, "run", "--shadow", "--report", str(report))
    result = json.loads(report.read_text())
    if not result["complete"] or result["tests"] != 4 or result["selected"] != 2:
        raise RuntimeError(result)

    rid = run(repo, "dotnet", "msbuild", "0/P0.csproj", "-getProperty:NETCoreSdkRuntimeIdentifier").strip()
    with patch.dict(os.environ, IMPACT_MARKER=str(marker)):
        host = ("dotnet", "test", "--project", str(csproj), "-f", "net10.0", "--impact", "--base", "HEAD")
        explanation = run(repo, *host, "--no-build", "--impact-explain", "--impact-semantic")
        if marker.exists() or "Linked" not in explanation or "Impact selected 1 of 2" not in explanation:
            raise RuntimeError(f"Expected only the linked test in Debug: {explanation}")
        shadow = run(repo, *host, "--no-build", "--impact-shadow", "--reflection")
        if not marker.exists() or "1 of 2 tests outside selection" not in shadow:
            raise RuntimeError(f"Expected shadow execution of the excluded test: {shadow}")
        with patch.dict(os.environ, IMPACT_FAIL_CONDITIONAL="true"):
            failure = run(repo, *host, "--no-build", "--impact-shadow", expected=2)
            if "Impact would have missed failure" not in failure or "Conditional" not in failure:
                raise RuntimeError(f"Missing shadow failure diagnostic: {failure}")
        marker.unlink()
        run(repo, *host, "-c", "Release", "--runtime", rid)
    if not marker.exists():
        raise RuntimeError("Host ignored a Release and runtime conditional project reference")
    print("Verified referenced declarations, platform-specific receipts and test host build settings.", flush=True)

    replay_shards(temp, repo, tests, marker)


def replay_shards(temp, repo, tests, marker):
    # Leave one changed component. Only Linked is selected, but it needs Setup outside its shard.
    code = tests / "Tests.cs"
    source = code.read_text().replace("[Test, CoversComponent", """
    [Test] public void Setup() => File.WriteAllText(Environment.GetEnvironmentVariable("SETUP_MARKER")!, "ran");
    [Test, Category("Smoke"), DependsOn(nameof(Setup)), CoversComponent""")
    code.write_text(source.replace("[Test] public void Conditional", '[Test, Category("Other")] public void Conditional'))
    run(repo, "git", "commit", "-qm", "declare shards", "--", "Tests/Tests.cs")
    run(repo, "dotnet", "build", "Tests/Tests.csproj", "-f", "net10.0")
    output = tests / "bin/Debug/net10.0"
    host = ("dotnet", str(output / "Tests.dll"), "--impact", "--base", "HEAD")
    marker.unlink(missing_ok=True)
    plan = temp / "selection.json"
    exported = run(repo, *host, "--list-tests", "--impact-export", str(plan))
    if not plan.exists():
        raise RuntimeError("Expected a selection plan from discovery")
    digest = hashlib.sha256(plan.read_bytes()).hexdigest().upper()
    if digest not in exported:
        raise RuntimeError(f"Missing export digest: {exported}")
    runner = temp / "runner"
    shutil.copytree(output, runner, ignore=shutil.ignore_patterns("TUnit.Impact"))
    replay = ("dotnet", "Tests.dll", "--impact-plan", str(plan))
    setup = temp / "setup.txt"
    smoke = ("--treenode-filter", "/*/*/*/*[Category=Smoke]")
    other = ("--treenode-filter", "/*/*/*/*[Category=Other]")
    history = temp / "shard-history"
    with patch.dict(os.environ, SETUP_MARKER=str(setup), IMPACT_MARKER=str(marker), TUNIT_IMPACT_HISTORY=str(history)):
        for mode in ((), ("--reflection",)):
            result = run(runner, *replay, *mode, *smoke)
            if digest not in result or not setup.exists() or marker.exists() or "plan unavailable" in result:
                raise RuntimeError(f"Replay did not expand only the selected shard: {result}")
            setup.unlink()
            empty = run(runner, *replay, *mode, *other, expected=8)
            if "empty intersection" not in empty or marker.exists():
                raise RuntimeError(f"Expected a verified empty intersection: {empty}")
        missing = run(runner, *replay, "--treenode-filter", "/*/*/*/Missing", expected=8)
        if "empty intersection" in missing:
            raise RuntimeError(f"Unmatched filter mistaken for a valid intersection: {missing}")
        shadow = run(runner, *replay, "--impact-shadow", *smoke)
        if "0 of 2 tests outside selection" not in shadow or "Complete: True" not in shadow:
            raise RuntimeError(f"Shard shadow missed prerequisite: {shadow}")
        setup.unlink()
        with patch.dict(os.environ, IMPACT_FAIL_CONDITIONAL="true"):
            failure = run(repo, *host, "--impact-shadow", *other, expected=2)
        if ("Impact shadow shard" not in failure or "1 of 1 tests outside selection" not in failure
                or "Impact would have missed failure" not in failure or "Test time" not in failure
                or setup.exists() or list(history.rglob("*.json"))):
            raise RuntimeError(f"Incorrect scoped comparison: {failure}")
        original = json.loads(plan.read_text())
        for change in ({"Version": 99}, {"Framework": "other"}, {"Assembly": "other"},
                       {"HostSha256": "stale"}, {"Tests": []}, {"Excluded": ["unknown"]}, None):
            marker.unlink()
            plan.write_text(json.dumps({**original, **change}) if change else "{")
            fallback = run(runner, *replay, *other)
            if not marker.exists() or setup.exists() or "plan unavailable" not in fallback:
                raise RuntimeError(f"Expected full matching shard for {change}: {fallback}")
    code.write_text("public class Empty {}")
    run(repo, "dotnet", "build", "Tests/Tests.csproj", "-f", "net10.0")
    empty_plan = temp / "empty.json"
    empty = run(repo, *host, "--list-tests", "--impact-export", str(empty_plan), expected=(0, 8))
    if empty_plan.exists() or "not exported because discovery found no tests" not in empty:
        raise RuntimeError(f"Expected an empty discovery diagnostic: {empty}")
    print("Verified offline selection replay and scoped shadow comparisons.", flush=True)


def mutations(temp):
    repo = temp / "store"
    repo.mkdir()
    for file in ("global.json", "Directory.Packages.props"):
        shutil.copy(ROOT / file, repo)
    (repo / ".gitignore").write_text("bin/\nobj/\nTestResults/\n")
    project(repo, 0)
    tests = repo / "Integration"
    tests.mkdir()
    imports = "".join(f'<Import Project={quoteattr(str(ROOT / "eng" / file))}/>'
                      for file in ["TestProject.props", "TestProject.targets"])
    (tests / "Integration.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFrameworks>net10.0;net11.0</TargetFrameworks><AssemblyName>Integration$(TargetFramework)</AssemblyName>'
        '<LangVersion>preview</LangVersion><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>'
        f'</PropertyGroup>{imports}</Project>')
    (tests / "Tests.cs").write_text("""
#pragma warning disable TUNITEXP002
public class IntegrationTests
{
    [Before(TestDiscovery)]
    public static void Configure(BeforeTestDiscoveryContext context)
    {
        context.Settings.Execution.FailFast = Environment.GetEnvironmentVariable("IMPACT_CHECK_FAIL_FAST") == "1";
    }
    [Test, CoversComponent("orders")] public void Orders() => CheckContract();
    [Test, CoversComponent("billing")] public void IncorrectLink() => CheckContract();
    [Test, AlwaysRun] public void Smoke() { }
    private static void CheckContract()
    {
        if (!File.ReadAllText(Environment.GetEnvironmentVariable("IMPACT_CONTRACT")!).Contains("=> 1;"))
            throw new Exception("Contract changed");
    }
}
""")
    suite = ["Integration/Integration.csproj"]
    config = {"components": {"orders": {"projects": ["0/P0.csproj"], "tests": suite},
                             "billing": {"files": ["billing/**"], "tests": suite}}}
    (repo / "tunit.impact.json").write_text(json.dumps(config))
    commit(repo)
    source = repo / "0/A.cs"
    os.environ["IMPACT_CONTRACT"] = str(source)
    os.environ["TUNIT_IMPACT_HISTORY"] = str(temp / "history")
    report = temp / "shadow.json"
    impact(repo, "run", "--shadow", "--report", str(report))
    source.write_text(source.read_text().replace("=> 1;", "=> 2;"))
    impact(repo, "run", "--shadow", "--report", str(report), expected=2)
    result = json.loads(report.read_text())
    if not (result["complete"] and result["failures"] == 4 and result["selected"] == 4
            and len(result["missed"]) == 2 and all("IncorrectLink" in test for test in result["missed"])):
        raise RuntimeError(result)
    why = json.loads(impact(repo, "explain", "--why", "IncorrectLink", "--json"))
    if len(why) != 1 or not why[0]["tests"] or any("IncorrectLink" not in name for name in why[0]["tests"]):
        raise RuntimeError(why)
    plan = json.loads(impact(repo, "list", "--json"))
    if len(plan) != 2 or any("validation policy" not in p["reason"] for p in plan):
        raise RuntimeError(plan)
    print("Detected the deliberately broken link and required a full run.", flush=True)
    os.environ["IMPACT_CHECK_FAIL_FAST"] = "1"
    # MTP can report failed tests or session cancellation, depending on completion order.
    impact(repo, "run", "--shadow", "--report", str(report), expected=(2, 10))
    if json.loads(report.read_text())["complete"] or not json.loads(report.read_text())["failures"]:
        raise RuntimeError("Fail-fast termination incorrectly verified a partial run")
    os.environ.pop("IMPACT_CHECK_FAIL_FAST")
    clone = temp / "fresh"
    run(temp, "git", "clone", "--quiet", str(repo), str(clone))
    if "validation policy" not in impact(clone, "explain"):
        raise RuntimeError("A fresh checkout ignored the previous incomplete validation")
    source.write_text(source.read_text().replace("=> 2;", "=> 1;"))
    impact(repo, "run", "--shadow", "--report", str(report))
    if "validation policy" in impact(clone, "explain"):
        raise RuntimeError("A successful verification did not release the fallback")
    print("Verified fail-fast handling and history reuse across checkouts.", flush=True)

    # The net11.0 host must not need a DLL referenced only on net10.0.
    project_file = tests / "Integration.csproj"
    project_file.write_text(project_file.read_text().replace("</Project>", """
        <PropertyGroup Condition="'$(ImpactFlavor)'=='new-recording'">
          <DefineConstants>$(DefineConstants);NEW_RECORDING</DefineConstants>
        </PropertyGroup>
        <ItemGroup Condition="'$(TargetFramework)'=='net10.0'">
          <ProjectReference Include="../0/P0.csproj" />
        </ItemGroup></Project>"""))
    (tests / "Tests.cs").write_text("""
public class ConditionalTests
{
    [Test] public void ReadPrice()
    {
#if NET10_0
        IPrice price = new Price();
        _ = price.Read();
#endif
    }
    [Test] public void Check()
    {
#if NET10_0
        _ = A0.Value();
#else
        NoOp();
#endif
    }
    // Recording runs a copy of the output. It must stay inside the repository.
    [Test] public void FindsRepository()
    {
        for (var directory = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            if (System.IO.Directory.Exists(System.IO.Path.Combine(directory.FullName, ".git"))) return;
        }
        throw new System.InvalidOperationException("No repository above " + System.AppContext.BaseDirectory);
    }
    private static void NoOp() { }
}
""")
    source.write_text(source.read_text() + """
public interface IPrice { int Read(); }
public class Price : IPrice { int IPrice.Read() => 42; }
""")
    run(repo, "git", "commit", "-qam", "conditional runtime reference")
    original = source.read_text()
    changed = original.replace("=> 42;", "=> 43;")
    source.write_text(changed)
    impact(repo, "index")
    # Balanced analysis can add tests. Without recorded hits, coverage cannot remove any.
    balanced = impact(repo, "explain", "--mode", "balanced", "--coverage")
    if "ConditionalTests" not in balanced or "Check" not in balanced:
        raise RuntimeError(f"Balanced mode pruned an uncovered test: {balanced}")
    semantic = impact(repo, "explain", "--mode", "balanced", "--coverage", "--semantic")
    if "Check" in semantic or "ReadPrice" not in semantic:
        raise RuntimeError(f"Explicit semantic narrowing did not isolate ReadPrice: {semantic}")
    source.write_text(original)
    impact(repo, "record")
    if leftovers := list(repo.rglob("impact-record-*")):
        raise RuntimeError(f"Recording left temporary files: {leftovers}")
    if "Reusing recording" not in impact(repo, "record", "--incremental"):
        raise RuntimeError("Framework-specific dependencies prevented a complete recording")
    with patch.dict(os.environ, ImpactUnrelated="another-session"):
        if "Reusing recording" not in impact(repo, "record", "--incremental"):
            raise RuntimeError("Unrelated environment change invalidated recording")
    with patch.dict(os.environ, ImpactFlavor="new-recording"):
        if "Reusing recording" in impact(repo, "record", "--incremental"):
            raise RuntimeError("Reused recording after changing the build environment")
    impact(repo, "record")
    source.write_text(changed)
    impact(repo, "index")
    covered = impact(repo, "explain", "--coverage")
    if "Observed Price::Read" not in covered or "Check" in covered:
        raise RuntimeError(f"Incorrect explicit interface coverage selection: {covered}")
    source.write_text(original)
    (tests / "Tests.cs").write_text("""
public class Skips
{
    [Test, Skip("By design")] public void Check() { }
}
""")
    impact(repo, "run", "--shadow", "--report", str(report))
    result = json.loads(report.read_text())
    if not result["complete"] or result["skipped"] != 2 or result["tests"] != 2:
        raise RuntimeError(result)
    print("Verified conditional recording and all-skipped shadow suites.", flush=True)


def test_edits(temp):
    # Added tests select only themselves. Removed tests select none, but the project still builds.
    repo = temp / "test-edits"
    repo.mkdir()
    for file in ("global.json", "Directory.Packages.props"):
        shutil.copy(ROOT / file, repo)
    (repo / ".gitignore").write_text("bin/\nobj/\nTestResults/\n")
    tests = repo / "Suite"
    tests.mkdir()
    imports = "".join(f'<Import Project={quoteattr(str(ROOT / "eng" / file))}/>'
                      for file in ["TestProject.props", "TestProject.targets"])
    (tests / "Suite.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFrameworks>net10.0</TargetFrameworks>'
        '<LangVersion>preview</LangVersion><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>'
        f'</PropertyGroup>{imports}</Project>')
    code = tests / "Tests.cs"
    code.write_text("""
public class SuiteTests
{
    [Test] public async Task Kept() => await Assert.That(Helper()).IsEqualTo(1);
    [Test] public async Task Removed() => await Assert.That(1).IsEqualTo(1);
    private static int Helper() => 1;
}
""")
    commit(repo)
    original = code.read_text()

    def plan():
        impact(repo, "index")
        return {p["project"]: p for p in json.loads(impact(repo, "list", "--semantic", "--json"))}

    code.write_text(original.replace("private static", "[Test] public async Task Added() => await Assert.That(2).IsEqualTo(2);\n    private static"))
    selected = plan()["Suite/Suite.csproj"]
    if len(selected["tests"] or []) != 1 or ".Added." not in next(iter(selected["tests"])) or selected["buildOnly"]:
        raise RuntimeError(f"Added test selected {selected}")
    code.write_text(original.replace("[Test] public async Task Removed() => await Assert.That(1).IsEqualTo(1);", ""))
    selected = plan()["Suite/Suite.csproj"]
    if selected["tests"] or not selected["buildOnly"]:
        raise RuntimeError(f"Removed test selected {selected}")
    impact(repo, "run", "--semantic")
    # Removing a static helper keeps the suite selected. An unresolved call must still fail the build.
    code.write_text(original.replace("private static int Helper() => 1;", ""))
    impact(repo, "run", "--semantic", expected=(1, 2))
    print("Selected only added tests and built a project whose tests were only removed.", flush=True)


def application_edits(temp):
    # A restore warning must not disable narrowing, and an application edit needs a fresh index.
    repo = temp / "application-edits"
    for directory in ("Library", "Suite"):
        (repo / directory).mkdir(parents=True)
    for file in ("global.json", "Directory.Packages.props"):
        shutil.copy(ROOT / file, repo)
    (repo / ".gitignore").write_text("bin/\nobj/\nTestResults/\n")
    # NU1510: the framework already supplies this package.
    (repo / "Library/Library.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework>'
        '<NuGetAudit>false</NuGetAudit></PropertyGroup><ItemGroup>'
        '<PackageReference Include="System.Text.Json" VersionOverride="10.0.0"/></ItemGroup></Project>')
    library = repo / "Library/Price.cs"
    library.write_text("public static class Price { public static int Read() => 1; }")
    imports = "".join(f'<Import Project={quoteattr(str(ROOT / "eng" / file))}/>'
                      for file in ["TestProject.props", "TestProject.targets"])
    (repo / "Suite/Suite.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFrameworks>net10.0</TargetFrameworks>'
        '<LangVersion>preview</LangVersion><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>'
        '<NuGetAudit>false</NuGetAudit></PropertyGroup>'
        f'<ItemGroup><ProjectReference Include="../Library/Library.csproj"/></ItemGroup>{imports}</Project>')
    (repo / "Suite/Tests.cs").write_text("""
public class SuiteTests
{
    [Test] public void Calls() { _ = Price.Read(); }
    [Test] public void Pure() { _ = Two(); }
    [Test] public async Task Asserts() => await Assert.That(1).IsEqualTo(1);
    private static int Two() => 2;
}
""")
    commit(repo)
    impact(repo, "index")
    assets = json.loads((repo / "Library/obj/project.assets.json").read_text())
    if not any(log["code"] == "NU1510" for log in assets.get("logs", [])):
        raise RuntimeError("Expected a restore warning in the library")
    library.write_text(library.read_text().replace("=> 1;", "=> 2;"))

    def suite(*options):
        plan = json.loads(impact(repo, "list", "--semantic", *options, "--json"))
        return next(p for p in plan if p["project"] == "Suite/Suite.csproj")

    stale = suite()
    if stale["tests"] is not None or not stale["runAll"]:
        raise RuntimeError(f"A stale index selected individual tests: {stale}")
    impact(repo, "index")
    tests = suite()["tests"]
    reasons = {name: reason for name in ("Calls", "Pure", "Asserts")
               for test, reason in tests.items() if f".{name}." in test}
    if (reasons.keys() != {"Calls", "Asserts"} or reasons["Calls"] != "Call path to changed method"
            or "cannot follow every call in SuiteTests::Asserts" not in reasons["Asserts"]):
        raise RuntimeError(f"Unexpected selection despite a harmless restore warning: {tests}")
    # Asserts awaits library code, which cannot run the change.
    followed = suite("--reachable")["tests"]
    if len(followed) != 1 or not any(".Calls." in test and "Price::Read" in reason for test, reason in followed.items()):
        raise RuntimeError(f"Following tests kept more than the caller: {followed}")
    impact(repo, "list", "--reachable", expected=5)
    # One project fails to compile, but only in the analysis workspace. The suite that
    # depends on it keeps all its tests. The other suite still narrows.
    for directory in ("Broken", "Other"):
        (repo / directory).mkdir()
    (repo / "Broken/Broken.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework>'
        "<DefineConstants Condition=\"'$(DesignTimeBuild)' == 'true'\">$(DefineConstants);BROKEN</DefineConstants>"
        '</PropertyGroup></Project>')
    (repo / "Broken/Broken.cs").write_text("#if BROKEN\n#error Broken\n#endif\npublic static class Broken { }")
    (repo / "Other/Other.csproj").write_text((repo / "Suite/Suite.csproj").read_text().replace(
        "</ItemGroup>", '<ProjectReference Include="../Broken/Broken.csproj"/></ItemGroup>', 1))
    shutil.copy(repo / "Suite/Tests.cs", repo / "Other/Tests.cs")
    commit(repo)
    library.write_text(library.read_text().replace("=> 2;", "=> 3;"))
    impact(repo, "index")
    plan = {p["project"]: p["tests"] for p in json.loads(impact(repo, "list", "--semantic", "--json"))}
    blocked = plan["Other/Other.csproj"]
    if len(plan["Suite/Suite.csproj"]) != 2 or len(blocked) != 3 or not any(
            "could not be analyzed" in reason for reason in blocked.values()):
        raise RuntimeError(f"A broken project was not isolated: {plan}")
    plan = {p["project"]: p["tests"] for p in json.loads(impact(repo, "list", "--semantic", "--reachable", "--json"))}
    if len(plan["Suite/Suite.csproj"]) != 1 or len(plan["Other/Other.csproj"]) != 3:
        raise RuntimeError(f"Following tests ignored a broken project: {plan}")
    print("Narrowed an application edit despite a restore warning and an unrelated broken project.", flush=True)


def mixed_edits(temp):
    # One change can edit application code, tests, files of another component and code outside method bodies.
    repo = temp / "mixed-edits"
    for directory in ("Library", "Suite", "web"):
        (repo / directory).mkdir(parents=True)
    for file in ("global.json", "Directory.Packages.props"):
        shutil.copy(ROOT / file, repo)
    (repo / ".gitignore").write_text("bin/\nobj/\nTestResults/\n")
    (repo / "tunit.impact.json").write_text('{"components":{"web":{"files":["web/**"]}}}')
    (repo / "web/app.ts").write_text("1")
    (repo / "web/old.ts").write_text("1")
    (repo / "Library/Library.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>'
        '<ItemGroup><Compile Update="Template.cs" CopyToOutputDirectory="PreserveNewest"/></ItemGroup></Project>')
    template = repo / "Library/Template.cs"
    template.write_text("// one\nnamespace Library;\npublic static class Template { }\n")
    code = repo / "Library/Code.cs"
    # Not "Add": collection initializers call that name, so --semantic alone keeps the suite.
    code.write_text("""
namespace Library;
public static class Adder { public static int Sum(int a, int b) => a + b; }
public interface IGreeter { string Greet(); }
public class Greeter : IGreeter { public string Greet() => "hello"; }
""")
    report = repo / "Library/Report.cs"
    report.write_text("""
namespace Library;
public sealed class Report
{
    private readonly string _title = "report";
    public string Title() => _title;
}
""")
    imports = "".join(f'<Import Project={quoteattr(str(ROOT / "eng" / file))}/>'
                      for file in ["TestProject.props", "TestProject.targets"])
    (repo / "Suite/Suite.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFrameworks>net10.0</TargetFrameworks>'
        '<LangVersion>preview</LangVersion><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup>'
        f'<ItemGroup><ProjectReference Include="../Library/Library.csproj"/></ItemGroup>{imports}</Project>')
    tests = repo / "Suite/Tests.cs"
    tests.write_text("""
using Library;
public class SuiteTests
{
    [Test] public async Task Adds() => await Assert.That(Adder.Sum(1, 2)).IsEqualTo(3);
    [Test] public async Task Greets() { IGreeter greeter = new Greeter(); await Assert.That(greeter.Greet()).IsEqualTo("hello"); }
    [Test] public async Task Title() => await Assert.That(new Report().Title()).IsNotNull();
    [Test] public async Task Unrelated() => await Assert.That("a".Length).IsEqualTo(1);
}
""")
    hook = repo / "Suite/Hooks.cs"
    hook.write_text('public static class Hooks { [Before(TestSession)] public static void Setup() => Console.WriteLine("setup"); }')
    commit(repo)
    add = (code, "a + b", "b + a")
    cases = [
        ("a body", [add], {"Adds"}),
        ("a body and its test", [add, (tests, "Sum(1, 2)", "Sum(2, 1)")], {"Adds"}),
        ("a body and a new test", [add, (tests, "    [Test] public async Task Title", "    [Test] public void Added() { }\n    [Test] public async Task Title")],
         {"Adds", "Added"}),
        ("a body and a web file", [add, (repo / "web/app.ts", "1", "2")], {"Adds"}),
        ("a body and an unused import", [add, (report, "namespace Library;", "using System.Text;\nnamespace Library;")], {"Adds"}),
        ("a body and new members", [add, (report, "public string", "private int _count; public int Count() => _count; public string")], {"Adds", "Title"}),
        ("an initializer", [(report, '"report"', '"summary"')], {"Title"}),
        # A test can read the text of the copy.
        ("a comment in a copied file", [(template, "// one", "// two")], {"Adds", "Greets", "Title", "Unrelated"}),
    ]

    def select(*options):
        impact(repo, "index")
        plan = json.loads(impact(repo, "list", "--semantic", *options, "--json"))
        kept = next(p for p in plan if p["project"] == "Suite/Suite.csproj")["tests"]
        return {name for name in ("Adds", "Added", "Greets", "Title", "Unrelated") if any(f".{name}." in test for test in kept)}

    for name, edits, expected in cases:
        for file, old, new in edits:
            text = file.read_text()
            if old not in text:
                raise RuntimeError(f"Nothing to edit for {name}")
            file.write_text(text.replace(old, new))
        selected = select("--reachable")
        if selected != expected:
            raise RuntimeError(f"Editing {name} selected {selected}, expected {expected}")
        run(repo, "git", "checkout", "-q", ".")

    # A commit changes the generated version of every project, and can delete inputs that the merge base still has.
    (repo / "Suite/OldTests.cs").write_text("public class OldTests { [Test] public void Old() { } }")
    run(repo, "git", "add", ".")
    run(repo, "git", "commit", "-qm", "old tests")
    (repo / "Suite/OldTests.cs").unlink()
    code.write_text(code.read_text().replace("a + b", "b + a"))
    run(repo, "git", "commit", "-qam", "delete a test file")

    def explain():
        result = subprocess.run(["dotnet", str(HOST), "impact", "--action", "explain", "--semantic", "--reachable", "--verbose", "--base", base],
                                cwd=repo, capture_output=True, text=True, check=True)
        return result.stdout, result.stderr

    base = run(repo, "git", "rev-parse", "HEAD~1").strip()
    impact(repo, "index")
    plan, log = explain()
    if ".Adds." not in plan or ".Unrelated." in plan:
        raise RuntimeError(f"A deleted test file left the index unusable: {plan}{log}")
    run(repo, "git", "commit", "-q", "--allow-empty", "-m", "empty")
    plan, log = explain()
    if "cache misses 0," not in log or "cache hits 0," in log or ".Adds." not in plan or ".Unrelated." in plan:
        raise RuntimeError(f"An empty commit discarded the call index: {log}")
    run(repo, "git", "reset", "-q", "--hard", "HEAD~3")

    (repo / "web/old.ts").unlink()
    if selected := impact(repo, "list").splitlines():
        raise RuntimeError(f"Deleting a file of an unrelated component selected {selected}")
    run(repo, "git", "checkout", "-q", ".")

    # A recording covers the calls of a shared hook, and a recorded test without application calls.
    # It cannot cover a process that the hook starts.
    everything = {"Adds", "Greets", "Title", "Unrelated"}
    for setup, expected in [('Console.WriteLine("setup");', {"Adds"}),
                            ('System.Diagnostics.Process.Start("dotnet", "--version")!.WaitForExit();', everything),
                            ('typeof(Library.Adder).GetMethod("Sum")!.Invoke(null, [1, 1]);', everything)]:
        hook.write_text("public static class Hooks { [Before(TestSession)] public static void Setup() { " + setup + " } }")
        run(repo, "git", "commit", "-qam", "change the hook")
        impact(repo, "record")
        code.write_text(code.read_text().replace("a + b", "b + a"))
        selected = select("--coverage")
        if selected != expected:
            raise RuntimeError(f"A recording selected {selected}, expected {expected}")
        run(repo, "git", "checkout", "-q", ".")
    print("Narrowed mixed edits, edits outside method bodies and recorded suites with a session hook.", flush=True)


def messagepack_registrations(temp):
    # MessagePack 4 generates a module initializer that only registers code, which must not keep every test.
    repo = temp / "messagepack"
    for directory in ("Lib", "Other", "Suite"):
        (repo / directory).mkdir(parents=True)
    for file in ("global.json", "Directory.Packages.props"):
        shutil.copy(ROOT / file, repo)
    (repo / ".gitignore").write_text("bin/\nobj/\nTestResults/\n")
    (repo / "Lib/Lib.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings>'
        '</PropertyGroup><ItemGroup><PackageReference Include="MessagePack"/></ItemGroup></Project>')
    code = repo / "Lib/Lib.cs"
    # The List<Guid> makes the initializer also call RegisterHarvested for a type of the library.
    code.write_text("""using MessagePack;
namespace Lib;
public static class Adder { public static int Add(int a, int b) => a + b; }
[MessagePackObject]
public sealed class Summary
{
    [Key("total")] public int Total { get; set; }
    [Key("ids")] public List<Guid> Ids { get; set; } = [];
}
public static class Wire { public static byte[] Write(Summary summary) => MessagePackSerializer.Serialize(summary); }
[MessagePackObject]
public sealed class Removable { [Key("v")] public int V { get; set; } }
public sealed class Plain { public int X { get; set; } }
""")
    # A project that the suite does not load.
    (repo / "Other/Other.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>')
    other = repo / "Other/Other.cs"
    other.write_text('namespace Other; public static class Greeter { public static string Greet() => "hi"; }')
    imports = "".join(f'<Import Project={quoteattr(str(ROOT / "eng" / file))}/>'
                      for file in ["TestProject.props", "TestProject.targets"])
    (repo / "Suite/Suite.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFrameworks>net10.0</TargetFrameworks>'
        '<LangVersion>preview</LangVersion><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup>'
        f'<ItemGroup><ProjectReference Include="../Lib/Lib.csproj"/></ItemGroup>{imports}</Project>')
    (repo / "Suite/Tests.cs").write_text("""using Lib;
public class AdderTests { [Test] public async Task Adds() => await Assert.That(Adder.Add(1, 2)).IsEqualTo(3); }
public class WireTests { [Test] public async Task Writes() => await Assert.That(Wire.Write(new Summary { Total = 2 }).Length).IsGreaterThan(0); }
""")
    commit(repo)
    message = '[MessagePackObject]\npublic sealed class Plain { [Key("x")] public int X'
    cases = [
        ("a renamed key", [(code, '"total"', '"count"')], {"Writes"}),
        # The factory only gains a branch for the added type, and the initializer a registration: nothing uses either (#8168).
        ("an added message type", [(code, "public static class Wire", '[MessagePackObject]\npublic sealed class Unused { [Key("x")] public int X { get; set; } }\npublic static class Wire')], set()),
        ("a type that became a message type", [(code, "public sealed class Plain { public int X", message)], set()),
        ("the same and a file of a project the suite does not load", [(code, "public sealed class Plain { public int X", message), (other, '"hi"', '"hello"')], set()),
        # Removing or renaming an unrelated [MessagePackObject] type must not keep tests using other registered message types (#8190).
        ("a removed message type", [(code, '[MessagePackObject]\npublic sealed class Removable { [Key("v")] public int V { get; set; } }\n', "")], set()),
        ("a renamed message type", [(code, 'public sealed class Removable', 'public sealed class Renamed')], set()),
    ]
    for name, edits, expected in cases:
        for file, old, new in edits:
            text = file.read_text()
            if old not in text:
                raise RuntimeError(f"Nothing to edit for {name}")
            file.write_text(text.replace(old, new))
        impact(repo, "index", "--semantic", "--project", "Suite/Suite.csproj")
        plan = json.loads(impact(repo, "list", "--semantic", "--reachable", "--project", "Suite/Suite.csproj", "--json"))
        kept = next((p["tests"] for p in plan if p["project"] == "Suite/Suite.csproj"), [])
        selected = {test for test in ("Adds", "Writes") if any(f".{test}." in item for item in kept)}
        if selected != expected:
            raise RuntimeError(f"Editing {name} selected {selected}, expected {expected or 'nothing'}: {plan}")
        run(repo, "git", "checkout", "-q", ".")
    print("Narrowed MessagePack registrations past harvested types, added types and projects outside the suite.", flush=True)


def parallel_suites(temp):
    repo = temp / "parallel"
    repo.mkdir()
    for file in ("global.json", "Directory.Packages.props"):
        shutil.copy(ROOT / file, repo)
    (repo / ".gitignore").write_text("bin/\nobj/\nTestResults/\n")
    project(repo, 0)
    imports = "".join(f'<Import Project={quoteattr(str(ROOT / "eng" / file))}/>'
                      for file in ["TestProject.props", "TestProject.targets"])
    for name in ("Alpha", "Beta"):
        suite = repo / name
        suite.mkdir()
        (suite / f"{name}.csproj").write_text(
            '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFrameworks>net10.0</TargetFrameworks>'
            '<LangVersion>preview</LangVersion><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>'
            '</PropertyGroup><ItemGroup><ProjectReference Include="../0/P0.csproj"/></ItemGroup>'
            f'{imports}</Project>')
        (suite / "Tests.cs").write_text("""
public class Suite
{
    [Test, Category("Smoke")] public void Smoke() => Mark("Smoke");
    [Test] public void Other() => Mark("Other");
    private static void Mark(string method)
    {
        var marker = typeof(Suite).Assembly.GetName().Name + method;
        File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("MARKERS")!, marker), "ran");
    }
}
""")
    commit(repo)
    markers = temp / "markers"
    markers.mkdir()
    report = temp / "parallel.json"
    with patch.dict(os.environ, MARKERS=str(markers), TUNIT_IMPACT_HISTORY=str(temp / "parallel-history")):
        impact(repo, "run", "--parallel", "0", expected=5)
        shard = ["--treenode-filter", "/*/*/*/*[Category=Smoke]"]
        impact(repo, "run", "--shadow", *shard, expected=5)
        code = repo / "Alpha/Tests.cs"
        original = code.read_text()
        code.write_text(original + "// Alpha only")
        impact(repo, "build")
        if not (repo / "Alpha/bin/Debug/net10.0/Alpha.dll").exists() or (repo / "Beta/bin").exists():
            raise RuntimeError("Build did not isolate the affected suite")
        impact(repo, "run", "--no-build", *shard)
        if {p.name for p in markers.iterdir()} != {"AlphaSmoke"}:
            raise RuntimeError("Expected only the selected project's Smoke category")
        impact(repo, "run", "--parallel", "2", "--shadow", "--report", str(report))
        result = json.loads(report.read_text())
        if (not result["complete"] or result["tests"] != 4 or result["selected"] != 2
                or result["executionWallMs"] < 0 or result["estimatedAvoidableWallMs"] < 0):
            raise RuntimeError(result)
        code.write_text(original)
        # A serial run with an empty plan can skip its entire host schedule.
        impact(repo, "run", "--no-build", "--shadow", "--report", str(report))
        result = json.loads(report.read_text())
        if result["selected"] or not result["complete"] or result["estimatedAvoidableWallMs"] > result["executionWallMs"]:
            raise RuntimeError(result)
    print("Verified affected builds, parallel receipts, wall time and category intersections.", flush=True)


def deletions(temp):
    # Deleted inputs stay bounded by the merge-base graph, and ignored files never widen selection.
    repo = temp / "deletion-check"
    repo.mkdir()
    shutil.copy(ROOT / "global.json", repo)
    project(repo, 0)
    project(repo, 1)
    project(repo, 2)
    (repo / "2/P2.csproj").write_text((repo / "2/P2.csproj").read_text().replace('Include="../1/P1.csproj"', 'Include="../0/P0.csproj"'))
    (repo / "1/B.cs").write_text("public static class B1 { }")
    (repo / "docs").mkdir()
    (repo / "docs/guide.md").write_text("# Guide")
    (repo / "tunit.impact.json").write_text('{"ignore":["docs/**"],"inputItems":["ContractFile"]}')
    for i, item in [(1, "RepositoryInput"), (2, "ContractFile")]:
        path = repo / f"{i}/P{i}.csproj"
        path.write_text(path.read_text().replace("</Project>",
                        f'<ItemGroup><{item} Include="../docs/{i}*.txt"/></ItemGroup></Project>'))
        (repo / f"docs/{i}.txt").write_text("baseline")
    commit(repo)
    for i in [1, 2]:
        document = repo / f"docs/{i}.txt"
        document.write_text("changed")
        if impact(repo, "list").splitlines() != [f"{i}/P{i}.csproj"]:
            raise RuntimeError(f"File input {document} ignored or mapped to wrong project")
        document.unlink()
        if impact(repo, "list").splitlines() != [f"{i}/P{i}.csproj"]:
            raise RuntimeError(f"Deleted file input {document} lost its owner")
        document.write_text("baseline")
    (repo / "1/B.cs").unlink()
    (repo / "docs/guide.md").unlink()
    selected = sorted(impact(repo, "list").splitlines())
    if selected != ["1/P1.csproj"]:
        raise RuntimeError(f"Deleted input selected {selected}, expected only its owner")
    (repo / "notes.txt").write_text("unowned")
    selected = impact(repo, "list").splitlines()
    if len(selected) != 3:
        raise RuntimeError(f"Unowned file selected {selected}, expected every project")


def solution_filters(temp):
    repo = (temp / "filters").resolve()
    solutions = repo / "solutions"
    solutions.mkdir(parents=True)
    shutil.copy(ROOT / "global.json", repo)
    (repo / ".gitignore").write_text("bin/\nobj/\n")
    for index in range(3):
        project(repo, index)
    for extension in ("sln", "slnx"):
        run(solutions, "dotnet", "new", "sln", "--format", extension, "--name", "Repo")
        run(solutions, "dotnet", "sln", f"Repo.{extension}", "add", "../0/P0.csproj", "../1/P1.csproj")
    commit(repo)
    (repo / "1/A.cs").write_text("public static class A1 { public static int Value() => 2; }")
    # P0 is unaffected and P2 consumes P1 but belongs to neither solution.
    paths = impact(repo, "list").splitlines()
    if set(paths) != {"1/P1.csproj", "2/P2.csproj"}:
        raise RuntimeError(f"Unexpected unfiltered selection: {paths}")
    for extension in ("sln", "slnx"):
        solution = solutions / f"Repo.{extension}"
        output = impact(repo, "list", "--solution", str(solution))
        if json.loads(output)["solution"]["projects"] != [r"..\1\P1.csproj"]:
            raise RuntimeError(f"Invalid filter for {solution}: {output}")
        selected = temp / "selected.slnf"
        selected.write_text(output)
        run(repo, "dotnet", "build", str(selected))

    run(repo, "git", "restore", "1/A.cs")
    (repo / "2/A.cs").write_text("public static class A2 { public static int Value() => 2; }")
    output = impact(repo, "list", "--solution", "solutions/Repo.slnx")
    if json.loads(output)["solution"]["projects"] != []:
        raise RuntimeError(f"Expected an empty filter for an outside-only change: {output}")


def build_files(temp):
    # A project file or an imported .props/.targets reaches its evaluating projects and their dependents.
    repo = temp / "build-file-check"
    repo.mkdir()
    shutil.copy(ROOT / "global.json", repo)
    for index in range(3):
        project(repo, index)
    standalone = repo / "2/P2.csproj"
    standalone.write_text(standalone.read_text()
                          .replace('<ItemGroup><ProjectReference Include="../1/P1.csproj"/></ItemGroup>',
                                   '<Import Project="../eng/Release.targets" Condition="\'$(Configuration)\' == \'Release\'"/>'))
    (repo / "eng").mkdir()
    (repo / "eng/Release.targets").write_text("<Project />")
    (repo / "1/Directory.Build.targets").write_text("<Project />")
    commit(repo)
    for path, expected in [("0/P0.csproj", ["0/P0.csproj", "1/P1.csproj"]),
                           ("2/P2.csproj", ["2/P2.csproj"]),
                           ("1/Directory.Build.targets", ["1/P1.csproj"]),
                           ("eng/Release.targets", ["0/P0.csproj", "1/P1.csproj", "2/P2.csproj"])]:
        file = repo / path
        file.write_text(file.read_text().replace("<Project", "<Project TreatAsLocalProperty=\"Edited\"", 1))
        selected = sorted(impact(repo, "list").splitlines())
        run(repo, "git", "checkout", "-q", "--", path)
        if selected != expected:
            raise RuntimeError(f"Changing {path} selected {selected}, expected {expected}")
    print("Verified project file and import changes select their evaluating projects and dependents.", flush=True)


def init_config(temp):
    # init seeds ignore globs for documentation folders, and a seeded glob keeps doc edits out of selection.
    repo = temp / "init-check"
    repo.mkdir()
    shutil.copy(ROOT / "global.json", repo)
    project(repo, 0)
    (repo / "docs").mkdir()
    (repo / "docs/guide.md").write_text("# Guide")
    commit(repo)
    run(repo, "dotnet", str(HOST), "impact", "--action", "init")
    ignore = json.loads((repo / "tunit.impact.json").read_text())["ignore"]
    if ignore != ["docs/**", "**/*.md"]:
        raise RuntimeError(f"init seeded {ignore}")
    run(repo, "git", "add", "tunit.impact.json")
    run(repo, "git", "commit", "-qm", "configure")
    (repo / "docs/guide.md").write_text("# Changed")
    if impact(repo, "list").strip():
        raise RuntimeError("A seeded ignore glob still selected projects")
    print("Verified init seeds documentation ignore globs.", flush=True)


def branches(temp):
    repo = temp / "branch-check"
    repo.mkdir()
    shutil.copy(ROOT / "global.json", repo)
    project(repo, 0)
    project(repo, 1)
    commit(repo)
    original = run(repo, "git", "rev-parse", "HEAD").strip()
    reference = repo / "1/P1.csproj"
    reference.write_text(reference.read_text().replace("ProjectReference", "None"))
    run(repo, "git", "commit", "-qam", "remove reference")
    changed = run(repo, "git", "rev-parse", "HEAD").strip()
    graph = json.loads(run(repo, "dotnet", str(HOST), "impact", "--action", "graph", "--base", original, "--html")
                       .split("const nodes =")[1].split(";const active")[0])
    if not any(p["id"] == "1/P1.csproj" and "0/P0.csproj" in p["edges"] for p in graph):
        raise RuntimeError("Cold merge-base graph missed a removed reference")
    for revision, expected in [(original, 2), (changed, 1), (original, 2)]:
        run(repo, "git", "checkout", "-q", revision)
        source = repo / "0/A.cs"
        source.write_text(source.read_text().replace("=> 1;", "=> 2;"))
        with ThreadPoolExecutor(max_workers=3) as pool:
            for plan in pool.map(lambda _: impact(repo, "list"), range(3)):
                if len(plan.splitlines()) != expected:
                    raise RuntimeError(f"Stale plan on {revision}: {plan}")
        run(repo, "git", "restore", "0/A.cs")
    print("Verified cold merge-base evaluation, branch changes and concurrent readers and writers.", flush=True)

    reference.write_text(reference.read_text().replace(
        "<ItemGroup>", """<ItemGroup Condition="'$(Configuration)'=='Release' And '$(RuntimeIdentifier)'=='linux-x64'">"""))
    run(repo, "git", "commit", "-qam", "conditional reference")
    source.write_text(source.read_text().replace("=> 1;", "=> 2;"))
    for configuration, runtime, expected in [("Release", "linux-x64", 2), ("Debug", "linux-x64", 1),
                                             ("Release", "win-x64", 1), ("Release", "linux-x64", 2)]:
        plan = impact(repo, "list", "--configuration", configuration, "--runtime", runtime)
        if len(plan.splitlines()) != expected:
            raise RuntimeError(f"Wrong plan for {configuration} {runtime}: {plan}")
    conditional = reference.read_text()
    for expression in ["$(ImpactFlavor)", "$([System.Environment]::GetEnvironmentVariable(&quot;ImpactFlavor&quot;))"]:
        run(repo, "git", "restore", "0/A.cs")
        reference.write_text(conditional.replace("$(Configuration)", expression))
        run(repo, "git", "commit", "-qam", "environment reference")
        source.write_text(source.read_text().replace("=> 1;", "=> 2;"))
        for flavor, expected in [("Debug", 1), ("Release", 2), ("Debug", 1)]:
            with patch.dict(os.environ, ImpactFlavor=flavor):
                plan = impact(repo, "list", "--runtime", "linux-x64")
            if len(plan.splitlines()) != expected:
                raise RuntimeError(f"Wrong plan for {expression} with {flavor}: {plan}")
    impact(repo, "explore", "--report", "", expected=5)
    print("Verified configuration, runtime and environment cache isolation.", flush=True)



def warm_cache_and_export(temp, feed, version):
    # End-to-end verification for #8193, #8194, #8195, #8196, #8197, #8198, #8199, #8200, #8201, #8202.
    repo = temp / "warm-export"
    for directory in ("Lib", "SuiteA", "SuiteB"):
        (repo / directory).mkdir(parents=True)
    for file in ("global.json", "Directory.Packages.props"):
        shutil.copy(ROOT / file, repo)
    (repo / ".gitignore").write_text("bin/\nobj/\nTestResults/\n")
    (repo / "Lib/Lib.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup>'
        '<ItemGroup><AdditionalFiles Include="BannedSymbols.txt" /></ItemGroup></Project>')
    (repo / "Lib/BannedSymbols.txt").write_text("M:System.Console.Beep\n")
    (repo / "Lib/Messages.resx").write_text(
        '<?xml version="1.0" encoding="utf-8"?><root>'
        '<data name="Greeting"><value>Hello</value></data>'
        '<data name="Farewell"><value>Bye</value></data></root>')
    for i in range(1, 6):
        (repo / f"Lib/Extra{i}.cs").write_text(f"namespace Lib; public static class Extra{i} {{ public static int V() => {i}; }}")
    lib_cs = repo / "Lib/Lib.cs"
    lib_cs.write_text("""using System.Resources;
namespace Lib;
public static class Adder { public static int Add(int a, int b) => a + b; }
public static class Codes { public const string NotFound = "NOT_FOUND"; }
public interface IClient { void A(string x); void B(int y); }
public abstract class HubBase<T> where T : class { public T? Clients { get; set; } }
public sealed class MyHub : HubBase<IClient> { public int Ping() => 1; }
public static class Greeter
{
    private static readonly ResourceManager Resources = new("Lib.Messages", typeof(Greeter).Assembly);
    public static string Greet() => Resources.GetString("Greeting")!;
}
""")
    imports = "".join(f'<Import Project={quoteattr(str(ROOT / "eng" / file))}/>'
                      for file in ["TestProject.props", "TestProject.targets"])
    for name, body in [
        ("SuiteA", """using Lib;
public class SuiteATests
{
    [Test] public async Task Adds() => await Assert.That(Adder.Add(1, 2)).IsEqualTo(3);
    [Test] public async Task Greets() => await Assert.That(Greeter.Greet()).IsEqualTo("Hello");
    [Test] public async Task Pings() => await Assert.That(new MyHub().Ping()).IsEqualTo(1);
    [Test] public async Task ReadsCode() => await Assert.That(Codes.NotFound).IsEqualTo("NOT_FOUND");
}"""),
        ("SuiteB", """using Lib;
public class SuiteBTests
{
    [Test] public async Task Unrelated() => await Assert.That(1 + 1).IsEqualTo(2);
}"""),
    ]:
        (repo / f"{name}/{name}.csproj").write_text(
            '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFrameworks>net10.0</TargetFrameworks>'
            f'<LangVersion>preview</LangVersion><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>'
            f'<RestoreAdditionalProjectSources>{escape(feed.as_posix())}</RestoreAdditionalProjectSources></PropertyGroup>'
            f'<ItemGroup><PackageReference Include="TUnit.Impact" VersionOverride="{version}-beta"/>'
            f'<ProjectReference Include="../Lib/Lib.csproj"/></ItemGroup>{imports}</Project>')
        (repo / f"{name}/Tests.cs").write_text(body)
    commit(repo)
    run(repo, "dotnet", "build", "SuiteA/SuiteA.csproj", "-c", "Release")
    run(repo, "dotnet", "build", "SuiteB/SuiteB.csproj", "-c", "Release")

    def run_impact(cwd, *args, env=None):
        merged = {**os.environ, **(env or {})}
        result = subprocess.run(["dotnet", str(HOST), "impact", "--action", *args],
                                cwd=cwd, capture_output=True, text=True, env=merged, check=True)
        return result.stdout, result.stderr

    # 1. Prime semantic call index on a clean tree (#8200) and export it.
    cache_dir = temp / "prime-cache"
    _, prime_log = run_impact(repo, "index", "--semantic", "--configuration", "Release", "--no-build", "--verbose",
                              env={"TUNIT_IMPACT_CACHE": str(cache_dir)})
    if "cache misses 3" not in prime_log:
        raise RuntimeError(f"Expected priming to index all 3 projects: {prime_log}")
    archive = temp / "semantic-cache.br"
    run_impact(repo, "cache", "--cache", "export", "--archive", str(archive), "--configuration", "Release",
               env={"TUNIT_IMPACT_CACHE": str(cache_dir)})

    # 2. Import into a fresh clone at a different path and verify cache hits (#8200).
    fresh = temp / "fresh-clone"
    run(temp, "git", "clone", "--quiet", str(repo), str(fresh))
    run(fresh, "dotnet", "build", "SuiteA/SuiteA.csproj", "-c", "Release")
    run(fresh, "dotnet", "build", "SuiteB/SuiteB.csproj", "-c", "Release")
    fresh_cache = temp / "fresh-cache"
    run_impact(fresh, "cache", "--cache", "import", "--archive", str(archive), "--configuration", "Release",
               env={"TUNIT_IMPACT_CACHE": str(fresh_cache)})
    fresh_lib = fresh / "Lib/Lib.cs"
    fresh_lib.write_text(fresh_lib.read_text().replace("a + b", "b + a"))
    run_impact(fresh, "index", "--configuration", "Release", "--no-build", env={"TUNIT_IMPACT_CACHE": str(fresh_cache)})
    _, fresh_log = run_impact(fresh, "explain", "--base", "HEAD", "--semantic", "--reachable", "--configuration", "Release", "--verbose",
                              env={"TUNIT_IMPACT_CACHE": str(fresh_cache)})
    if "cache hits 3, cache misses 0" not in fresh_log or "workspace " not in fresh_log:
        raise RuntimeError(f"Imported semantic cache did not hit in fresh clone: {fresh_log}")
    import re
    prime_indexed = int(re.search(r"files indexed (\d+),", prime_log).group(1))
    fresh_indexed = int(re.search(r"files indexed (\d+),", fresh_log).group(1))
    if fresh_indexed >= prime_indexed - 5:
        raise RuntimeError(f"Imported semantic cache rebound unchanged files (prime={prime_indexed}, fresh={fresh_indexed}): {fresh_log}")

    # 3. Warm run with added static method (#8196, #8198, #8201, #8202): 0 workspace loads, 1 file bound, 0 tests kept!
    lib_cs.write_text(lib_cs.read_text().replace("a + b;", "a + b; public static int Twice(int x) => x * 2;"))
    run_impact(repo, "index", "--configuration", "Release", "--no-build", env={"TUNIT_IMPACT_CACHE": str(cache_dir)})
    added_plan, added_log = run_impact(repo, "list", "--base", "HEAD", "--semantic", "--reachable", "--configuration", "Release", "--verbose",
                                       "--json", env={"TUNIT_IMPACT_CACHE": str(cache_dir)})
    if "workspace loads 0," not in added_log or "cache hits 3, cache misses 0" not in added_log or "files indexed 1," not in added_log:
        raise RuntimeError(f"Expected warm symbol-level hit with 0 workspace loads and 1 file bound: {added_log}")
    # No test of either suite may run: a test project is kept only as a build check with no tests.
    kept = {row["project"]: row["tests"] for row in json.loads(added_plan)
            if row["isTest"] and not row["buildOnly"] and (row["tests"] is None or len(row["tests"]) > 0)}
    if kept:
        raise RuntimeError(f"Unused added method kept tests: {kept}")
    run(repo, "git", "checkout", "-q", ".")

    # 4. Analyzer-only AdditionalFiles edit (#8194) keeps 0 tests.
    (repo / "Lib/BannedSymbols.txt").write_text("M:System.Console.Beep\nM:System.Console.Clear\n")
    run_impact(repo, "index", "--configuration", "Release", "--no-build", env={"TUNIT_IMPACT_CACHE": str(cache_dir)})
    banned_plan, _ = run_impact(repo, "explain", "--base", "HEAD", "--semantic", "--reachable", "--configuration", "Release",
                                env={"TUNIT_IMPACT_CACHE": str(cache_dir)})
    if any(t in banned_plan for t in ("Adds", "Greets", "Pings", "ReadsCode", "Unrelated")):
        raise RuntimeError(f"Analyzer-only AdditionalFiles kept tests: {banned_plan}")
    run(repo, "git", "checkout", "-q", ".")

    # 5. .resx single-key edit (#8193) keeps only Greets.
    (repo / "Lib/Messages.resx").write_text((repo / "Lib/Messages.resx").read_text().replace("Hello", "Hi"))
    run_impact(repo, "index", "--configuration", "Release", "--no-build", env={"TUNIT_IMPACT_CACHE": str(cache_dir)})
    resx_plan, _ = run_impact(repo, "explain", "--base", "HEAD", "--semantic", "--reachable", "--configuration", "Release",
                              env={"TUNIT_IMPACT_CACHE": str(cache_dir)})
    if "Greets" not in resx_plan or any(t in resx_plan for t in ("Adds", "Pings", "ReadsCode", "Unrelated")):
        raise RuntimeError(f".resx edit kept wrong tests: {resx_plan}")
    run(repo, "git", "checkout", "-q", ".")

    # 6. Multi-project --impact-export <dir> (#8195) + replay on prebuilt host!
    lib_cs.write_text(lib_cs.read_text().replace("a + b", "b + a"))
    run(repo, "dotnet", "build", "SuiteA/SuiteA.csproj", "-c", "Release")
    run(repo, "dotnet", "build", "SuiteB/SuiteB.csproj", "-c", "Release")
    export_dir = temp / "exported-plans"
    export_json, _ = run_impact(repo, "list", "--base", "HEAD", "--configuration", "Release", "--no-build",
                                "--semantic", "--reachable", "--impact-export", str(export_dir), "--json",
                                env={"TUNIT_IMPACT_CACHE": str(cache_dir)})
    exported = {item["project"]: item for item in json.loads(export_json)}
    if exported["SuiteA/SuiteA.csproj"]["selectedTests"] != 1 or exported["SuiteA/SuiteA.csproj"]["empty"]:
        raise RuntimeError(f"Wrong SuiteA exported plan: {exported}")
    if not exported["SuiteB/SuiteB.csproj"]["empty"] or exported["SuiteB/SuiteB.csproj"]["selectedTests"] != 0:
        raise RuntimeError(f"Expected verified empty plan for SuiteB: {exported}")
    replay = run(repo, "dotnet", "SuiteA/bin/Release/net10.0/SuiteA.dll", "--impact-plan", exported["SuiteA/SuiteA.csproj"]["plan"])
    if "Replaying Impact plan SHA-256 " + exported["SuiteA/SuiteA.csproj"]["planSha256"] not in replay or "total: 1" not in replay:
        raise RuntimeError(f"Replaying exported plan did not select 1 test: {replay}")

    # Validation history cannot represent a set of projects, so a shadow run of several projects is refused.
    refused = subprocess.run(["dotnet", str(HOST), "impact", "--action", "run", "--shadow", "--project", "SuiteA/SuiteA.csproj",
                              "--project", "SuiteB/SuiteB.csproj", "--configuration", "Release", "--no-build"],
                             cwd=repo, capture_output=True, text=True, env={**os.environ, "TUNIT_IMPACT_CACHE": str(cache_dir)})
    if refused.returncode != 1 or "--shadow validates one --project" not in refused.stderr:
        raise RuntimeError(f"Expected multi-project shadow run to be refused (exit {refused.returncode}): {refused.stdout}{refused.stderr}")

    # 7. Concurrent runs sharing a fresh cache (#8197) share Lib's semantic index via single-flight locking.
    con_cache = temp / "concurrent-cache"
    run_impact(repo, "index", "--configuration", "Release", "--no-build", env={"TUNIT_IMPACT_CACHE": str(con_cache)})
    with ThreadPoolExecutor(max_workers=2) as pool:
        f_a = pool.submit(run_impact, repo, "explain", "--project", "SuiteA/SuiteA.csproj", "--base", "HEAD",
                          "--semantic", "--reachable", "--configuration", "Release", "--verbose",
                          env={"TUNIT_IMPACT_CACHE": str(con_cache)})
        f_b = pool.submit(run_impact, repo, "explain", "--project", "SuiteB/SuiteB.csproj", "--base", "HEAD",
                          "--semantic", "--reachable", "--configuration", "Release", "--verbose",
                          env={"TUNIT_IMPACT_CACHE": str(con_cache)})
        _, log_a = f_a.result()
        _, log_b = f_b.result()
    if not ("cache hits 1, cache misses 1" in log_a or "cache hits 1, cache misses 1" in log_b):
        raise RuntimeError(f"Expected concurrent run to reuse Lib's index via single-flight lock:\nA: {log_a}\nB: {log_b}")

    # 8. A scoped run that refreshes Lib's index must not consume the change that SuiteB's index was never rebound for.
    (repo / "Lib/Factory.cs").write_text("""namespace Lib;
public sealed class OldWorker { public int Run() => 1; }
public sealed class NewWorker { public int Run() => 2; }
public static class Factory { public static OldWorker Make() => new(); }
""")
    (repo / "SuiteB/Factory.cs").write_text("""using Lib;
public class SuiteBFactoryTests
{
    [Test] public async Task Makes() => await Assert.That(Factory.Make().Run()).IsPositive();
}""")
    commit(repo)
    run(repo, "dotnet", "build", "SuiteA/SuiteA.csproj", "-c", "Release")
    run(repo, "dotnet", "build", "SuiteB/SuiteB.csproj", "-c", "Release")
    scoped_cache = temp / "scoped-cache"
    run_impact(repo, "index", "--semantic", "--configuration", "Release", "--no-build", env={"TUNIT_IMPACT_CACHE": str(scoped_cache)})
    factory = repo / "Lib/Factory.cs"
    factory.write_text(factory.read_text().replace("public static OldWorker Make()", "public static NewWorker Make()"))
    run_impact(repo, "index", "--semantic", "--project", "SuiteA/SuiteA.csproj", "--configuration", "Release", "--no-build",
               env={"TUNIT_IMPACT_CACHE": str(scoped_cache)})
    run(repo, "git", "commit", "-qam", "Make returns NewWorker")
    factory.write_text(factory.read_text().replace("public int Run() => 2;", "public int Run() => 3;"))
    run_impact(repo, "index", "--configuration", "Release", "--no-build", env={"TUNIT_IMPACT_CACHE": str(scoped_cache)})
    scoped_plan, scoped_log = run_impact(repo, "explain", "--project", "SuiteB/SuiteB.csproj", "--base", "HEAD", "--semantic", "--reachable",
                                         "--configuration", "Release", "--verbose", env={"TUNIT_IMPACT_CACHE": str(scoped_cache)})
    if "Makes" not in scoped_plan:
        raise RuntimeError(f"SuiteB kept a binding to OldWorker.Run after a scoped run refreshed Lib: {scoped_plan}\n{scoped_log}")
    run(repo, "git", "checkout", "-q", ".")

    # 9. A formatting-only edit compiles Lib without its generators, so the warm compilation needs the cached GeneratedRegex body.
    patterns = repo / "Lib/Patterns.cs"
    patterns.write_text("""using System.Text.RegularExpressions;
namespace Lib;
public static partial class Patterns
{
    [GeneratedRegex("^a+$")]
    public static partial Regex Letters();
    public static bool Matches(string text) => Letters().IsMatch(text);
}
""")
    commit(repo)
    run(repo, "dotnet", "build", "SuiteA/SuiteA.csproj", "-c", "Release")
    run(repo, "dotnet", "build", "SuiteB/SuiteB.csproj", "-c", "Release")
    regex_cache = temp / "regex-cache"
    run_impact(repo, "index", "--semantic", "--configuration", "Release", "--no-build", env={"TUNIT_IMPACT_CACHE": str(regex_cache)})
    patterns.write_text(patterns.read_text().replace("    public static bool Matches", "\n    public static bool Matches"))
    run_impact(repo, "index", "--configuration", "Release", "--no-build", env={"TUNIT_IMPACT_CACHE": str(regex_cache)})
    _, regex_log = run_impact(repo, "explain", "--base", "HEAD", "--semantic", "--reachable", "--configuration", "Release", "--verbose",
                              env={"TUNIT_IMPACT_CACHE": str(regex_cache)})
    if "Cannot resolve" in regex_log or "workspace loads 0," not in regex_log:
        raise RuntimeError(f"Warm compilation lost Lib's generated regex after a formatting edit: {regex_log}")
    run(repo, "git", "checkout", "-q", ".")
    print("Verified priming, portable export/import, warm symbol-level hits, .resx, AdditionalFiles, multi-project plan export, concurrent cache locking, scoped index refreshes and warm generated trees.", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--benchmark", action="store_true")
    parser.add_argument("--build-host", type=Path, help="Build a packaged MTP test host for CI")
    args = parser.parse_args()
    if args.build_host:
        print(build_host(args.build_host.resolve())[0])
        raise SystemExit
    with tempfile.TemporaryDirectory(prefix="impact-checks-") as directory:
        HOST, feed, version = build_host(Path(directory))
        if args.benchmark:
            benchmark(Path(directory))
        else:
            standalone_cli(Path(directory), feed, version)
            native_publish(Path(directory), feed, version)
            semantic_release(Path(directory), feed, version)
            package_frameworks(Path(directory))
            component_plan(Path(directory))
            branches(Path(directory))
            build_variants(Path(directory), feed, version)
            parallel_suites(Path(directory))
            mutations(Path(directory))
            deletions(Path(directory))
            solution_filters(Path(directory))
            build_files(Path(directory))
            init_config(Path(directory))
            test_edits(Path(directory))
            application_edits(Path(directory))
            mixed_edits(Path(directory))
            messagepack_registrations(Path(directory))
            warm_cache_and_export(Path(directory), feed, version)
