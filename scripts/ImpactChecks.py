"""Run Impact mutation checks or report cold and warm graph timings in isolated Git repos."""
import argparse
import json
import os
import shutil
import subprocess
import tempfile
import time
from pathlib import Path
from xml.sax.saxutils import quoteattr

ROOT = Path(__file__).resolve().parents[1]
CLI = ROOT / "src/TUnit.Cli/bin/Release/net10.0/TUnit.Cli.dll"


def run(directory, *args, expected=0):
    result = subprocess.run(args, cwd=directory, capture_output=True, text=True, encoding="utf-8", errors="replace")
    if result.returncode != expected:
        raise RuntimeError(f"{args} exited {result.returncode}, expected {expected}\n{result.stdout}\n{result.stderr}")
    return result.stdout


def commit(repo):
    run(repo, "git", "init", "-q")
    run(repo, "git", "add", ".")
    run(repo, "git", "-c", "user.name=Impact", "-c", "user.email=test@example.invalid", "commit", "-qm", "baseline")


def project(repo, index):
    directory = repo / str(index)
    directory.mkdir()
    reference = (f'<ItemGroup><ProjectReference Include="../{index-1}/P{index-1}.csproj"/></ItemGroup>'
                 if index else "")
    (directory / f"P{index}.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework>'
        f'</PropertyGroup>{reference}</Project>')
    (directory / "A.cs").write_text(f"public static class A{index} {{ public static int Value() => 1; }}")


def impact(repo, *args, expected=0):
    return run(repo, "dotnet", str(CLI), "impact", *args, "--base", "HEAD", expected=expected)


def benchmark(temp):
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
    report = temp / "shadow.json"
    impact(repo, "run", "--shadow", "--report", str(report))
    source.write_text(source.read_text().replace("=> 1;", "=> 2;"))
    impact(repo, "run", "--shadow", "--report", str(report), expected=2)
    result = json.loads(report.read_text())
    if not (result["complete"] and result["failures"] == 4 and result["selected"] == 4
            and len(result["missed"]) == 2 and all("IncorrectLink" in test for test in result["missed"])):
        raise RuntimeError(result)
    plan = json.loads(impact(repo, "list", "--json"))
    if len(plan) != 2 or any("validation policy" not in p["reason"] for p in plan):
        raise RuntimeError(plan)
    print("Detected the deliberately broken link and required a full run.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--benchmark", action="store_true")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="impact-checks-") as directory:
        (benchmark if args.benchmark else mutations)(Path(directory))
