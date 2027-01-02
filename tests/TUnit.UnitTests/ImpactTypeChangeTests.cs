extern alias analysis;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using analysis::TUnit.ImpactAnalysis;
using ProjectInfo = analysis::TUnit.ImpactAnalysis.ProjectInfo;
using ImpactTest = analysis::TUnit.Engine.ImpactData.ImpactTest;

namespace TUnit.UnitTests;

/// <summary>Changes that mix projects, languages and edits outside method bodies, judged with --semantic --reachable.</summary>
public class ImpactTypeChangeTests
{
    private const string Library = """
        namespace Lib;
        public static class Adder { public static int Add(int a, int b) => a + b; }
        public static class Multiplier { public static int Multiply(int a, int b) => a * b; }
        """;

    private const string Report = """
        namespace Lib;
        public sealed class Report
        {
            private readonly string _title = "report";
            public string Title() => _title;
        }
        """;

    private const string Suite = """
        using Lib;
        using TUnit.Core;
        namespace Suite;
        public class AdderTests { [Test] public void Adds() => Adder.Add(1, 2); }
        public class OtherTests
        {
            [Test] public void Multiplies() => Multiplier.Multiply(2, 3);
            [Test] public void Title() => new Report().Title();
            [Test] public void Unrelated() => "a".ToString();
        }
        """;

    // A checkout on Windows can give these literals other line endings than the edits search for.
    private static readonly Dictionary<string, string> Files = new[] { ("Lib.cs", Library), ("Report.cs", Report), ("Suite.cs", Suite) }
        .ToDictionary(file => file.Item1, file => file.Item2.ReplaceLineEndings("\n"));

    /// <summary>Returns the methods of the tests that stay selected, or "all" when the analysis gives up.</summary>
    /// <param name="references">Assemblies that the code references besides the fixture.</param>
    /// <param name="reasons">Receives why each kept test is kept, by its method.</param>
    private static string Select(Dictionary<string, string> before, Dictionary<string, string> after, string[]? others = null,
        ImpactConfig? config = null, bool types = true, MetadataReference[]? references = null, Dictionary<string, string>? reasons = null,
        OutputKind outputKind = OutputKind.DynamicallyLinkedLibrary)
    {
        var changes = before.Keys.Union(after.Keys).Where(file => before.GetValueOrDefault(file) != after.GetValueOrDefault(file)).Concat(others ?? []).ToArray();
        ProjectInfo library = new("Lib.csproj") { Assemblies = { "Fixture" } };
        ProjectInfo suite = new("Suite.csproj") { Assemblies = { "Fixture" }, IsTest = true, References = { "Lib.csproj" } };
        foreach (var file in before.Keys.Union(after.Keys))
        {
            (file.StartsWith("Suite", StringComparison.Ordinal) ? suite : library).Inputs.Add(file);
        }

        library.Inputs.Add("settings.json");
        var source = new SourceImpact();
        foreach (var file in changes)
        {
            source.Read(file, file.EndsWith(".cs", StringComparison.Ordinal) ? before.GetValueOrDefault(file) : null, after.GetValueOrDefault(file), types);
        }

        var compilation = CSharpCompilation.Create("Fixture", after.Select(file => CSharpSyntaxTree.ParseText(file.Value, path: Path.GetFullPath(file.Key))),
            [.. ImpactReachabilityTests.References, .. references ?? []], new CSharpCompilationOptions(outputKind, allowUnsafe: true));
        if (compilation.GetDiagnostics().FirstOrDefault(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error) is { } error)
        {
            throw new InvalidOperationException(error.ToString());
        }

        var (index, _) = WorkspaceAnalysis.Refresh(compilation, null, WorkspaceAnalysis.HashFiles(compilation, default), default, reachable: true);
        foreach (var (path, part) in index.Files)
        {
            source.MergeFile("Fixture", part.Index, part.Reach ?? [], compilation: compilation,
                path: WorkspaceCache.NormalizePath(path, Directory.GetCurrentDirectory()));
        }

        WorkspaceAnalysis.ResolveChanges(source, compilation, new HashSet<string>(), default);
        config ??= new();
        ProjectInfo[] projects = [library, suite];
        var active = new HashSet<string>();
        var build = Impact.Analyze(projects, config, changes, active);
        var planner = new TestPlanner(projects, config, build, active.ToHashSet(), changes, source, false, true);
        var confined = planner.OnlyTestSourcesChanged(suite);
        var setup = planner.SetupMayReachChange(suite, confined);
        var tests = compilation.SyntaxTrees.Select(tree => compilation.GetSemanticModel(tree))
            .SelectMany(model => model.SyntaxTree.GetRoot().DescendantNodes().Select(node => model.GetDeclaredSymbol(node)).OfType<IMethodSymbol>())
            .Where(method => method.GetAttributes().Any(attribute => attribute.AttributeClass?.Name == "TestAttribute")).ToArray();
        var kept = tests.Where(test => planner.Reason(suite, new ImpactTest(test.Name, test.ContainingType.ToDisplayString(), test.Name, []), [],
            testEdits: confined && !setup, sharedSetup: setup) is { } reason && (reasons == null || reasons.TryAdd(test.Name, reason) || true))
            .Select(test => test.Name).Order(StringComparer.Ordinal).ToArray();
        return kept.Length == tests.Length && tests.Length > 1 ? "all" : string.Join(",", kept);
    }

    private static Dictionary<string, string> Edit(Dictionary<string, string> files, params (string File, string Old, string New)[] edits)
    {
        var result = new Dictionary<string, string>(files);
        foreach (var (file, old, text) in edits)
        {
            result[file] = result[file].Contains(old) ? result[file].Replace(old, text) : throw new InvalidOperationException("Nothing to replace: " + old);
        }

        return result;
    }

    private static readonly (string, string, string) Body = ("Lib.cs", "a + b", "b + a");

    [Test]
    public async Task Application_And_Test_Edits_Select_The_Union()
    {
        await Assert.That(Select(Files, Edit(Files, Body))).IsEqualTo("Adds");
        await Assert.That(Select(Files, Edit(Files, ("Suite.cs", "Adder.Add(1, 2)", "Adder.Add(2, 2)")))).IsEqualTo("Adds");
        await Assert.That(Select(Files, Edit(Files, Body, ("Suite.cs", "Adder.Add(1, 2)", "Adder.Add(2, 2)")))).IsEqualTo("Adds");
        await Assert.That(Select(Files, Edit(Files, Body, ("Suite.cs", "Adder.Add(1, 2); }", "Adder.Add(1, 2); [Test] public void Added() => \"b\".ToString(); }"))))
            .IsEqualTo("Added,Adds");
        // A test that the application edit cannot reach is still selected for its own edit.
        await Assert.That(Select(Files, Edit(Files, Body, ("Suite.cs", "\"a\"", "\"b\"")))).IsEqualTo("Adds,Unrelated");
        // A hook that every test runs.
        var hooked = new Dictionary<string, string>(Files) { ["SuiteHooks.cs"] = "using TUnit.Core; public class Hooks { [BeforeEvery(HookType.Test)] public static void Setup() { } }" };
        await Assert.That(Select(hooked, Edit(hooked, Body, ("SuiteHooks.cs", "{ } }", "{ _ = 1; } }")))).IsEqualTo("all");
    }

    [Test]
    public async Task A_File_No_Project_Uses_Does_Not_Widen_Selection()
    {
        var config = new ImpactConfig { Components = { ["web"] = new Component { Files = ["web/**"] } } };
        await Assert.That(Select(Files, Edit(Files, Body), ["web/app.ts"], config)).IsEqualTo("Adds");
        await Assert.That(Select(Files, Edit(Files, ("Suite.cs", "Adder.Add(1, 2)", "Adder.Add(2, 2)")), ["web/app.ts"], config, types: false)).IsEqualTo("Adds");
        // The library embeds or copies this file.
        await Assert.That(Select(Files, Edit(Files, Body), ["settings.json"])).IsEqualTo("all");
        // Tests without a link in a linked suite run whenever the component changes.
        config = new ImpactConfig { Components = { ["web"] = new Component { Files = ["web/**"], Tests = ["Suite.csproj"] } } };
        await Assert.That(Select(Files, Edit(Files, Body), ["web/app.ts"], config)).IsEqualTo("all");
    }

    [Test]
    [Arguments("unused import", "namespace Lib;\npublic sealed", "using System.Text;\nnamespace Lib;\npublic sealed", "Adds")]
    [Arguments("field and method", "public string Title()", "private int _count; public int Count() => _count; public string Title()", "Adds,Title")]
    [Arguments("initializer", "\"report\"", "\"summary\"", "Adds,Title")]
    [Arguments("constructor", "public string Title()", "public Report() { } public string Title()", "Adds,Title")]
    [Arguments("unrelated generic helper", "public string Title()", "private sealed record Entry<T>(T Value); public string Title()", "Adds")]
    [Arguments("comment", "public string Title()", "/* title */ public string Title()", "Adds")]
    public async Task Edits_Outside_Method_Bodies_Select_The_Users_Of_The_Type(string scenario, string old, string text, string expected)
    {
        await Assert.That(Select(Files, Edit(Files, Body, ("Report.cs", old, text)))).IsEqualTo(expected).Because(scenario);
        // An added nested type leaves its container unchanged. Without --reachable nothing can follow the uses of a type.
        if (scenario != "comment")
        {
            await Assert.That(Select(Files, Edit(Files, Body, ("Report.cs", old, text)), types: false)).IsEqualTo("all").Because(scenario);
        }
    }

    // "Uses" must stay selected, and "Other" must not.
    [Test]
    [Arguments("constant", "public static class Limits { public const int Max = 1; }", "= 1", "= 2", "_ = Limits.Max;")]
    [Arguments("constant behind a constant", "public static class Limits { public const int Max = 1; } public static class Page { public const int Size = Limits.Max * 2; }",
        "= 1", "= 2", "_ = Page.Size;")]
    [Arguments("constant in an attribute", "public static class Limits { public const string Name = \"a\"; } [System.ComponentModel.Description(Limits.Name)] public class Page { }",
        "\"a\"", "\"b\"", "_ = new Page();")]
    [Arguments("enum value", "public enum Color { Red, Blue }", "Red, Blue", "Blue, Red", "_ = Color.Red;")]
    [Arguments("enum value behind a constant", "public static class Limits { public const int Max = 1; } public enum Color { Red = Limits.Max }", "= 1", "= 2", "_ = Color.Red;")]
    [Arguments("default argument", "public static class Run { public static void Go(int count = 1) { } }", "= 1", "= 2", "Run.Go();")]
    [Arguments("property of a record", "public record Item(int Id);", "int Id", "int Id, int Count = 1", "_ = new Item(1);")]
    [Arguments("base class", "public class Base { public int A = 1; } public class Derived : Base { }", "= 1", "= 2", "_ = new Derived();")]
    [Arguments("interface of a type", "public interface IShape { int Sides => 1; } public class Square : IShape { }", "=> 1; }", "=> 1; int Angles => 1; }", "_ = new Square();")]
    [Arguments("generic type", "public class Box<T> { public T Value = default!; public int Size() => 1; }", "=> 1", "=> 2", "_ = new Box<int>().Size();")]
    [Arguments("generic type argument", "public class Box<T> { } public class Item { public int A = 1; }", "= 1", "= 2", "_ = new Box<Item>();")]
    [Arguments("type argument of a containing type", "public class Outer<T> where T : new() { public class Nested { public string Value() => new T().ToString()!; } } " +
        "public class Text { } public class Marker : Text { } public class Derived : Outer<Marker>.Nested { }", "class Marker : Text", "class Marker", "_ = new Derived().Value();")]
    [Arguments("delegate", "public delegate void Run(int a); public static class Runs { public static Run Get() => null!; }", "Run(int a)", "Run(long a)", "_ = Runs.Get();")]
    [Arguments("return type of a delegate", "public class Payload { public int A; } public delegate Payload Callback();", "int A;", "int A; public int B;",
        "_ = typeof(Callback).GetMethod(\"Invoke\")!.ReturnType.GetFields().Length;")]
    [Arguments("parameter of a delegate", "public class Payload { public int A; } public delegate void Callback(Payload[] items);", "int A;", "int A; public int B;",
        "_ = typeof(Callback).GetMethod(\"Invoke\")!.GetParameters().Length;")]
    [Arguments("removed nested type", "public class Outer { public class Inner { public int Value; } public class Kept { } }", "public class Inner { public int Value; }", "",
        "_ = typeof(Outer).GetNestedTypes().Length;")]
    [Arguments("removed nested type with only methods", "public class Outer { public class Inner { public int Get() => 1; } public class Kept { } }", "public class Inner { public int Get() => 1; }", "",
        "_ = typeof(Outer).GetNestedTypes().Length;")]
    [Arguments("removed method", "public class Outer { public int Get() => 1; public int Kept() => 1; }", "public int Get() => 1;", "", "_ = typeof(Outer).GetMethods().Length;")]
    [Arguments("added nested type behind a library", "public class Outer { public class Kept { } }", "public class Kept { }", "public class Kept { } public class Inner { public int Value; }",
        "ThirdParty.Library.Use(typeof(Outer));")]
    [Arguments("added empty nested type behind a library", "public class Outer { public class Kept { } }", "public class Kept { }", "public class Kept { } public class Inner { }",
        "ThirdParty.Library.Use(typeof(Outer));")]
    [Arguments("added type nested twice behind a library", "public class Outer { public class Kept { } }", "public class Kept { }", "public class Kept { public class Inner { public int Value; } }",
        "ThirdParty.Library.Use(typeof(Outer));")]
    [Arguments("removed nested type behind a library", "public class Outer<T> { public class Inner { public int Value; } public class Kept { } }", "public class Inner { public int Value; }", "",
        "ThirdParty.Library.Use(typeof(Outer<int>));")]
    [Arguments("added nested type", "public class Outer { public class Kept { } }", "public class Kept { }", "public class Kept { } public class Inner { public int Value; }",
        "_ = typeof(Outer).GetNestedTypes().Length;")]
    [Arguments("function pointer in a delegate", "public class Payload { public int A; } public unsafe delegate delegate*<Payload, void> Callback();", "int A;", "int A; public int B;",
        "_ = typeof(Callback).GetMethod(\"Invoke\")!.ReturnType.GetFunctionPointerParameterTypes()[0].GetFields().Length;")]
    [Arguments("type only tested for", "public class Item { public int A = 1; }", "= 1", "= 2", "object o = 1; _ = o is Item;")]
    [Arguments("overload that wins now", "public static class Run { public static void Go(long a) { } }", "{ } }", "{ } public static void Go(int a) { } }", "Run.Go(1);")]
    [Arguments("extension that wins now", "public static class Run { public static void Go(this object a) { } } public static class More { }",
        "class More { }", "class More { public static void Go(this string a) { } }", "\"a\".Go();")]
    [Arguments("removed extension", "public static class Run { public static void Go(this object a) { } } public static class More { public static void Go(this string a) { } }",
        "class More { public static void Go(this string a) { } }", "class More { }", "\"a\".Go();")]
    [Arguments("nested type", "public class Outer { public class Inner { public int A = 1; } }", "= 1", "= 2", "_ = new Outer.Inner();")]
    [Arguments("value kept in another type", "public class Item { public int A = 1; } public class Holder { public Item? Item { get; set; } }", "= 1", "= 2",
        "ThirdParty.Library.Use(typeof(Holder));")]
    public async Task A_Type_Edit_Selects_Everything_That_Uses_The_Type(string scenario, string code, string old, string text, string use)
    {
        var files = new Dictionary<string, string>
        {
            ["Code.cs"] = "namespace Lib;\n" + code,
            ["Suite.cs"] = "using Lib; using TUnit.Core; public class Tests { [Test] public void Uses() { " + use + " } }",
            ["SuiteOther.cs"] = "using TUnit.Core; public class OtherTests { [Test] public void Other() { } }"
        };
        await Assert.That(Select(files, Edit(files, ("Code.cs", old, text)))).IsEqualTo("Uses").Because(scenario);
    }

    // The edit only adds code, and the test never names what it adds.
    [Test]
    [Arguments("handler found by scanning", "public interface IHandler { } public static class Scan { public static int Count() => typeof(IHandler).Assembly.GetTypes().Length; }",
        "public interface IHandler { }", "public interface IHandler { } public class Added : IHandler { }", "Scan.Count();")]
    [Arguments("override in a class between", "public class Base { public virtual int Get() => 1; } public class Middle : Base { } public class Last : Middle { }",
        "class Middle : Base { }", "class Middle : Base { public override int Get() => 2; }", "_ = new Last().Get();")]
    [Arguments("override behind a factory", "public class Base { public virtual int Get() => 1; } public class Other : Base { } public static class Make { public static Base One() => new Other(); }",
        "class Other : Base { }", "class Other : Base { public override int Get() => 2; }", "_ = Make.One().Get();")]
    [Arguments("static constructor", "public static class Run { public static void Go() { } }", "{ public static void Go", "{ static Run() { } public static void Go", "Run.Go();")]
    [Arguments("implicit conversion", "public class Text { } public static class Run { public static void Go(object a) { } public static void Go(Text a) { } }",
        "class Text { }", "class Text { public static implicit operator Text(int a) => new(); }", "Run.Go(1);")]
    [Arguments("equality", "public class Item { } public static class Run { public static bool Go(object a, object b) => a.Equals(b); }",
        "class Item { }", "class Item { public override bool Equals(object? a) => true; public override int GetHashCode() => 1; }", "Run.Go(new Item(), new Item());")]
    public async Task Added_Code_Selects_The_Tests_That_Can_Run_It(string scenario, string code, string old, string text, string use)
    {
        var files = new Dictionary<string, string>
        {
            ["Code.cs"] = "namespace Lib;\n" + code,
            ["Suite.cs"] = "using Lib; using TUnit.Core; public class Tests { [Test] public void Uses() { " + use + " } }",
            ["SuiteOther.cs"] = "using TUnit.Core; public class OtherTests { [Test] public void Other() { } }"
        };
        var selected = Select(files, Edit(files, ("Code.cs", old, text)));
        await Assert.That(selected is "Uses" or "all").IsTrue().Because(scenario + " selected '" + selected + "'");
    }

    [Test]
    [Arguments("[TUnit.Core.Before(TUnit.Core.HookType.TestSession)]")]
    [Arguments("[TUnit.Core.Before(TUnit.Core.HookType.Assembly)]")]
    [Arguments("[TUnit.Core.BeforeEvery(TUnit.Core.HookType.Test)]")]
    [Arguments("[System.Runtime.CompilerServices.ModuleInitializer]")]
    public async Task An_Added_Global_Hook_Selects_Every_Test(string attribute)
    {
        var files = new Dictionary<string, string>(Files) { ["SuiteHooks.cs"] = "public class Hooks { }" };
        var edited = Edit(files, ("SuiteHooks.cs", "{ }", "{ " + attribute + " public static void Setup() { } }"));
        await Assert.That(Select(files, edited)).IsEqualTo("all");
        await Assert.That(Select(files, Edit(edited, Body))).IsEqualTo("all");
    }

    [Test]
    [Arguments("added type hides another", "namespace Lib.Inner { public class Unused { } }", "public class Unused { }", "public class Unused { } public class Item { public int B = 1; }")]
    [Arguments("removed type uncovers another", "namespace Lib.Inner { public class Unused { } public class Item { public int B = 1; } }", "public class Item { public int B = 1; }", "")]
    public async Task A_Name_That_Can_Bind_Elsewhere_Selects_The_Code_That_Mentions_It(string scenario, string code, string old, string text)
    {
        var files = new Dictionary<string, string>
        {
            ["Item.cs"] = "namespace Lib { public class Item { } }",
            ["User.cs"] = "namespace Lib.Inner { public static class User { public static object Make() => new Item(); } }",
            ["Code.cs"] = code,
            ["Suite.cs"] = "using TUnit.Core; public class Tests { [Test] public void Uses() => Lib.Inner.User.Make(); [Test] public void Other() { } }"
        };
        await Assert.That(Select(files, Edit(files, ("Code.cs", old, text)))).IsEqualTo("Uses").Because(scenario);
    }

    [Test]
    [Arguments("global using", "class A { }", "global using System.Linq; class A { }")]
    [Arguments("assembly attribute", "class A { }", "[assembly: System.CLSCompliant(false)] class A { }")]
    [Arguments("conditional code", "class A { }", "#if DEBUG\n#endif\nclass A { int a; }")]
    [Arguments("removed session hook", "class A { [TUnit.Core.Before(TUnit.Core.HookType.TestSession)] public static void Setup() { } }", "class A { }")]
    [Arguments("removed global hook", "class A { [TUnit.Core.BeforeEvery(TUnit.Core.HookType.Test)] public static void Setup() { } }", "class A { }")]
    [Arguments("removed hook behind an alias", "using Setup = TUnit.Core.BeforeEveryAttribute; class A { [Setup(TUnit.Core.HookType.Test)] public static void Run() { } }",
        "using Setup = TUnit.Core.BeforeEveryAttribute; class A { }")]
    [Arguments("removed hook behind an alias for a known name", "using Test = TUnit.Core.BeforeAttribute; class A { [Test(TUnit.Core.HookType.TestSession)] public static void Run() { } }",
        "using Test = TUnit.Core.BeforeAttribute; class A { }")]
    [Arguments("removed write to static state", "public static class Cache { public static int Value; } public class Writer { public void Write() { Cache.Value = 1; } public int Read() => Cache.Value; }",
        "public static class Cache { public static int Value; } public class Writer { int _a; public void Write() { } public int Read() => Cache.Value; }")]
    [Arguments("import of one block of a namespace", "namespace N { using System.Text; class A { } } namespace N { using System.Text; class B { } }",
        "namespace N { class A { } } namespace N { using System.Text; class B { } }")]
    [Arguments("import moved between blocks of a namespace", "namespace N { using System.Text; class A { } } namespace N { class B { } }",
        "namespace N { class A { } } namespace N { using System.Text; class B { } }")]
    [Arguments("removed module initializer", "class A { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Setup() { } }", "class A { }")]
    [Arguments("removed implicit conversion", "public class A { public static implicit operator A(string a) => new(); }", "public class A { }")]
    [Arguments("removed model configuration", "class A : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<int> { public void Configure(int b) { } }", "class A { }")]
    [Arguments("static state", "public static class A { public static int Value = 1; }", "public static class A { public static int Value = 2; }")]
    public async Task An_Edit_That_Can_Reach_Code_Without_Naming_A_Type_Keeps_The_Project(string scenario, string before, string after)
    {
        var files = new Dictionary<string, string>(Files) { ["Code.cs"] = before };
        await Assert.That(Select(files, new(files) { ["Code.cs"] = after })).IsEqualTo("all").Because(scenario);
    }

    private const string Extensions = "namespace First { public static class A { public static int Size(this object a) => 1; } public class Tool { } } " +
        "namespace Second { public static class B { public static int Size(this string a) => 2; public static int Unused(this int a) => 3; } public class Extra { } }";

    [Test]
    [Arguments("added import wins", "using First;", "using First; using Second;", "Uses")]
    [Arguments("removed import lost", "using First; using Second;", "using First;", "Uses")]
    [Arguments("import without effect", "using First;", "using First; using System.Text;", "")]
    [Arguments("order", "using First; using Second;", "using Second; using First;", "")]
    [Arguments("alias", "using First; using Tool = First.Tool;", "using First; using Tool = System.Text.StringBuilder;", "Uses,Tools")]
    public async Task An_Import_Only_Matters_Where_It_Changes_A_Binding(string scenario, string before, string after, string expected)
    {
        const string code = " namespace Lib { public static class Sizes { public static int Get() => \"a\".Size(); } public static class Tools { public static object Make() => new Tool(); } }";
        var files = new Dictionary<string, string>
        {
            ["Extensions.cs"] = Extensions,
            ["Code.cs"] = before + code,
            ["Suite.cs"] = "using TUnit.Core; public class Tests { [Test] public void Uses() => Lib.Sizes.Get(); [Test] public void Tools() => Lib.Tools.Make(); [Test] public void Other() { } }"
        };
        // The alias only names Tool.
        await Assert.That(Select(files, new(files) { ["Code.cs"] = after + code })).IsEqualTo(scenario == "alias" ? "Tools" : expected).Because(scenario);
    }

    [Test]
    public async Task A_Changed_Source_Generator_Keeps_The_Project()
    {
        // No test calls a generator, but its output can be part of any of them.
        ProjectInfo[] projects =
        [
            new("Generator.csproj") { Inputs = { "Generator.cs" } },
            new("Lib.csproj") { References = { "Generator.csproj" }, BuildReferences = { "Generator.csproj" } },
            new("Suite.csproj") { IsTest = true, References = { "Lib.csproj" } },
            new("Generator.Tests.csproj") { IsTest = true, References = { "Generator.csproj" } },
            // This project loads the generator, and also uses code that it generates.
            new("Both.Tests.csproj") { IsTest = true, References = { "Generator.csproj", "Lib.csproj" } }
        ];
        var scope = new ChangeScope(projects, ["Generator.cs"], new SourceImpact());
        await Assert.That(scope.Opaque(projects[2])).IsTrue();
        await Assert.That(scope.Opaque(projects[3])).IsFalse();
        await Assert.That(scope.Opaque(projects[4])).IsTrue();
        await Assert.That(new ChangeScope(projects, ["Other.cs"], new SourceImpact()).Opaque(projects[2])).IsFalse();
    }

    [Test]
    public async Task A_Global_Import_Ignores_A_Nested_Namespace_Of_That_Name()
    {
        const string code = "using Alt; namespace N { using System; public static class Make { public static object One() => new Item(); } }";
        var files = new Dictionary<string, string>
        {
            ["Items.cs"] = "namespace Alt { public class Item { } } namespace Tools { public class Item { } } namespace N.Tools { public class Unused { } }",
            ["Code.cs"] = code,
            ["Suite.cs"] = "using TUnit.Core; public class Tests { [Test] public void Uses() => N.Make.One(); [Test] public void Other() { } }"
        };
        await Assert.That(Select(files, new(files) { ["Code.cs"] = code.Replace("using System;", "using System; using global::Tools;") })).IsEqualTo("Uses");
    }

    [Test]
    [Arguments("configuration through a base class", "ConfigurationBase<Order>", true, "all")]
    [Arguments("base class of the project", "Plain", true, "Uses")]
    [Arguments("base type of a library that configures nothing", "System.Collections.Generic.List<Order>", true, "Uses")]
    [Arguments("library type with the name of a project type", "Vendor.Plain", true, "all")]
    [Arguments("imported type with the name of a type elsewhere", "Elsewhere", true, "all")]
    [Arguments("generic type with the name of another type", "Plain<Order>", true, "all")]
    [Arguments("no model to configure", "ConfigurationBase<Order>", false, "Uses")]
    public async Task A_Removed_Type_Can_Have_Configured_A_Model(string scenario, string type, bool buildsModel, string expected)
    {
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = "namespace Lib { public class Order { } public class Plain { } namespace Other { public class Elsewhere { } } public static class Adder { public static int Add(int a, int b) => a + b; } " +
                "public abstract class ConfigurationBase<T> : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<T> { public void Configure(T builder) { } } }",
            ["Model.cs"] = "public static class Model { public static void Build() { " +
                (buildsModel ? "new Microsoft.EntityFrameworkCore.ModelBuilder().ApplyConfigurationsFromAssembly(typeof(Model).Assembly);" : "") + " } }",
            ["Removed.cs"] = "namespace Lib; public class Removed : " + type + " { }",
            ["Suite.cs"] = "using TUnit.Core; public class Tests { [Test] public void Uses() => Lib.Adder.Add(1, 2); [Test] public void Builds() => Model.Build(); }",
            ["SuiteOther.cs"] = "using TUnit.Core; public class OtherTests { [Test] public void Other() { } }"
        };
        var after = Edit(files, Body);
        after.Remove("Removed.cs");
        await Assert.That(Select(files, after)).IsEqualTo(expected).Because(scenario);
    }

    [Test]
    [Arguments("alias", "using Parent = Lib.ConfigurationBase<Lib.Order>;", "using Parent = Lib.Plain;", "class Second : Hidden { }", "", "all")]
    [Arguments("alias that no base list uses", "using Parent = Lib.ConfigurationBase<Lib.Order>; using Tool = Lib.Order;", "using Parent = Lib.ConfigurationBase<Lib.Order>; using Tool = Lib.Plain;", "class Second : Hidden { }", "", "")]
    [Arguments("added type that hides the base", "using Parent = System.Object;", "using Parent = System.Object;", "class Second : Hidden { }", "namespace Suite.Inner { public class Hidden { } }", "all")]
    [Arguments("added type that hides the base of an edited type", "using Parent = System.Object;", "using Parent = System.Object;", "class Second : Hidden { int _a; }",
        "namespace Suite.Inner { public class Hidden { } }", "all")]
    [Arguments("added type that hides the target of an alias", "using Parent = System.Object;", "using Parent = System.Object;", "class Second : Hidden { }",
        "namespace Suite.Inner { public class Aliased { } }", "all")]
    [Arguments("added partial declaration of an existing type", "using Parent = System.Object;", "using Parent = System.Object;", "class Second : Hidden { }",
        "namespace Suite.Inner { public class Other { } public partial class Third { } }", "all")]
    [Arguments("added base with the name of a kept one", "using Parent = System.Object;", "using Parent = System.Object;", "class Second : Hidden, Hidden<int> { }",
        "namespace Suite.Inner { public class Hidden { } public interface Hidden<T> { } }", "all")]
    [Arguments("added type with an added base", "using Parent = System.Object;", "using Parent = System.Object;", "class Second : Hidden { }",
        "namespace Suite.Inner { public interface IAdded { } public class Added : IAdded { } }", "")]
    [Arguments("added base of an existing type", "using Parent = System.Object;", "using Parent = System.Object;", "class Second : Hidden, IAdded { }",
        "namespace Suite.Inner { public interface IAdded { } }", "Builds")]
    [Arguments("added type that hides nothing", "using Parent = System.Object;", "using Parent = System.Object;", "class Second : Hidden { }", "namespace Suite.Inner { public class Unrelated { } }", "")]
    public async Task An_Unchanged_Base_List_Can_Stop_Naming_A_Model_Configuration(string scenario, string before, string after, string second, string code, string expected)
    {
        const string types = " namespace Suite.Inner { public class Configuration : Parent { } public class Second : Hidden { } public partial class Third : Other { } }";
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = "namespace Lib { public class Order { } public class Plain { } " +
                "public abstract class ConfigurationBase<T> : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<T> { public void Configure(T builder) { } } } " +
                "namespace Suite { public class Hidden : Lib.ConfigurationBase<Lib.Order> { } public class Other : Lib.ConfigurationBase<Lib.Order> { } public class Aliased : Lib.ConfigurationBase<Lib.Order> { } }",
            ["Configuration.cs"] = before + types,
            ["Alias.cs"] = "namespace Suite.Inner { using Alias = Aliased; public class Fourth : Alias { } }",
            ["Code.cs"] = "",
            ["Suite.cs"] = "using TUnit.Core; public class Tests { [Test] public void Builds() => " +
                "new Microsoft.EntityFrameworkCore.ModelBuilder().ApplyConfigurationsFromAssembly(typeof(Lib.Order).Assembly); }",
            ["SuiteOther.cs"] = "using TUnit.Core; public class OtherTests { [Test] public void Other() { } }"
        };
        var selected = Select(files, new(files) { ["Configuration.cs"] = after + types.Replace("class Second : Hidden { }", second), ["Code.cs"] = code });
        await Assert.That(selected).IsEqualTo(expected).Because(scenario);
    }

    [Test]
    [Arguments("argument with the name written in full", "", "", "Base<Order>(() => new Order())", "Base<Order>(() => new Lib.Clocks.Clock())", "Creates")]
    [Arguments("argument through an added import", "", "using Lib.Clocks;", "Base<Order>(() => new Order())", "Base<Order>(() => new Clock())", "Creates")]
    [Arguments("unchanged argument through an alias", "using Tool = Lib.Order;", "using Tool = Lib.Clocks.Clock;", "Base<Order>(() => new Tool())", "Base<Order>(() => new Tool())", "Creates")]
    [Arguments("argument of a configuration", "using Tool = Lib.Order;", "using Tool = Lib.Clocks.Clock;", "ConfigurationBase<Order>(() => new Tool())", "ConfigurationBase<Order>(() => new Tool())", "Builds,Creates")]
    [Arguments("type argument of the base", "using Tool = Lib.Order;", "using Tool = Lib.Clocks.Clock;", "Base<Tool>(() => new Order())", "Base<Tool>(() => new Order())", "all")]
    public async Task An_Import_Removes_No_Base_When_It_Only_Changes_The_Base_Call(string scenario, string before, string after, string old, string text, string expected)
    {
        static string Code(string imports, string type) => imports + " namespace Lib { public sealed class Fixture() : " + type + " { } }";
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = "namespace Lib { public class Order { } public abstract class Base<T>(System.Func<object> create) { public object Create() => create(); } " +
                "public abstract class ConfigurationBase<T>(System.Func<object> create) : Base<T>(create), Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<T> { public void Configure(T builder) { } } } " +
                "namespace Lib.Clocks { public class Clock { } }",
            ["Code.cs"] = Code(before, old),
            ["Suite.cs"] = "using TUnit.Core; public class Tests { [Test] public void Creates() => new Lib.Fixture().Create(); [Test] public void Builds() => " +
                "new Microsoft.EntityFrameworkCore.ModelBuilder().ApplyConfigurationsFromAssembly(typeof(Lib.Order).Assembly); }",
            ["SuiteOther.cs"] = "using TUnit.Core; public class OtherTests { [Test] public void Other() { } }"
        };
        await Assert.That(Select(files, new(files) { ["Code.cs"] = Code(after, text) })).IsEqualTo(expected).Because(scenario);
    }

    [Test]
    [Arguments("new type", "", "public class New : IStart { }", "", "", "")]
    [Arguments("new nested type", "public class Outer { }", "public class Outer { public class New : IStart { } }", "", "", "")]
    [Arguments("new generic type", "", "public class New<T> : Start<T> { }", "", "", "")]
    [Arguments("type argument of the base of a new type", "", "public class New : Start<IStart> { }", "", "", "")]
    [Arguments("new type whose base has nested types", "", "public class New : Shared { }", "", "", "")]
    [Arguments("new configuration", "", "public class New : ConfigurationBase<Lib.Order> { }", "", "", "Builds")]
    [Arguments("rebound base", "public class Fixture : Other { }", "public class Fixture : Other { }", "", "", "all")]
    [Arguments("rebound base of a nested type", "public class Outer { public class Fixture : Other { } }", "public class Outer { public class Fixture : Other { } }", "", "", "all")]
    [Arguments("rebound base beside a new generic type of that name", "public class Fixture : Other { }", "public class Fixture : Other { } public class Fixture<T> : IStart { }", "", "", "all")]
    [Arguments("existing type gains the imported base", "public class Fixture { }", "public class Fixture : IStart { }", "", "", "all")]
    [Arguments("existing type gains the imported base and another", "public class Outer { public class Fixture : Hidden { } }", "public class Outer : Holder, IStart { public class Fixture : Hidden { } }", "", "", "all")]
    [Arguments("existing type gains a base beside a new type", "public class Outer { public class Fixture : Hidden { } }", "public class Outer : Holder { public class Fixture : Hidden { } } public class New : IStart { }", "", "", "all")]
    [Arguments("partial type gains a base beside a new type", "public partial class Outer { public class Fixture : Hidden { } }",
        "public partial class Outer : Holder { public class Fixture : Hidden { } } public class New : IStart { }", "", "", "all")]
    [Arguments("new part of an existing type", "", "public partial class Outer : IStart { }", "public partial class Outer { }", "public partial class Outer { }", "all")]
    [Arguments("new part in another file gains a base", "public partial class Outer { public class Fixture : Hidden { } }", "public partial class Outer { public class Fixture : Hidden { } } public class New : IStart { }",
        "", "public partial class Outer : Holder { }", "all")]
    [Arguments("existing type in another file gains the new type as a base", "", "public class Middle : Holder, IStart { }",
        "public class Outer { public class Fixture : Hidden { } }", "public class Outer : Middle { public class Fixture : Hidden { } }", "all")]
    [Arguments("existing type in another file gains a base", "", "public class New : IStart { }",
        "public class Outer { public class Fixture : Hidden { } }", "public class Outer : Holder { public class Fixture : Hidden { } }", "all")]
    [Arguments("existing type in another file loses a base", "", "public class New : IStart { }",
        "public class Outer : Former { public class Fixture : Shown { } }", "public class Outer { public class Fixture : Shown { } }", "all")]
    [Arguments("type moves from another file and gains a base", "", "public class Middle : Holder, IStart { }",
        "public class Middle { } public class Outer : Middle { public class Fixture : Hidden { } }", "public class Outer : Middle { public class Fixture : Hidden { } }", "all")]
    public async Task An_Added_Import_Only_Narrows_New_Types_When_No_Other_Base_List_Changes(string scenario, string old, string text, string oldOther, string other, string expected)
    {
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = "public class Hidden : Lib.Start.ConfigurationBase<Lib.Order> { } public class Other : Hidden { } public class Shown { } namespace Lib { public class Order { } } " +
                "namespace Lib.Start { public interface IStart { } public class Start<T> { } public class Other { } public class Shared { public class Options { } } " +
                "public abstract class ConfigurationBase<T> : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<T> { public void Configure(T builder) { } } } " +
                "namespace Suite { public class Holder { public class Hidden { } } public class Former { public class Shown : global::Hidden { } } }",
            ["Code.cs"] = "namespace Suite { public class Existing { } " + old + " }",
            ["Other.cs"] = "namespace Suite { " + oldOther + " }",
            ["Suite.cs"] = "using TUnit.Core; public class Tests { [Test] public void Builds() => " +
                "new Microsoft.EntityFrameworkCore.ModelBuilder().ApplyConfigurationsFromAssembly(typeof(Lib.Order).Assembly); }",
            ["SuiteOther.cs"] = "using TUnit.Core; public class OtherTests { [Test] public void Other() { } }"
        };
        var after = new Dictionary<string, string>(files)
        {
            ["Code.cs"] = "namespace Suite { using Lib.Start; public class Existing { } " + text + " }",
            ["Other.cs"] = "namespace Suite { " + other + " }"
        };
        await Assert.That(Select(files, after)).IsEqualTo(expected).Because(scenario);
    }

    [Test]
    [Arguments("the qualifier of a base", "", "public class Box : Holder { }", "all")]
    [Arguments("the qualifier of a base, with an import", "using Lib.Start;", "public class Box : Start { }", "all")]
    [Arguments("another name", "", "public class New : Holder { }", "")]
    [Arguments("another name, with an import", "using Lib.Start;", "public class New : Start { }", "")]
    public async Task An_Added_Type_Can_Take_The_Name_That_Qualifies_A_Base(string scenario, string import, string added, string expected)
    {
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = "public class Anchor { } public class Box { public abstract class Cfg : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<int> { public void Configure(int builder) { } } } " +
                "namespace Lib.Start { public class Start { public class Cfg { } } } namespace Suite { public class Holder { public class Cfg { } } }",
            ["Fixture.cs"] = "namespace Suite { public class Fixture : Box.Cfg { } }",
            ["Code.cs"] = "namespace Suite { public class Existing { } }",
            ["Suite.cs"] = "using TUnit.Core; public class Tests { [Test] public void Builds() => " +
                "new Microsoft.EntityFrameworkCore.ModelBuilder().ApplyConfigurationsFromAssembly(typeof(Anchor).Assembly); [Test] public void Other() { } }"
        };
        var after = new Dictionary<string, string>(files) { ["Code.cs"] = "namespace Suite { " + import + " public class Existing { } " + added + " }" };
        await Assert.That(Select(files, after)).IsEqualTo(expected).Because(scenario);
    }

    [Test]
    [Arguments("a new interface", "public class Existing { }", "public interface INew { } public class Existing : INew { }", "")]
    [Arguments("a new generic interface", "public class Existing { }", "public interface INew<T> { } public class Existing : INew<int> { }", "")]
    [Arguments("a type nested in a new type", "public class Existing { }", "public class Box { public class Cfg { } } public class Existing : Box.Cfg { }", "")]
    [Arguments("a type nested in a new generic type", "public class Existing { }", "public class Box<T> { public class Cfg { } } public class Existing : Box<int>.Cfg { }", "")]
    [Arguments("another base with the same qualifier", "public class Existing : Lib.Box.Kept { }", "public class Box { public interface INew { } } public class Existing : Lib.Box.Kept, Box.INew { }", "all")]
    public async Task A_Base_That_The_Edit_Adds_With_Its_Type_Is_No_Lost_Base(string scenario, string old, string text, string expected)
    {
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = "public class Anchor { } namespace Lib { public class Box { public class Kept { } } }",
            ["Code.cs"] = "namespace Suite { " + old + " }",
            ["Suite.cs"] = "using TUnit.Core; public class Tests { [Test] public void Builds() => " +
                "new Microsoft.EntityFrameworkCore.ModelBuilder().ApplyConfigurationsFromAssembly(typeof(Anchor).Assembly); [Test] public void Other() { } }"
        };
        await Assert.That(Select(files, Edit(files, ("Code.cs", old, text)))).IsEqualTo(expected).Because(scenario);
    }

    [Test]
    [Arguments("a base with the same qualifier", "public class Existing { }", "public class Existing : Box.Cfg { }", "Box.Other", false)]
    [Arguments("a base with the same name", "public class Existing { }", "public class Existing : Box.Other { }", "Box.Other", false)]
    [Arguments("a new type", "", "public class Existing { }", "Box.Other", false)]
    [Arguments("a base with the qualifier of an inherited type", "public class Existing { }", "public class Existing : Heir.Cfg { }", "Heir.Other", false)]
    [Arguments("a base that names no added type", "public class Existing { }", "public class Existing : Box.Cfg { }", "Anchor", true)]
    [Arguments("a new type and a base that names no added type", "", "public class Existing { }", "Anchor", true)]
    public async Task A_Type_Of_Another_Project_Does_Not_Hide_A_Rebound_Base(string scenario, string old, string text, string kept, bool follows)
    {
        const string configuration = "{ public class Other : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<int> { public void Configure(int builder) { } } } ";
        const string names = "public class Anchor { } public class Box " + configuration + "public class Heir " + configuration + "public class Holder { public class Cfg { } public class Other { } }";
        const string added = names + " namespace Suite { public class Box { public class Cfg { } public class Other { } } public class Heir : Holder { } }";
        var shared = Compile("Shared", ImpactReachabilityTests.References, ("Shared/Names.cs", added));
        MetadataReference[] references = [.. ImpactReachabilityTests.References, shared.ToMetadataReference()];
        var source = new SourceImpact();
        source.Read("Shared/Names.cs", names, added, true);
        source.Read("One/Code.cs", "namespace Suite { " + old + " }", "namespace Suite { " + text + " }", true);
        foreach (var compilation in new[]
                 {
                     shared,
                     Compile("One", references, ("One/Code.cs", "namespace Suite { " + text + " }")),
                     Compile("Two", references, ("Two/Code.cs", "namespace Suite { public class Existing : " + kept + " { } }"),
                         ("Two/Tests.cs", "public class Tests { [TUnit.Core.Test] public void Builds() => " +
                             "new Microsoft.EntityFrameworkCore.ModelBuilder().ApplyConfigurationsFromAssembly(typeof(Tests).Assembly); }"))
                 })
        {
            var (index, _) = WorkspaceAnalysis.Refresh(compilation, null, WorkspaceAnalysis.HashFiles(compilation, default), default, reachable: true);
            foreach (var (path, part) in index.Files)
            {
                source.MergeFile(compilation.AssemblyName!, part.Index, part.Reach ?? [], compilation: compilation, path: path);
            }
        }

        await Assert.That(source.CanFollowTests).IsEqualTo(follows).Because(scenario);

        static CSharpCompilation Compile(string name, IEnumerable<MetadataReference> references, params (string Path, string Code)[] files) => CSharpCompilation.Create(name,
            files.Select(file => CSharpSyntaxTree.ParseText(file.Code, path: Path.GetFullPath(file.Path))),
            references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    [Test]
    [Arguments("an existing type", "file class Existing { }", "file class Existing : Box.Cfg { }")]
    [Arguments("a new type", "", "file class Existing { }")]
    [Arguments("a new type with an imported base", "", "file class Existing : Imported { }")]
    public async Task A_File_Type_Does_Not_Hide_A_Rebound_Base_Of_Its_Namesake(string scenario, string old, string text)
    {
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = "public class Anchor { } public class Box { public class Other : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<int> { public void Configure(int builder) { } } }",
            ["Far.cs"] = "namespace Far { public class Imported { } }",
            ["Kept.cs"] = "namespace Suite { file class Existing : Box.Other { } }",
            ["Code.cs"] = "namespace Suite { " + old + " }",
            ["Suite.cs"] = "using TUnit.Core; public class Tests { [Test] public void Builds() => " +
                "new Microsoft.EntityFrameworkCore.ModelBuilder().ApplyConfigurationsFromAssembly(typeof(Anchor).Assembly); [Test] public void Other() { } }"
        };
        var after = new Dictionary<string, string>(files)
        {
            ["Code.cs"] = "using Far; namespace Suite { public class Box { public class Cfg { } public class Other { } } " + text + " }"
        };
        await Assert.That(Select(files, after)).IsEqualTo("all").Because(scenario);
    }

    [Test]
    public async Task An_Added_Type_Does_Not_Hide_A_Rebound_Base_Of_A_Type_With_That_Name_In_Another_Project()
    {
        const string existing = " public class Fixture : Hidden { } }";
        const string text = "namespace Suite { using Lib.Start;" + existing;
        var source = new SourceImpact();
        // The generic type makes the analysis compare the types of the file.
        source.Read("Added/Fixture.cs", null, "namespace Suite { public class Fixture { } public class Unrelated<T> { } }", true);
        source.Read("Existing/Fixture.cs", "namespace Suite {" + existing, text, true);
        var tree = CSharpSyntaxTree.ParseText(text, path: Path.GetFullPath("Existing/Fixture.cs"));
        var compilation = CSharpCompilation.Create("Existing",
            [tree, CSharpSyntaxTree.ParseText("public class Hidden { } namespace Lib.Start { public class Hidden { } }")], ImpactReachabilityTests.References);
        source.ResolveImports("Existing/Fixture.cs", compilation.GetSemanticModel(tree));
        await Assert.That(source.RemovedBases.Count()).IsEqualTo(1);
    }

    [Test]
    [Arguments("delegate parameter", "public delegate void Target([Marker] int value);")]
    [Arguments("delegate return value", "[return: Marker] public delegate int Target();")]
    [Arguments("delegate type parameter", "public delegate void Target<[Marker] T>();")]
    [Arguments("type parameter", "public class Target<[Marker] T> { }")]
    [Arguments("method parameter", "public class Target { public void Run([Marker] int value) { } }")]
    [Arguments("method return value", "public class Target { [return: Marker] public int Run() => 1; }")]
    [Arguments("method type parameter", "public class Target { public void Run<[Marker] T>() { } }")]
    [Arguments("primary constructor parameter", "public class Target([Marker] int value) { public int Value => value; }")]
    [Arguments("record parameter", "public record Target([Marker] int Value);")]
    [Arguments("field", "public class Target { [Marker] public int Value; }")]
    [Arguments("property", "public class Target { [Marker] public int Value { get; set; } }")]
    [Arguments("accessor", "public class Target { public int Value { [Marker] get; set; } }")]
    [Arguments("indexer parameter", "public class Target { public int this[[Marker] int index] => index; }")]
    [Arguments("event", "public class Target { [Marker] public event System.Action? Changed; }")]
    [Arguments("enum value", "public enum Target { [Marker] One }")]
    [Arguments("interface method", "public interface Target { [Marker] void Run(); }")]
    public async Task A_Changed_Attribute_Selects_The_Tests_That_Can_Read_It(string place, string code)
    {
        var files = new Dictionary<string, string>
        {
            ["Marker.cs"] = "[System.AttributeUsage(System.AttributeTargets.All)] public class MarkerAttribute : System.Attribute { public int Value = 1; public override string ToString() => \"a\"; }",
            ["Code.cs"] = code,
            ["Suite.cs"] = "using TUnit.Core; public class Tests { [Test] public void Uses() { _ = typeof(Target" + (code.Contains("Target<") ? "<>" : "") + ").GetMembers().Length; } }",
            ["SuiteOther.cs"] = "using TUnit.Core; public class OtherTests { [Test] public void Other() { } }"
        };
        await Assert.That(Select(files, Edit(files, ("Marker.cs", "= 1", "= 2")))).IsEqualTo("Uses").Because(place);
        await Assert.That(Select(files, Edit(files, ("Marker.cs", "\"a\"", "\"b\"")))).IsEqualTo("Uses").Because(place + ", method body");
    }

    [Test]
    [Arguments("public enum Fields { Count = 1 }", "Fields")]
    [Arguments("public delegate void Callback(int a);", "Callback")]
    [Arguments("[System.ComponentModel.Description(\"1 item\")] public partial class Registry { }", "Registry")]
    [Arguments("public class Marker { }", "Marker")]
    [Arguments("public interface IMarker { } public partial class Handwritten : IMarker { }", "IMarker,Handwritten")]
    [Arguments("[System.CodeDom.Compiler.GeneratedCode(\"a\", \"1\")] public partial class Handwritten { void Run() { } }", "Handwritten")]
    public async Task Generated_Declarations_Can_Depend_On_A_Changed_Type(string code, string types)
    {
        const string before = "public class Item { public int A = 1; }";
        const string path = "obj/Handlers.Generator/Handlers.Generator.Registry/Registry.g.cs";
        var source = new SourceImpact();
        source.Read("Code.cs", before, before.Replace("= 1", "= 2"), true);
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(code, path: path)], ImpactReachabilityTests.References);
        WorkspaceAnalysis.ResolveChanges(source, compilation, new HashSet<string> { path }, default);
        await Assert.That(source.Touched.Types.Where(name => name != "Item")).IsEquivalentTo(types.Split(','));
    }

    [Test]
    [Arguments("[Marker]")]
    [Arguments("[MarkerAttribute]")]
    public async Task A_Changed_Alias_Of_An_Attribute_Selects_Its_Users(string use)
    {
        var code = "using MarkerAttribute = FirstAttribute; namespace Lib { " + use + " public class Marked { } public class Plain { } }";
        var files = new Dictionary<string, string>
        {
            ["Attributes.cs"] = "public class FirstAttribute : System.Attribute { } public class SecondAttribute : System.Attribute { }",
            ["Code.cs"] = code,
            ["Suite.cs"] = "using TUnit.Core; public class Tests { [Test] public void Uses() { _ = typeof(Lib.Marked).GetCustomAttributes(false).Length; } " +
                "[Test] public void Other() { _ = typeof(Lib.Plain).GetCustomAttributes(false).Length; } }"
        };
        await Assert.That(Select(files, Edit(files, ("Code.cs", "= FirstAttribute", "= SecondAttribute")))).IsEqualTo("Uses");
    }

    [Test]
    [Arguments("{ public int A() => 1; }", "{ public int A() => 1; private class Inner { public int Value; } }")]
    [Arguments("{ public int A() => 1; private class Inner { public int Value; } }", "{ public int A() => 1; }")]
    public async Task A_Nested_Type_Does_Not_Affect_Tests_That_Only_Call_The_Type_Around_It(string before, string after)
    {
        var files = new Dictionary<string, string>
        {
            ["Code.cs"] = "public class Outer " + before,
            ["Suite.cs"] = "using TUnit.Core; public class Tests { [Test] public void Calls() => new Outer().A(); [Test] public void Other() { } }"
        };
        await Assert.That(Select(files, new(files) { ["Code.cs"] = "public class Outer " + after })).IsEqualTo("");
    }

    [Test]
    public async Task Links_Match_A_Changed_Type_And_What_Derives_From_It()
    {
        const string before = "public class Base { public int A = 1; } public class Derived : Base { } public class Alone { }";
        var source = new SourceImpact();
        source.Read("Code.cs", before, before.Replace("= 1", "= 2"), true);
        await Assert.That(source.TouchesLink("Alone")).IsTrue();
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(before)], ImpactReachabilityTests.References);
        source.Reach = new();
        source.Reach.Merge("Fixture", Reachability.Index(compilation.GetSemanticModel(compilation.SyntaxTrees[0])));
        await Assert.That(source.TouchesLink("Alone")).IsFalse();
        await Assert.That(source.TouchesLink("Base::A")).IsTrue();
        await Assert.That(source.TouchesLink("Derived")).IsTrue();
        await Assert.That(source.TouchesLink("NotIndexed")).IsTrue();
    }

    [Test]
    public async Task Links_Match_Members_That_A_Base_Type_Gained()
    {
        // Adding Base.Extra changes only Base's member list. A link to Derived, or to the Extra it inherits, still names that change.
        const string before = "public class Base { public int A() => 1; } public class Derived : Base { } public class Alone { }";
        var after = before.Replace("public int A() => 1;", "public int A() => 1; public int Extra { get; set; }", StringComparison.Ordinal);
        var source = new SourceImpact();
        source.Read("Code.cs", before, after, true);
        await Assert.That(source.Touched.Types).IsEmpty();
        await Assert.That(source.Touched.MembersChanged).Contains("Base");
        // Without an index, nothing says what derives from Base.
        await Assert.That(source.TouchesLink("Derived")).IsTrue();
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(after)], ImpactReachabilityTests.References);
        source.Reach = new();
        source.Reach.Merge("Fixture", Reachability.Index(compilation.GetSemanticModel(compilation.SyntaxTrees[0])));
        await Assert.That(source.TouchesLink("Base")).IsTrue();
        await Assert.That(source.TouchesLink("Derived")).IsTrue();
        await Assert.That(source.TouchesLink("Derived::Extra")).IsTrue();
        await Assert.That(source.TouchesLink("Derived::A")).IsFalse();
        await Assert.That(source.TouchesLink("Alone")).IsFalse();
        await Assert.That(source.TouchesLink("Alone::Extra")).IsFalse();
    }

    [Test]
    public async Task A_Member_Link_Matches_Only_A_Change_In_Its_Own_Ancestry()
    {
        // A gains Extra and B gains Other. Derived : B inherits an unchanged Extra from Root, so a link to Derived::Extra names no change.
        const string before = "public class Root { public int Extra { get; set; } } public class A { } public class B : Root { } public class Derived : B { } " +
            "public class FromA : A { }";
        var after = before.Replace("public class A { }", "public class A { public int Extra { get; set; } }", StringComparison.Ordinal)
            .Replace("public class B : Root { }", "public class B : Root { public int Other { get; set; } }", StringComparison.Ordinal);
        var source = new SourceImpact();
        source.Read("Code.cs", before, after, true);
        await Assert.That(source.Touched.MembersChanged).Contains("A");
        await Assert.That(source.Touched.MembersChanged).Contains("B");
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(after)], ImpactReachabilityTests.References);
        source.Reach = new();
        source.Reach.Merge("Fixture", Reachability.Index(compilation.GetSemanticModel(compilation.SyntaxTrees[0])));
        await Assert.That(source.TouchesLink("Derived::Extra")).IsFalse();
        await Assert.That(source.TouchesLink("Derived::Other")).IsTrue();
        await Assert.That(source.TouchesLink("FromA::Extra")).IsTrue();
    }

    [Test]
    [Arguments("public interface IBase { int A(); }", "public interface IBase { int A(); int Extra { get; } }")]
    [Arguments("public interface IBase { int A(); int Extra { get; } }", "public interface IBase { int A(); long Extra { get; } }")]
    [Arguments("public interface IBase { int A(); }", "public interface IBase { int A(); int Extra => 1; }")]
    public async Task A_Member_Link_Matches_A_Change_In_An_Inherited_Interface(string before, string after)
    {
        // IDerived extends IBase unchanged; a link to IDerived::Extra names the Extra that IBase gained or changed.
        const string rest = " public interface IDerived : IBase { } public interface IAlone { int Extra { get; } }";
        var source = new SourceImpact();
        source.Read("Code.cs", before + rest, after + rest, true);
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(after + rest)], ImpactReachabilityTests.References);
        source.Reach = new();
        source.Reach.Merge("Fixture", Reachability.Index(compilation.GetSemanticModel(compilation.SyntaxTrees[0])));
        await Assert.That(source.TouchesLink("IDerived::Extra")).IsTrue();
        await Assert.That(source.TouchesLink("IDerived::A")).IsFalse();
        await Assert.That(source.TouchesLink("IAlone::Extra")).IsFalse();
    }

    [Test]
    [Arguments("My-Folder/Messages.resx", "Lib.My_Folder.Messages")]
    [Arguments("My Folder/Sub.Dir/Messages.resx", "Lib.My_Folder.Sub.Dir.Messages")]
    [Arguments("1st/Messages.resx", "Lib._1st.Messages")]
    [Arguments("-/Messages.resx", "Lib.__.Messages")]
    [Arguments("Plain/Messages.fr.resx", "Lib.Plain.Messages")]
    public async Task Resource_Directories_Are_Named_As_MSBuild_Names_Them(string relative, string expected)
    {
        // CreateCSharpManifestResourceName makes each directory a valid identifier.
        await Assert.That(ResxImpact.BaseName("/repo/src/Lib", "/repo/src/Lib/" + relative, "Lib", null, null, null)).IsEqualTo(expected);
        await Assert.That(ResxImpact.BaseName("/repo/src/Lib", "/elsewhere/Messages.resx", "Lib", null, null, relative)).IsEqualTo(expected);
    }

    [Test]
    [Arguments("Messages.en.resx", null, null, "Lib.Messages")]
    [Arguments("Messages.en.resx", "false", null, "Lib.Messages.en")]
    [Arguments("Messages.en.resx", "False", null, "Lib.Messages.en")]
    [Arguments("Messages.fr.resx", "true", null, "Lib.Messages")]
    [Arguments("Messages.en.fr.resx", null, "en", "Lib.Messages.fr")]
    [Arguments("Messages.fr.resx", null, "de", "Lib.Messages.fr")]
    public async Task A_Resource_Keeps_A_Culture_Suffix_Its_Metadata_Marks_As_Neutral(string file, string? withCulture, string? culture, string expected)
    {
        await Assert.That(ResxImpact.BaseName("/repo/src/Lib", "/repo/src/Lib/" + file, "Lib", null, null, null, withCulture, culture)).IsEqualTo(expected);
    }

    [Test]
    public async Task A_Current_File_That_Cannot_Be_Read_Is_Unknown_Not_Deleted()
    {
        var path = Path.Combine(Path.GetTempPath(), "tunit-impact-" + Guid.NewGuid().ToString("N") + ".resx");
        await Assert.That(await SourceImpact.ReadCurrentAsync(path)).IsEqualTo((true, (string?)null, (string?)null));
        await File.WriteAllTextAsync(path, "<root />");
        try
        {
            await Assert.That((await SourceImpact.ReadCurrentAsync(path)).Text).IsEqualTo("<root />");
            // An editor that holds the file open without sharing it.
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var (ok, text, error) = await SourceImpact.ReadCurrentAsync(path);
                await Assert.That(ok).IsFalse();
                await Assert.That(text).IsNull();
                await Assert.That(error).IsNotNull();
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task A_Changed_Alias_Keeps_No_Registration_Of_An_Initializer_That_Also_Changed()
    {
        // The Widget registration reads the same, but its callback calls FactoryB.Create now.
        const string before = "namespace Lib { using Factory = Lib.FactoryA; static class Startup { internal static void Register() { Registry.Register<Widget>(Factory.Create); } } " +
            "class Widget { } static class FactoryA { public static Widget Create() => new Widget(); } static class FactoryB { public static Widget Create() => new Widget(); } " +
            "static class Registry { public static void Register<T>(System.Func<T> factory) { } } }";
        var after = before.Replace("using Factory = Lib.FactoryA;", "using Factory = Lib.FactoryB;")
            .Replace("Registry.Register<Widget>(Factory.Create); }", "Registry.Register<Widget>(Factory.Create); Registry.Register<Widget>(Factory.Create); }");
        var source = new SourceImpact();
        source.Read("Code.cs", before, after, true);
        await Assert.That(source.Touched.Kept["Lib.Startup::Register"]).IsNotEmpty();
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(after, path: Path.GetFullPath("Code.cs"))], ImpactReachabilityTests.References);
        WorkspaceAnalysis.ResolveChanges(source, compilation, new HashSet<string>(), default);
        await Assert.That(source.Touched.Kept["Lib.Startup::Register"]).IsEmpty();
    }

    [Test]
    public async Task A_Method_That_Only_The_Edit_Adds_Keeps_No_Registration()
    {
        // Another project can declare Startup.Register with registrations at the same places.
        var source = new SourceImpact();
        source.Read("Code.cs", "static class Other { }", "static class Startup { internal static void Register() { Registry.Register<Widget>(F); } }", true);
        await Assert.That(source.Touched.Kept["Startup::Register"]).IsEmpty();
    }

    [Test]
    public async Task A_Changed_Alias_Changes_How_The_Types_That_Use_It_Are_Created()
    {
        // The base list reads the same, but Base names a type whose constructor does nothing now.
        const string before = "namespace Lib { using Base = Lib.Loud; public sealed class Factory : Base { public static readonly Factory Instance = new Factory(); } " +
            "public class Loud { public Loud() => System.Console.WriteLine(); } public class Quiet { } }";
        var after = before.Replace("using Base = Lib.Loud;", "using Base = Lib.Quiet;");
        var source = new SourceImpact();
        source.Read("Code.cs", before, after, true);
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(after, path: Path.GetFullPath("Code.cs"))], ImpactReachabilityTests.References);
        WorkspaceAnalysis.ResolveChanges(source, compilation, new HashSet<string>(), default);
        await Assert.That(source.Touched.Rebound).Contains("Lib.Factory");
        await Assert.That(source.Touched.Initialized).Contains("Lib.Factory");
    }

    [Test]
    public async Task A_Recorded_Generic_Type_Matches_Its_Changed_Declaration()
    {
        const string before = "namespace Lib; public class Box<T, U> { public int Size() => 1; public int Other() => 1; }";
        var source = new SourceImpact();
        source.Read("Code.cs", before, before.Replace("Size() => 1", "Size() => 2"), true);
        await Assert.That(source.Observes("Lib.Box`2::Size")).IsTrue();
        await Assert.That(source.Observes("Lib.Box`2::Other")).IsFalse();
    }

    [Test]
    [Arguments("obj/Microsoft.Extensions.Logging.Generators/Microsoft.Extensions.Logging.Generators.LoggerMessageGenerator/LoggerMessage.g.cs", true)]
    [Arguments("obj/Microsoft.AspNetCore.OpenApi.SourceGenerators/Microsoft.AspNetCore.OpenApi.SourceGenerators.XmlCommentGenerator/Comments.g.cs", false)]
    [Arguments("obj/Handlers.Generator/Handlers.Generator.Registry/Registry.g.cs", false)]
    public async Task Generated_Code_That_Can_Collect_Types_Counts_As_Changed(string path, bool named)
    {
        const string before = "public class Item { public int A = 1; }";
        var source = new SourceImpact();
        source.Read("Code.cs", before, before.Replace("= 1", "= 2"), true);
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText("partial class Registry { public static void All() { } }", path: path)],
            ImpactReachabilityTests.References);
        WorkspaceAnalysis.ResolveChanges(source, compilation, new HashSet<string> { path }, default);
        await Assert.That(source.Touched.Members.Contains("Registry::All")).IsEqualTo(!named);
    }

    [Test]
    [Arguments("#region around the edited method", "namespace Lib; public static class Doubler\n{\n    #region Public\n    public static int Twice(int a) => a * 2;\n    #endregion\n}",
        "a * 2", "2 * a")]
    [Arguments("#region and a changed field", "namespace Lib; public sealed class Counter\n{\n    #region State\n    private int _count = 1;\n    #endregion\n    public int Count() => _count;\n}",
        "= 1", "= 2")]
    [Arguments("attribute that is not a hook", "namespace Lib; public class ProducesAttribute(int code) : System.Attribute { } public class Api { [Produces(200)] public int Get() => 1; }",
        "(200)", "(201)")]
    [Arguments("attribute that is not a hook on a removed method", "namespace Lib; public class ProducesAttribute(int code) : System.Attribute { } public class Api { [Produces(200)] public int Get() => 1; public int List() => 1; }",
        "[Produces(200)] public int Get() => 1; ", "")]
    [Arguments("hook that only runs for the tests of its class", "namespace Lib; public class Api { [TUnit.Core.Before(TUnit.Core.HookType.Test)] public void Setup() { } }",
        "public void Setup() { }", "public void Prepare() { }")]
    public async Task Edits_Of_Unused_Code_Keep_No_Test(string scenario, string code, string old, string text)
    {
        var files = new Dictionary<string, string>(Files) { ["Code.cs"] = code.ReplaceLineEndings("\n") };
        await Assert.That(Select(files, Edit(files, ("Code.cs", old, text)))).IsEqualTo("").Because(scenario);
    }

    [Test]
    [Arguments("alias of a hook", "global using Setup = TUnit.Core.BeforeEveryAttribute;", "all")]
    [Arguments("alias of a hook that leaves out the suffix", "global using SetupAttribute = TUnit.Core.BeforeEveryAttribute;", "all")]
    [Arguments("alias of another attribute", "global using Setup = System.ObsoleteAttribute;", "")]
    public async Task A_Global_Alias_In_Another_File_Can_Make_A_Removed_Attribute_A_Hook(string scenario, string alias, string expected)
    {
        var files = new Dictionary<string, string>(Files)
        {
            ["Usings.cs"] = alias,
            ["Code.cs"] = "public class Code { [Setup(TUnit.Core.HookType.Test)] public static void Run() { } }"
        };
        if (expected.Length == 0)
        {
            files["Code.cs"] = files["Code.cs"].Replace("[Setup(TUnit.Core.HookType.Test)]", "[Setup]");
        }

        var edited = new Dictionary<string, string>(files) { ["Code.cs"] = "public class Code { }" };
        await Assert.That(Select(files, edited)).IsEqualTo(expected).Because(scenario);
    }

    // An assembly that declares Entity Framework configurations in namespaces that the repository uses too.
    private const string Configuration = " : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<object> { public void Configure(object builder) { } }";

    private static readonly MetadataReference Vendor = CreateAssembly("Vendor",
        "namespace Lib.Handlers { public class Base" + Configuration + " } namespace Outer.Inner.Shared { public class Base" + Configuration + " } " +
        "namespace Common { public class Base" + Configuration + " } namespace Vendor { public static class Container { public class Base" + Configuration + " } }");

    // The same name without a configuration.
    private static readonly MetadataReference Plain = CreateAssembly("Plain", "namespace Common { public class Base { } }");

    private static MetadataReference CreateAssembly(string name, string code)
    {
        var compilation = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(code)],
            ImpactReachabilityTests.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var image = new MemoryStream();
        var result = compilation.Emit(image);
        return result.Success ? MetadataReference.CreateFromImage(image.ToArray()) : throw new InvalidOperationException(string.Join("\n", result.Diagnostics));
    }

    [Test]
    [Arguments("configuration of an assembly in the namespace of the type", "namespace Lib.Handlers { public sealed class Far : Base { } }", "all")]
    [Arguments("configuration of an assembly that a relative import finds first", "namespace Outer.Inner { using Shared; public sealed class Far : Base { } }", "all")]
    [Arguments("base of the repository that the namespace finds first", "namespace Lib { public sealed class Far : Base { } }", "Uses")]
    [Arguments("configuration that a relative import of an escaped namespace finds first", "namespace @Outer.@Inner { using Shared; public sealed class Far : Base { } }", "all")]
    [Arguments("configuration that a static import of a namespace block finds first", "namespace Lib.Other { using static Vendor.Container; public sealed class Far : Base { } }", "all")]
    public async Task A_Removed_Base_Is_Found_Where_The_Compiler_Finds_It(string scenario, string removed, string expected)
    {
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = "namespace Lib { public static class Adder { public static int Add(int a, int b) => a + b; } public class Order { } public class Base { } } " +
                "namespace Shared { public class Base { } }",
            ["Removed.cs"] = removed,
            ["Suite.cs"] = "using TUnit.Core; public class Tests { [Test] public void Uses() => Lib.Adder.Add(1, 2); [Test] public void Builds() => " +
                "new Microsoft.EntityFrameworkCore.ModelBuilder().ApplyConfigurationsFromAssembly(typeof(Lib.Order).Assembly); }",
            ["SuiteOther.cs"] = "using TUnit.Core; public class OtherTests { [Test] public void Other() { } }"
        };
        var after = Edit(files, ("Lib.cs", "a + b", "b + a"));
        after.Remove("Removed.cs");
        await Assert.That(Select(files, after, references: [Vendor])).IsEqualTo(expected).Because(scenario);
    }

    [Test]
    public async Task A_Removed_Base_Is_Only_Resolved_By_The_Project_Of_Its_File()
    {
        var source = new SourceImpact();
        source.Read("Far.cs", "namespace App { using Common; public sealed class Far : Base { } }", null, true);
        // A test project can declare a type that the library cannot see.
        var tests = CSharpCompilation.Create("Tests", [CSharpSyntaxTree.ParseText("namespace App.Common { public class Base { } }", path: Path.GetFullPath("Suite.cs"))],
            ImpactReachabilityTests.References);
        WorkspaceAnalysis.ResolveChanges(source, tests, new HashSet<string>(), default, new ProjectInfo("Suite.csproj") { Inputs = { "Suite.cs" } });
        await Assert.That(source.RemovedBases.Single().Resolved).IsNull();

        var library = CSharpCompilation.Create("Lib", [CSharpSyntaxTree.ParseText("namespace App { public class Kept { } }", path: Path.GetFullPath("Lib.cs"))],
            [.. ImpactReachabilityTests.References, Vendor]);
        WorkspaceAnalysis.ResolveChanges(source, library, new HashSet<string>(), default, new ProjectInfo("Lib.csproj") { Inputs = { "Lib.cs", "Far.cs" } });
        await Assert.That(source.RemovedBases.Single().IsUnknown).IsTrue();
    }

    [Test]
    public async Task A_Removed_Base_Counts_For_Every_Target_Framework_Of_A_Project()
    {
        var source = new SourceImpact();
        source.Read("Far.cs", "namespace App { using Common; public sealed class Far : Base { } }", null, true);
        var project = new ProjectInfo("Lib.csproj") { Inputs = { "Far.cs" } };
        // Each target framework has a compilation of its own, which can reference other assemblies.
        WorkspaceAnalysis.ResolveChanges(source, CSharpCompilation.Create("Lib", [], [.. ImpactReachabilityTests.References, Plain]), new HashSet<string>(), default, project);
        WorkspaceAnalysis.ResolveChanges(source, CSharpCompilation.Create("Lib", [], [.. ImpactReachabilityTests.References, Vendor]), new HashSet<string>(), default, project);
        await Assert.That(source.RemovedBases.Single().IsUnknown).IsTrue();
    }

    [Test]
    public async Task A_Removed_Base_Of_A_Shared_File_Counts_For_Every_Project_That_Compiles_It()
    {
        var source = new SourceImpact();
        source.Read("Far.cs", "namespace App { using Common; public sealed class Far : Base { } }", null, true);
        var owners = new ProjectInfo("Lib.csproj") { Inputs = { "Far.cs" } };
        // In the first project the base is a plain type of a library, which the analysis drops.
        WorkspaceAnalysis.ResolveChanges(source, CSharpCompilation.Create("First", [], [.. ImpactReachabilityTests.References, Plain]), new HashSet<string>(), default, owners);
        await Assert.That(source.RemovedBases).IsEmpty();
        // The second project references a configuration of that name.
        WorkspaceAnalysis.ResolveChanges(source, CSharpCompilation.Create("Second", [], [.. ImpactReachabilityTests.References, Vendor]), new HashSet<string>(), default,
            new ProjectInfo("Other.csproj") { Inputs = { "Far.cs" } });
        await Assert.That(source.RemovedBases.Single().IsUnknown).IsTrue();
    }

    [Test]
    public async Task A_Global_Alias_Only_Counts_For_Files_Of_Its_Project()
    {
        var source = new SourceImpact();
        source.Read("Code.cs", "public class Code { [Setup] public static void Run() { } }", "public class Code { }", true);
        var compilation = CSharpCompilation.Create("Other", [CSharpSyntaxTree.ParseText("global using Setup = TUnit.Core.BeforeEveryAttribute;", path: Path.GetFullPath("Usings.cs"))],
            ImpactReachabilityTests.References);

        WorkspaceAnalysis.ResolveChanges(source, compilation, new HashSet<string>(), default, new ProjectInfo("Other.csproj") { Inputs = { "Usings.cs" } });
        await Assert.That(source.OpaqueReason("Code.cs")).IsNull();
        // A project that compiled the file, or did before it was deleted, sees the alias.
        WorkspaceAnalysis.ResolveChanges(source, compilation, new HashSet<string>(), default, new ProjectInfo("Lib.csproj") { Inputs = { "Usings.cs", "Code.cs" } });
        await Assert.That(source.OpaqueReason("Code.cs")).Contains("BeforeEveryAttribute");
    }

    [Test]
    [Arguments("interface from an imported namespace", "using Lib.Abstractions;\nnamespace Lib.Handlers;\npublic sealed class Far : IHandler { public void Handle() { } }", "Uses")]
    [Arguments("configuration from an imported namespace", "using Lib.Abstractions;\nnamespace Lib.Handlers;\npublic sealed class Far : Configuration<Order> { }", "all")]
    [Arguments("interface from the namespace around it", "namespace Lib.Abstractions.Inner { public sealed class Far : IHandler { public void Handle() { } } }", "Uses")]
    [Arguments("qualified interface", "namespace Lib.Handlers { public sealed class Far : Abstractions.IHandler { public void Handle() { } } }", "Uses")]
    [Arguments("global qualified interface", "public sealed class Far : global::Lib.Abstractions.IHandler { public void Handle() { } }", "Uses")]
    [Arguments("name that a namespace block would import before the type that the file imports", "using Lib.Abstractions;\nnamespace Lib.Handlers { using Vendor; public sealed class Far : IHandler { public void Handle() { } } }", "Uses")]
    [Arguments("qualified name whose first part an import of the block can find", "namespace Lib.Handlers { using Vendor; public sealed class Far : Outer.Base { } }", "all")]
    [Arguments("qualified name that a namespace finds before the imports of the file", "using Vendor;\nnamespace Lib.Handlers { public sealed class Far : Abstractions.IHandler { public void Handle() { } } }", "Uses")]
    [Arguments("partial declaration whose own block imports the base", "namespace Lib.Handlers { using global::Plain; public partial class Far { } } " +
        "namespace Lib.Handlers { using global::Vendor; public partial class Far : Base { } }", "all")]
    [Arguments("partial declaration whose own block imports a base of the repository", "namespace Lib.Handlers { using global::Vendor; public partial class Far { } } " +
        "namespace Lib.Handlers { using global::Plain; public partial class Far : Base { } }", "Uses")]
    [Arguments("import inside a namespace block that only the global namespace has", "namespace Lib.Handlers { using Plain; public sealed class Far : Base { } }", "Uses")]
    [Arguments("import that resolves to a namespace of the repository first", "namespace Lib { using Abstractions; public sealed class Far : IHandler { public void Handle() { } } }", "Uses")]
    [Arguments("name that an alias of the file gives another meaning", "using IHandler = Lib.Abstractions.Configuration<Lib.Abstractions.Order>;\nnamespace Lib.Handlers;\npublic sealed class Far : IHandler { }", "all")]
    public async Task A_Removed_Type_Is_Judged_By_The_Base_That_Its_Imports_Find(string scenario, string removed, string expected)
    {
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = "namespace Lib { public static class Adder { public static int Add(int a, int b) => a + b; } } " +
                "namespace Lib.Abstractions { public interface IHandler { void Handle(); } public class Order { } " +
                "public abstract class Configuration<T> : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<T> { public void Configure(T builder) { } } } " +
                "namespace Vendor { public class Unrelated { } } namespace Plain { public class Base { } } namespace Outer { public class Base { } }",
            ["Removed.cs"] = removed.Replace("Configuration<Order>", "Configuration<Lib.Abstractions.Order>"),
            ["Suite.cs"] = "using TUnit.Core; public class Tests { [Test] public void Uses() => Lib.Adder.Add(1, 2); [Test] public void Builds() => " +
                "new Microsoft.EntityFrameworkCore.ModelBuilder().ApplyConfigurationsFromAssembly(typeof(Lib.Abstractions.Order).Assembly); }",
            ["SuiteOther.cs"] = "using TUnit.Core; public class OtherTests { [Test] public void Other() { } }"
        };
        var after = Edit(files, ("Lib.cs", "a + b", "b + a"));
        after.Remove("Removed.cs");
        await Assert.That(Select(files, after)).IsEqualTo(expected).Because(scenario);
    }

    [Test]
    [Arguments("renamed", "private static int Create(int a) => a;", "private static int Make(int a) => a;", "Size() => Create(1)", "Size() => Make(1)", "WidgetSize")]
    [Arguments("new signature", "private static int Create(int a) => a;", "private static int Create(long a) => (int)a;", "", "", "WidgetSize")]
    [Arguments("removed", "private static int Create(int a) => a;", "", "Size() => Create(1)", "Size() => 1", "WidgetSize")]
    // Gadget names neither Widget nor a type derived from it, so its own Create cannot bind to a public one of Widget either.
    [Arguments("public", "public static int Create(int a) => a;", "public static int Make(int a) => a;", "Size() => Create(1)", "Size() => Make(1)", "WidgetSize")]
    [Arguments("removed extension block", "private static int Create(int a) => a; extension(string text) { public static int Create() => 3; }", "private static int Create(int a) => a;", "", "", "GadgetSize,WidgetSize")]
    [Arguments("used by a nested type", "private static int Create(int a) => a;", "private static int Make(int a) => a; static class Inner { public static int Get() => Make(1); }",
        "Size() => Create(1)", "Size() => Inner.Get()", "WidgetSize")]
    public async Task A_Changed_Private_Static_Member_Only_Rebinds_Its_Own_Type(string scenario, string old, string text, string oldCall, string call, string expected)
    {
        var files = new Dictionary<string, string>
        {
            ["Widget.cs"] = "namespace Lib; public static class Widget { public static int Size() => Create(1); " + old + " }",
            ["Gadget.cs"] = "namespace Lib; public static class Gadget { public static int Size() => Create(); private static int Create() => 2; }",
            ["Suite.cs"] = "using Lib; using TUnit.Core; public class WidgetTests { [Test] public void WidgetSize() => Widget.Size(); } " +
                "public class GadgetTests { [Test] public void GadgetSize() => Gadget.Size(); } public class OtherTests { [Test] public void Other() { } }"
        };
        var edited = Edit(files, ("Widget.cs", old, text));
        if (oldCall.Length > 0)
        {
            edited = Edit(edited, ("Widget.cs", oldCall, call));
        }

        await Assert.That(Select(files, edited)).IsEqualTo(expected).Because(scenario);
    }

    [Test]
    [Arguments("only its own type names it", "", "", "Reports")]
    [Arguments("a type derived from it names it", "SuiteExtra.cs", "using Lib; using TUnit.Core; public class ExtraTests { [Test] public void Extra() => Derived.Report(2); }", "Extra,Reports")]
    [Arguments("a using static directive names it", "SuiteExtra.cs", "using static Lib.Reporter; using TUnit.Core; public class ExtraTests { [Test] public void Extra() => Report(2); }", "Extra,Reports")]
    [Arguments("a local alias names it", "SuiteExtra.cs", "using R = Lib.Reporter; using TUnit.Core; public class ExtraTests { [Test] public void Extra() => R.Report(2); }", "Extra,Reports")]
    [Arguments("a global using static directive in another file", "SuiteGlobal.cs", "global using static Lib.Reporter;", "Progresses,Reports")]
    [Arguments("a global alias in another file", "SuiteGlobal.cs", "global using R = Lib.Reporter; public static class Aliased { public static int Get() => R.Report(2); }", "Progresses,Reports")]
    [Arguments("a type nested in a derived type in another file", "SuiteNested.cs", "public partial class Holder { public static class Inner { public static int Get() => Report(2); } }", "Extra,Reports")]
    public async Task A_Changed_Static_Member_Only_Rebinds_Files_That_Can_Name_Its_Type(string scenario, string file, string text, string expected)
    {
        // progress.Report on another type, such as a generated mock of IProgress<T>, cannot bind to Reporter.Report (#8186).
        var files = new Dictionary<string, string>
        {
            ["Reporter.cs"] = "namespace Lib; public class Reporter { public static int Report(int value) => value * 2; } public class Derived : Reporter { }",
            ["Progress.cs"] = "namespace Lib; public sealed class Progress { public int Report(int value) => value; }",
            ["SuiteReporter.cs"] = "using Lib; using TUnit.Core; public class ReporterTests { [Test] public void Reports() => Reporter.Report(2); }",
            ["SuiteProgress.cs"] = "using Lib; using TUnit.Core; public class ProgressTests { [Test] public void Progresses() => new Progress().Report(2); }",
            ["SuiteOther.cs"] = "using TUnit.Core; public class OtherTests { [Test] public void Other() { } }"
        };
        if (file == "SuiteNested.cs")
        {
            files["SuiteHolder.cs"] = "public partial class Holder : Lib.Derived { }";
            files["SuiteExtra.cs"] = "using TUnit.Core; public class ExtraTests { [Test] public void Extra() => Holder.Inner.Get(); }";
        }

        if (file.Length > 0)
        {
            files[file] = text;
        }

        // The changed attribute makes the edit count for the whole type, not only for the callers of the method.
        var edited = Edit(files, ("Reporter.cs", "public static int Report(int value) => value * 2", "[System.ComponentModel.Browsable(false)] public static int Report(long value) => (int)(value * 2)"));
        await Assert.That(Select(files, edited)).IsEqualTo(expected).Because(scenario);
    }

    [Test]
    public async Task A_Changed_Static_Member_Rebinds_Files_That_Name_A_Type_Derived_From_Its_Type_In_Another_Assembly()
    {
        // Leaf : Middle : Owner, each in an assembly of its own. Leaf.Report() binds to Owner.Report although Leaf names neither.
        const string owner = "namespace Root; public class Owner { public static int Report(int value) => value; }";
        var root = Emit("Root", owner);
        var middle = Emit("Middle", "namespace Mid; public class Middle : Root.Owner { }", root);
        var leaf = Emit("Leaf", "namespace Top; public class Leaf : Mid.Middle { }", middle, root);
        var source = new SourceImpact { Reach = new() };
        source.Read("Root/Owner.cs", owner, owner.Replace("public static int Report(int value)", "[System.ComponentModel.Browsable(false)] public static int Report(long value)").Replace("=> value;", "=> (int)value;"), true);
        var compilation = CSharpCompilation.Create("Suite",
            [CSharpSyntaxTree.ParseText("using TUnit.Core; public class LeafTests { [Test] public void Reports() => Top.Leaf.Report(2); }", path: Path.GetFullPath("Suite/LeafTests.cs"))],
            [.. ImpactReachabilityTests.References, leaf, middle, root], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        await Assert.That(compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var (index, _) = WorkspaceAnalysis.Refresh(compilation, null, WorkspaceAnalysis.HashFiles(compilation, default), default, reachable: true);
        foreach (var part in index.Files.Values)
        {
            source.MergeFile("Suite", part.Index, part.Reach ?? [], compilation: compilation);
        }

        await Assert.That(source.Touched.Types).Contains("LeafTests");

        static MetadataReference Emit(string name, string code, params MetadataReference[] references)
        {
            using var stream = new MemoryStream();
            var result = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(code)], [.. ImpactReachabilityTests.References, .. references],
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)).Emit(stream);
            return result.Success ? MetadataReference.CreateFromImage(stream.ToArray()) : throw new InvalidOperationException(string.Join("\n", result.Diagnostics));
        }
    }

    [Test]
    public async Task A_Changed_Name_Only_Rebinds_Code_Of_Projects_That_Can_Use_The_File()
    {
        const string before = "namespace Other; public static class Helper { public static int Create(int a) => a; }";
        var source = new SourceImpact { Reach = new() };
        source.Read("Other/Helper.cs", before, before.Replace("public static int Create(int a)", "[System.ComponentModel.Browsable(false)] public static int Create(long a)").Replace("=> a;", "=> (int)a;"), true);
        var compilation = CSharpCompilation.Create("Fixture",
            [CSharpSyntaxTree.ParseText("namespace Lib; public static class Gadget { public static int Size() => Create(); private static int Create() => 2; }", path: Path.GetFullPath("Lib/Gadget.cs"))],
            ImpactReachabilityTests.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var (index, _) = WorkspaceAnalysis.Refresh(compilation, null, WorkspaceAnalysis.HashFiles(compilation, default), default, reachable: true);
        foreach (var part in index.Files.Values)
        {
            source.MergeFile("Fixture", part.Index, part.Reach ?? [], new HashSet<string>());
        }

        await Assert.That(source.Touched.Types).DoesNotContain("Lib.Gadget");
        foreach (var part in index.Files.Values)
        {
            source.MergeFile("Fixture", part.Index, part.Reach ?? [], new HashSet<string> { "Other/Helper.cs" });
        }

        await Assert.That(source.Touched.Types).Contains("Lib.Gadget");
    }

    [Test]
    [Arguments("the merge base output did not mention the name", "", false)]
    [Arguments("the merge base did not generate the file", null, false)]
    [Arguments("the merge base output mentioned the name", "Unused", true)]
    [Arguments("the merge base output is not known", "unknown", true)]
    public async Task A_Generated_File_Only_Rebinds_Names_That_Its_Merge_Base_Output_Mentioned(string scenario, string? before, bool rebound)
    {
        // A generator writes the added type into its factory because the edit added it. That mention was not bound to anything before.
        const string library = "namespace Lib; public sealed class Summary { }";
        var source = new SourceImpact { Reach = new() };
        source.Read("Lib/Lib.cs", library, library + " public sealed class Unused { }", true);
        var generated = Path.GetFullPath("Generated/Factory.g.cs");
        var compilation = CSharpCompilation.Create("Fixture",
            [CSharpSyntaxTree.ParseText(library + " public sealed class Unused { }", path: Path.GetFullPath("Lib/Lib.cs")),
                CSharpSyntaxTree.ParseText("namespace Gen; internal sealed class Factory { public object Create(System.Type type) => type == typeof(global::Lib.Unused) ? new global::Lib.Unused() : new global::Lib.Summary(); }", path: generated)],
            ImpactReachabilityTests.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var (index, _) = WorkspaceAnalysis.Refresh(compilation, null, WorkspaceAnalysis.HashFiles(compilation, default), default, reachable: true);
        foreach (var (path, part) in index.Files)
        {
            source.MergeFile("Fixture", part.Index, part.Reach ?? [], null, path == generated ? path : null);
        }

        // The rebinding waits for the merge base output.
        await Assert.That(source.Touched.Types).DoesNotContain("Gen.Factory").Because(scenario);
        await Assert.That(source.PendingRebinds).IsEquivalentTo([generated]).Because(scenario);
        source.ResolveRebinds(before == "unknown" ? null
            : before == null ? new Dictionary<string, HashSet<string>> { [generated] = [] }
            : new Dictionary<string, HashSet<string>> { [generated] = before.Length > 0 ? ["Lib", before] : ["Lib", "Summary"] });
        await Assert.That(source.Touched.Types.Contains("Gen.Factory")).IsEqualTo(rebound).Because(scenario);
        await Assert.That(source.Touched.Initialized.Contains("Gen.Factory")).IsEqualTo(rebound).Because(scenario);
        await Assert.That(source.PendingRebinds).IsEmpty().Because(scenario);
    }

    [Test]
    [Arguments("a comment above the caller", "    public int X()", "    // note\n    public int X()", "CallsX,CallsY")]
    [Arguments("a blank line inside the caller", "=> Log(\n", "=>\n        Log(\n", "CallsX,CallsY")]
    [Arguments("a line removed above every caller", "    // first\n", "", "CallsX,CallsY,Makes")]
    [Arguments("a comment above a constructor argument", "    public A Make()", "    // note\n    public A Make()", "CallsX,CallsY,Makes")]
    [Arguments("a comment below the callers", "    public int Log(", "    // note\n    public int Log(", "CallsY")]
    [Arguments("the same number of lines", "", "", "CallsY")]
    [Arguments("a comment above a call that passes the line", "    public int Z()", "    // note\n    public int Z()", "CallsY")]
    [Arguments("a comment above a conditional indexer", "    public int W()", "    // note\n    public int W()", "CallsW,CallsX,CallsY,Makes")]
    public async Task A_Moved_Line_Changes_What_CallerLineNumber_Passes(string scenario, string old, string text, string expected)
    {
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = """
                namespace Lib;
                public class A
                {
                    public A? Other;
                    public int this[int index, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0] => line;
                    public int W() => Other?[0] ?? 0;
                    // first
                    public A(int value = 0, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0) { }
                    public A Make() => new A(1);
                    public int X() => Log(
                        );
                    public int Y() => M(1);
                    public int Z() => Log(3);
                    public int Log([System.Runtime.CompilerServices.CallerLineNumber] int line = 0) => line;
                    public int M(int a) => a;
                }
                """.ReplaceLineEndings("\n"),
            ["Suite.cs"] = "using Lib; using TUnit.Core; public class Tests { [Test] public void CallsX() => new A().X(); [Test] public void CallsY() => new A().Y(); " +
                "[Test] public void CallsW() => new A().W(); [Test] public void CallsZ() => new A().Z(); [Test] public void Makes() => new A().Make(); }"
        };
        var edited = Edit(files, ("Lib.cs", "M(1)", "M(2)"));
        if (old.Length > 0)
        {
            edited = Edit(edited, ("Lib.cs", old, text));
        }

        await Assert.That(Select(files, edited)).IsEqualTo(expected).Because(scenario);
    }

    [Test]
    [Arguments("a comment above a call that leaves out its line", "Lib.cs", "    // first\n", "    // first\n    // more\n", "CallsR,CallsX")]
    [Arguments("a blank line below every call", "Lib.cs", "    public int Log(", "\n    public int Log(", "")]
    [Arguments("a comment that keeps its line", "Lib.cs", "// first", "// second", "")]
    [Arguments("a line removed above a call that leaves out its line", "Lib.cs", "    // first\n", "", "CallsR,CallsX")]
    [Arguments("spaces in an argument that CallerArgumentExpression passes on", "Lib.cs", "Text(1+2)", "Text(1 + 2)", "CallsQ")]
    [Arguments("a comment above an attribute of a type that takes the line", "Marked.cs", "// top\n", "// top\n// more\n", "all")]
    [Arguments("a comment above an attribute of the repository in a TUnit namespace", "Audit.cs", "// top\n", "// top\n// more\n", "all")]
    [Arguments("code that #if leaves out", "Other.cs", "=> 1;\n#endif", "=> 2;\n#endif", "all")]
    [Arguments("a comment above a collection initializer whose Add takes the line", "Bag.cs", "// top\n", "// top\n// more\n", "CallsG,CallsK")]
    [Arguments("a comment above a collection expression whose Add takes the line", "Bag.cs", "// list\n", "// list\n// more\n", "CallsK")]
    [Arguments("a comment above collection expressions whose elements pick an Add", "Mixed.cs", "// top\n", "// top\n// more\n", "Names")]
    [Arguments("a comment above an indexer initializer and a generic Add that take the line", "Indexed.cs", "// idx\n", "// idx\n// more\n", "Fills,Gens")]
    [Arguments("spaces in a hole of an interpolated string handler that passes its text on", "Handler.cs", "{a+b}", "{a + b}", "Writes")]
    [Arguments("spaces in a hole of a plain interpolated string", "Handler.cs", "{a*b}", "{a * b}", "")]
    [Arguments("spaces in a hole whose Append does not pass its text on", "Handler.cs", "{a-b}", "{a - b}", "")]
    [Arguments("spaces in the alignment of a hole whose Append passes it on", "Handler.cs", "{v,1+2}", "{v,1 + 2}", "Aligns")]
    [Arguments("a comment above a query whose implicit Select takes the line", "Query.cs", "// q\n", "// q\n// more\n", "Queries")]
    [Arguments("spaces in a collection expression whose Add does not pass its text on", "Bag.cs", "=> [5];", "=> [ 5 ];", "")]
    [Arguments("spaces in an element whose Add passes its text on", "Bag.cs", "{ 1+2, \"x\" }", "{ 1 + 2, \"x\" }", "CallsH")]
    [Arguments("a comment in an element when only the constructor leaves out the text", "Bag.cs", "new Box { 3 }", "new Box { 3 /* note */ }", "")]
    [Arguments("line breaks that a checkout turned into CRLF", "Lib.cs", "\n", "\r\n", "")]
    public async Task An_Edit_Of_Only_Comments_And_Blank_Lines_Selects_Only_What_Passes_A_Moved_Line(string scenario, string file, string old, string text,
        string expected)
    {
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = """
                namespace Lib;
                public sealed class LineAttribute([System.Runtime.CompilerServices.CallerLineNumber] int line = 0) : System.Attribute { public int Line { get; } = line; }
                public class A
                {
                    // first
                    public int X() => Log();
                    [Line] public int R() => 1;
                    public int Y() => 1;
                    public int Log([System.Runtime.CompilerServices.CallerLineNumber] int line = 0) => line;
                    public string Q() => Text(1+2);
                    public string Text(int value, [System.Runtime.CompilerServices.CallerArgumentExpression("value")] string text = "") => text;
                }
                """.ReplaceLineEndings("\n"),
            ["Other.cs"] = "namespace Lib;\npublic class B\n{\n#if NEVER\n    public int Z() => 1;\n#endif\n}\n",
            ["Marked.cs"] = "namespace Lib;\n// top\n[Line] public class C { }\n",
            ["Handler.cs"] = "namespace Lib;\n[System.Runtime.CompilerServices.InterpolatedStringHandler]\n" +
                "public ref struct Recorder\n{\n    public Recorder(int literalLength, int formattedCount) { }\n    public void AppendLiteral(string s) { }\n" +
                "    public void AppendFormatted(int value, [System.Runtime.CompilerServices.CallerArgumentExpression(\"value\")] string text = \"\") { }\n}\n" +
                "[System.Runtime.CompilerServices.InterpolatedStringHandler]\npublic ref struct Mixer\n{\n    public Mixer(int literalLength, int formattedCount) { }\n" +
                "    public void AppendLiteral(string s) { }\n    public void AppendFormatted(int value) { }\n" +
                "    public void AppendFormatted(string value, [System.Runtime.CompilerServices.CallerArgumentExpression(\"value\")] string text = \"\") { }\n}\n" +
                "[System.Runtime.CompilerServices.InterpolatedStringHandler]\npublic ref struct Aligner\n{\n    public Aligner(int literalLength, int formattedCount) { }\n" +
                "    public void AppendLiteral(string s) { }\n" +
                "    public void AppendFormatted(int value, int alignment, [System.Runtime.CompilerServices.CallerArgumentExpression(\"alignment\")] string text = \"\") { }\n}\n" +
                "public static class Log { public static int Write(Recorder recorder) => 0; public static int Plain(string text) => 0; public static int Mix(Mixer mixer) => 0; " +
                "public static int Align(Aligner aligner) => 0; }\n" +
                "public class Writer\n{\n    public int Run(int a, int b) => Log.Write($\"x{a+b}\");\n    public int Other(int a, int b) => Log.Plain($\"x{a*b}\");\n    public int Mixed(int a, int b, string name) => Log.Mix($\"{a-b}{name}\");\n    public int Align(int v) => Log.Align($\"{v,1+2}\");\n}\n",
            ["Query.cs"] = "namespace Lib;\n// q\n" +
                "public class Source { public Source Select(System.Func<int, int> f, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0) => this; }\n" +
                "public class Asks { public Source Run(Source s) => from x in s select x + 1; }\n",
            ["Indexed.cs"] = "namespace Lib;\n// idx\n" +
                "public class Grid { public int this[int i, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0] { get => line; set { } } }\n" +
                "public class Fill { public Grid Make() => new Grid { [1] = 2 }; }\n" +
                "public class Gen : System.Collections.IEnumerable { public void Add<T>(T value, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0) { } " +
                "public System.Collections.IEnumerator GetEnumerator() => null!; }\n" +
                "public class MakesGen { public Gen Make() => [Mixed.Seven()]; }\n",
            // [Seven()] calls Add(int), which takes no line; [Name()] calls the Add that takes one.
            ["Mixed.cs"] = "namespace Lib;\n// top\npublic class Mixed : System.Collections.IEnumerable\n{\n    public void Add(int value) { }\n" +
                "    public void Add(string value, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0) { }\n" +
                "    public System.Collections.IEnumerator GetEnumerator() => null!;\n    public static int Seven() => 7;\n    public static string Name() => \"a\";\n" +
                "}\npublic class Ints\n{\n    public Mixed Make() => [Mixed.Seven()];\n}\npublic class Strings\n{\n    public Mixed Make() => [Mixed.Name()];\n}\n",
            ["Bag.cs"] = "namespace Lib;\npublic class Bag : System.Collections.IEnumerable\n{\n    public int Last;\n" +
                "    public void Add(int value, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0) => Last = line;\n" +
                "    public System.Collections.IEnumerator GetEnumerator() => null!;\n    public Bag(int value = 0) { }\n" +
                "    public void Add(int value, string other, [System.Runtime.CompilerServices.CallerArgumentExpression(\"value\")] string text = \"\") { }\n}\n" +
                "public class Box : System.Collections.IEnumerable\n{\n    public Box(int value = 0, [System.Runtime.CompilerServices.CallerArgumentExpression(\"value\")] string text = \"\") { }\n" +
                "    public void Add(int value) { }\n    public System.Collections.IEnumerator GetEnumerator() => null!;\n}\n" +
                "public class G\n{\n// top\n    public Bag Make() => new Bag { 1 };\n}\n" +
                "public class K\n{\n// list\n    public Bag Make() => [1];\n}\n" +
                "public class Pair : System.Collections.IEnumerable\n{\n    public void Add(int value) { }\n" +
                "    public void Add(int value, string other, [System.Runtime.CompilerServices.CallerArgumentExpression(\"value\")] string text = \"\") { }\n" +
                "    public System.Collections.IEnumerator GetEnumerator() => null!;\n    public Pair Make() => [5];\n}\n" +
                "public class H\n{\n    public Bag Make() => new Bag(0) { { 1+2, \"x\" } };\n    public Box Pack() => new Box { 3 };\n}\n",
            ["Audit.cs"] = "namespace TUnit.Example;\n// top\n[Audit] public class D { }\n" +
                "public sealed class AuditAttribute([System.Runtime.CompilerServices.CallerLineNumber] int line = 0) : System.Attribute { }\n",
            ["Suite.cs"] = "using Lib; using TUnit.Core; public class Tests { [Test] public void CallsX() => new A().X(); [Test] public void CallsY() => new A().Y(); " +
                "[Test] public void CallsR() => new A().R(); [Test] public void CallsQ() => new A().Q(); [Test] public void CallsG() => new G().Make(); [Test] public void CallsH() => new H().Make(); [Test] public void Packs() => new H().Pack(); [Test] public void CallsK() => new K().Make(); [Test] public void Pairs() => new Pair().Make(); [Test] public void Mixes() => new Ints().Make(); [Test] public void Names() => new Strings().Make(); [Test] public void Fills() => new Fill().Make(); [Test] public void Gens() => new MakesGen().Make(); [Test] public void Writes() => new Writer().Run(1, 2); [Test] public void Plain() => new Writer().Other(1, 2); [Test] public void Mixes2() => new Writer().Mixed(1, 2, \"n\"); [Test] public void Aligns() => new Writer().Align(1); " +
                "[Test] public void Queries() => new Asks().Run(new Source()); }"
        };
        await Assert.That(Select(files, Edit(files, (file, old, text)))).IsEqualTo(expected).Because(scenario);
    }

    [Test]
    [Arguments("a body and a new test", "Lib.cs", "a + b", "b + a", "Suite.cs", "    [Test] public void Title", "    [Test] public void Added() { }\n    [Test] public void Title", "Added,Adds")]
    [Arguments("edits around a call whose text stays", "Suite.cs", "Sum(1, 2)", "Sum(2, 1)", "Suite.cs", "Check.That(3)", "Check.That(4)", "Adds,Unrelated")]
    [Arguments("spaces in an argument whose new text another call has", "Suite.cs", "Check.That(1 + 2)", "Check.That(1+2)", "Suite.cs", "1+2", "1+2", "Title")]
    [Arguments("spaces in the receiver of an extension method", "Suite.cs", "(1 + 2).Capture()", "(1+2).Capture()", "Suite.cs", "1+2", "1+2", "Receiver")]
    [Arguments("spaces in the receiver of a conditional extension call", "Suite.cs", "(a + 1)?.Capture()", "(a+1)?.Capture()", "Suite.cs", "1+2", "1+2", "Maybe")]
    [Arguments("CRLF in an argument over two lines", "Suite.cs", "Check.That(4 +\n", "Check.That(4 +\r\n", "Suite.cs", "4 +", "4 +", "Lines")]
    public async Task Moving_Tests_Or_Calls_Whose_Text_Stays_Selects_Only_The_Edits(string scenario, string firstFile, string first, string firstText,
        string secondFile, string second, string secondText, string expected)
    {
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = "namespace Lib; public static class Adder { public static int Sum(int a, int b) => a + b; } " +
                "public static class Check { public static string That(int value, [System.Runtime.CompilerServices.CallerArgumentExpression(\"value\")] string text = \"\") => text; " +
                "public static string Capture(this int value, [System.Runtime.CompilerServices.CallerArgumentExpression(\"value\")] string text = \"\") => text; }",
            ["Suite.cs"] = """
                using Lib;
                using TUnit.Core;
                public class Tests
                {
                    [Test] public void Adds() => Adder.Sum(1, 2);
                    [Test] public void Title() => Check.That(1 + 2);
                    [Test] public void Unrelated() => Check.That(3);
                    [Test] public void Same() => Check.That(1+2);
                    [Test] public void Receiver() => (1 + 2).Capture();
                    [Test] public void Maybe() { int? a = 1; (a + 1)?.Capture(); }
                    [Test] public void Lines() => Check.That(4 +
                        5);
                }
                """.ReplaceLineEndings("\n")
        };
        // TUnit's [Test] takes the line of the test, but only to report where it is.
        await Assert.That(Select(files, Edit(Edit(files, (firstFile, first, firstText)), (secondFile, second, secondText)))).IsEqualTo(expected).Because(scenario);
    }

    [Test]
    public async Task A_Line_Moved_In_A_File_With_Only_CR_Line_Breaks_Passes_Another_Line()
    {
        // Roslyn counts a lone CR as a line break.
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = "namespace Lib;\rpublic class A\r{\r    public int X() => Log();\r    public int Log([System.Runtime.CompilerServices.CallerLineNumber] int line = 0) => line;\r}\r",
            ["Suite.cs"] = "using Lib; using TUnit.Core; public class Tests { [Test] public void CallsX() => new A().X(); [Test] public void CallsLog() => new A().Log(); }"
        };
        await Assert.That(Select(files, Edit(files, ("Lib.cs", "{\r    public int X", "{\r\r    public int X")))).IsEqualTo("CallsX");
    }

    [Test]
    [Arguments("a comment", "class A { int X() => 1; }", "class A {\n    // note\n    int X() => 1; }", true)]
    [Arguments("a generic type", "class A<T> { int X() => 1; }", "class A<T>\n{ int X() => 1; }", true)]
    [Arguments("code that #if leaves out", "class A {\n#if NEVER\n int X() => 1;\n#endif\n}", "class A {\n#if NEVER\n int X() => 2;\n#endif\n}", false)]
    [Arguments("a #nullable directive", "#nullable enable\nclass A { string X() => \"\"; }", "#nullable disable\nclass A { string X() => \"\"; }", false)]
    [Arguments("a #nullable directive moved above a class", "class A { string X() => \"\"; }\n#nullable disable\nclass B { }", "#nullable disable\nclass A { string X() => \"\"; }\nclass B { }", false)]
    public async Task An_Edit_Of_Only_Comments_And_Whitespace_Can_Narrow(string scenario, string before, string after, bool narrows)
    {
        // Without this, the command line loads no project, so nothing can tell which calls pass a moved line.
        var source = new SourceImpact();
        source.Read("Code.cs", before, after, true);
        // Precise lets --semantic drop every test that reaches no changed member.
        await Assert.That(source.Precise).IsEqualTo(narrows).Because(scenario);
        await Assert.That(source.Changed).IsEmpty().Because(scenario);
        if (narrows)
        {
            await Assert.That(source.CanNarrow).IsTrue().Because(scenario);
            // A generator can write a comment or a line of the sources, so its output is compared with that of the merge base.
            await Assert.That(source.ComparesGenerated).IsTrue().Because(scenario);
        }
    }

    [Test]
    [Arguments("a comment that moves no passed line", "    public int Log(", "    // note\n    public int Log(", null, "")]
    [Arguments("a comment above a call that leaves out its line", "    public int X()", "    // note\n    public int X()", null, "CallsX")]
    [Arguments("a comment and a changed input that is no C# file", "    public int Log(", "    // note\n    public int Log(", "settings.json", "all")]
    public async Task An_Edit_Of_Only_Comments_Ignores_A_Hook_That_Calls_A_Library(string scenario, string old, string text, string? other, string expected)
    {
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = "namespace Lib;\npublic class A\n{\n    public int X() => Log();\n    public int Y() => 1;\n" +
                "    public int Log([System.Runtime.CompilerServices.CallerLineNumber] int line = 0) => line;\n}\n",
            ["Suite.cs"] = "using Lib; using TUnit.Core; public class Tests { [Before(HookType.Test)] public async System.Threading.Tasks.Task Setup() => " +
                "await System.Threading.Tasks.Task.Delay(1); [Test] public void CallsX() => new A().X(); [Test] public void CallsY() => new A().Y(); }"
        };
        await Assert.That(Select(files, Edit(files, ("Lib.cs", old, text)), other == null ? null : [other])).IsEqualTo(expected).Because(scenario);
    }

    [Test]
    [Arguments("an extension method", "public static class Ext { public static void Add(this Bucket b, int v, LINE) => b.Last = line; }", "CallsX")]
    [Arguments("a generic extension method", "public static class Ext { public static void Add<T>(this Bucket b, T v, LINE) => b.Last = line; }", "CallsX")]
    [Arguments("an extension method of a base type", "public static class Ext { public static void Add(this System.Collections.IEnumerable b, int v, LINE) { } }", "CallsX")]
    [Arguments("an extension block", "public static class Ext { extension(Bucket b) { public void Add(int v, LINE) => b.Last = line; } }", "CallsX")]
    [Arguments("an extension method that takes no line", "public static class Ext { public static void Add(this Bucket b, int v) => b.Last = v; }", "")]
    public async Task A_Collection_Expression_Can_Pass_Its_Line_To_An_Extension_Add(string scenario, string add, string expected)
    {
        foreach (var hook in new[] { "", "[Before(HookType.Test)] public async System.Threading.Tasks.Task Setup() => await System.Threading.Tasks.Task.Delay(1); " })
        {
            var files = new Dictionary<string, string>
            {
                ["Lib.cs"] = "namespace Lib;\npublic class A\n{\n    public object X() { Bucket b = [1]; return b.Last; }\n    public int Y() => 1;\n}\n",
                ["Bucket.cs"] = "namespace Lib;\npublic class Bucket : System.Collections.Generic.IEnumerable<int>\n{\n    public int Last;\n" +
                    "    public System.Collections.Generic.IEnumerator<int> GetEnumerator() => null!;\n" +
                    "    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => null!;\n}\n" +
                    add.Replace("LINE", "[System.Runtime.CompilerServices.CallerLineNumber] int line = 0"),
                ["Suite.cs"] = "using Lib; using TUnit.Core; public class Tests { " + hook +
                    "[Test] public void CallsX() => new A().X(); [Test] public void CallsY() => new A().Y(); }"
            };
            await Assert.That(Select(files, Edit(files, ("Lib.cs", "    public object X()", "    // note\n    public object X()")))).IsEqualTo(expected)
                .Because($"{scenario}, hook: {hook.Length > 0}");
        }
    }

    [Test]
    [Arguments("a method body", "public string X() => ", "$", "{1}", true, "CallsX")]
    [Arguments("a method body", "public string X() => ", "$$", "{{1}}", true, "CallsX")]
    [Arguments("a method body, without --reachable", "public string X() => ", "$", "{1}", false, "CallsX")]
    [Arguments("a field initializer", "public string X() => _x; private readonly string _x = ", "$", "{1}", true, "CallsX")]
    [Arguments("a field initializer", "public string X() => _x; private readonly string _x = ", "$$", "{{1}}", true, "CallsX")]
    [Arguments("a field initializer, without --reachable", "public string X() => _x; private readonly string _x = ", "$", "{1}", false, "all")]
    public async Task Moving_The_Closing_Quotes_Of_An_Interpolated_Raw_String_Changes_Its_Text(string scenario, string member, string dollars, string hole, bool types,
        string expected)
    {
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = "namespace Lib;\npublic class A\n{\n    " + member + dollars + "\"\"\"\n        one " + hole + "\n        two\n        \"\"\";\n" +
                "}\npublic static class B { public static int Y() => 1; }\n",
            ["Suite.cs"] = "using Lib; using TUnit.Core; public class Tests { [Test] public void CallsX() => new A().X(); [Test] public void CallsY() => B.Y(); }"
        };
        await Assert.That(Select(files, Edit(files, ("Lib.cs", "\n        \"\"\";", "\n    \"\"\";")), types: types)).IsEqualTo(expected).Because(scenario);
        await Assert.That(Select(files, Edit(files, ("Lib.cs", "\"\"\";", "\"\"\"; // note")), types: types)).IsEqualTo("").Because(scenario);
    }

    [Test]
    [Arguments("a comment in a file that the library only compiles", "=> 1; // note", true, false, false, "")]
    [Arguments("a comment in a file that the library only embeds", "=> 1; // note", false, true, false, "Suite,Rules")]
    [Arguments("a comment in a file that the library compiles and embeds", "=> 1; // note", true, true, false, "Suite,Rules")]
    [Arguments("a comment in a file that the library compiles and another test project copies", "=> 1; // note", true, false, true, "Rules")]
    [Arguments("a method body in a file that the library compiles and another test project copies", "=> 2;", true, false, true, "Rules")]
    public async Task An_Edit_Counts_Where_A_Project_Can_Read_The_File_As_Text(string scenario, string body, bool compiled, bool embedded, bool copied,
        string expected)
    {
        const string code = "namespace Lib;\npublic class A\n{\n    public static int X() => 1;\n}\n";
        var edited = code.Replace("=> 1;", body);
        ProjectInfo library = new("Lib.csproj") { Assemblies = { "Fixture" }, Inputs = { "Lib.cs" } };
        ProjectInfo suite = new("Suite.csproj") { Assemblies = { "Fixture" }, IsTest = true, References = { "Lib.csproj" }, Inputs = { "Suite.cs" } };
        ProjectInfo rules = new("Rules.csproj") { Assemblies = { "Fixture" }, IsTest = true, References = { "Lib.csproj" }, Inputs = { "Rules.cs" } };
        if (compiled)
        {
            library.Sources.Add("Lib.cs");
        }

        if (embedded)
        {
            library.RuntimeInputs.Add("Lib.cs");
        }

        if (copied)
        {
            rules.Inputs.Add("Lib.cs");
            rules.RuntimeInputs.Add("Lib.cs");
        }

        var source = new SourceImpact();
        source.Read("Lib.cs", code, edited, true);
        var compilation = CSharpCompilation.Create("Fixture",
            [CSharpSyntaxTree.ParseText(edited, path: Path.GetFullPath("Lib.cs")),
                CSharpSyntaxTree.ParseText("using TUnit.Core; public class Tests { [Test] public void Reads() => \"a\".ToString(); }", path: Path.GetFullPath("Suite.cs"))],
            ImpactReachabilityTests.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var (index, _) = WorkspaceAnalysis.Refresh(compilation, null, WorkspaceAnalysis.HashFiles(compilation, default), default, reachable: true);
        foreach (var part in index.Files.Values)
        {
            source.MergeFile("Fixture", part.Index, part.Reach ?? [], compilation: compilation);
        }

        string[] changes = ["Lib.cs"];
        ProjectInfo[] projects = [library, suite, rules];
        var planner = new TestPlanner(projects, new(), Impact.Analyze(projects, new(), changes, []), [], changes, source, false, true);
        var reasons = new[] { suite, rules }.ToDictionary(project => Path.GetFileNameWithoutExtension(project.Path), project => planner.Reason(project,
            new ImpactTest("Reads", "Tests", "Reads", []), [], sharedSetup: planner.SetupMayReachChange(project, false)));
        await Assert.That(string.Join(",", reasons.Where(pair => pair.Value != null).Select(pair => pair.Key))).IsEqualTo(expected).Because(scenario);
        await Assert.That(reasons.Values.OfType<string>().All(reason => reason.Contains("code can read the text of Lib.cs at run time"))).IsTrue().Because(scenario);
    }

    [Test]
    [Arguments(false, null)]
    [Arguments(true, "Project input or build graph changed (code can read the text of SuiteTemplate.cs at run time)")]
    public async Task A_Comment_In_A_File_Of_The_Test_Project_Counts_Only_When_It_Is_Copied(bool copied, string? expected)
    {
        const string code = "public class Template { }";
        ProjectInfo suite = new("Suite.csproj") { Assemblies = { "Fixture" }, IsTest = true, Inputs = { "Suite.cs", "SuiteTemplate.cs" }, Sources = { "Suite.cs", "SuiteTemplate.cs" } };
        if (copied)
        {
            suite.RuntimeInputs.Add("SuiteTemplate.cs");
        }

        var source = new SourceImpact();
        source.Read("SuiteTemplate.cs", code, code + " // note", true);
        var compilation = CSharpCompilation.Create("Fixture",
            [CSharpSyntaxTree.ParseText(code + " // note", path: Path.GetFullPath("SuiteTemplate.cs")),
                CSharpSyntaxTree.ParseText("using TUnit.Core; public class Tests { [Test] public void Reads() => \"a\".ToString(); }", path: Path.GetFullPath("Suite.cs"))],
            ImpactReachabilityTests.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var (index, _) = WorkspaceAnalysis.Refresh(compilation, null, WorkspaceAnalysis.HashFiles(compilation, default), default, reachable: true);
        foreach (var part in index.Files.Values)
        {
            source.MergeFile("Fixture", part.Index, part.Reach ?? [], compilation: compilation);
        }

        string[] changes = ["SuiteTemplate.cs"];
        var planner = new TestPlanner([suite], new(), Impact.Analyze([suite], new(), changes, []), [], changes, source, false, true);
        var confined = planner.OnlyTestSourcesChanged(suite);
        var setup = planner.SetupMayReachChange(suite, confined);
        // Edits that stay in the test project are judged by their calls, unless code can read the file.
        await Assert.That(confined).IsEqualTo(!copied);
        await Assert.That(planner.Reason(suite, new ImpactTest("Reads", "Tests", "Reads", []), [], testEdits: confined && !setup, sharedSetup: setup)).IsEqualTo(expected);
    }

    [Test]
    [Arguments("Compile", "", "", false)]
    [Arguments("Compile", "Never", "Never", false)]
    [Arguments("Compile", "PreserveNewest", "", true)]
    [Arguments("Compile", "", "Always", true)]
    [Arguments("None", "", "", false)]
    [Arguments("None", "Never", "", false)]
    [Arguments("None", "PreserveNewest", "", true)]
    [Arguments("AdditionalFiles", "PreserveNewest", "", false)]
    public async Task A_Compiled_Or_Listed_File_Is_A_Runtime_Input_Only_When_The_Build_Copies_It(string itemType, string copyToOutput, string copyToPublish, bool copied)
    {
        await Assert.That(ProjectReader.IsCopied(itemType, copyToOutput, copyToPublish)).IsEqualTo(copied);
    }

    [Test]
    public async Task Generated_Output_That_A_Comment_Changed_Counts_At_The_Level_Of_Types()
    {
        var source = new SourceImpact();
        source.Read("Code.cs", "class A { int X() => 1; }", "class A {\n    // note\n    int X() => 1; }", true);
        var generated = Path.GetFullPath("obj/Generator/Lines.g.cs");
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText("class A { int X() => 1; }", path: Path.GetFullPath("Code.cs")),
            CSharpSyntaxTree.ParseText("public static class Lines { public const int Of = 2; }", path: generated)], ImpactReachabilityTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        // The generator wrote another line than on the merge base.
        WorkspaceAnalysis.ResolveChanges(source, compilation, new HashSet<string> { generated }, default);
        await Assert.That(source.Touched.Types).Contains("Lines");
        await Assert.That(source.Precise).IsFalse();
        await Assert.That(source.CanNarrow).IsTrue();
    }

    [Test]
    [Arguments("library interface", "IDisposable", "", false, "")]
    [Arguments("qualified library type", "System.Collections.Generic.List<T>", "", false, "")]
    [Arguments("type nested beside it", "Helper", "", false, "")]
    [Arguments("type nested beside it that the edit removed too", "Helper", "Helper", false, "all")]
    [Arguments("configuration that the type around it inherits", "Handle", "", false, "all")]
    [Arguments("configuration that a base of the type around it inherits", "Base", "", false, "all")]
    [Arguments("type that a base of the type around it inherits", "Plain", "", false, "")]
    [Arguments("configuration that a base of the type around it inherited before the edit changed that base", "Base", "", true, "all")]
    [Arguments("configuration of the repository", "ConfigurationBase<Order>", "", false, "all")]
    public async Task A_Removed_Nested_Type_Is_Judged_By_The_Base_That_The_Types_Around_It_Find(string scenario, string type, string alsoRemoved, bool rebase,
        string expected)
    {
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = "namespace Lib { public static class Adder { public static int Add(int a, int b) => a + b; } public class Order { } public class Helper { } " +
                "public abstract class ConfigurationBase<T> : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<T> { public void Configure(T builder) { } } " +
                "public class EfHost { protected class Base : ConfigurationBase<Order> { } protected class Plain { } } public class PlainHost { protected class Base { } } " +
                "public class PoolBase : EfHost { protected class Handle : ConfigurationBase<Order> { } } }",
            ["Pool.cs"] = "using System;\nnamespace Lib; public sealed class Pool<T> : PoolBase { public int Size() => 1; private sealed class Helper : Order { } " +
                "private sealed class Lease : " + type + " { public void Dispose() { } } }",
            ["Suite.cs"] = "using TUnit.Core; public class Tests { [Test] public void Uses() => Lib.Adder.Add(1, 2); [Test] public void Size() => new Lib.Pool<int>().Size(); " +
                "[Test] public void Builds() => new Microsoft.EntityFrameworkCore.ModelBuilder().ApplyConfigurationsFromAssembly(typeof(Lib.Order).Assembly); }"
        };
        var edited = Edit(files, ("Pool.cs", "private sealed class Lease : " + type + " { public void Dispose() { } } ", ""));
        if (alsoRemoved.Length > 0)
        {
            edited = Edit(edited, ("Pool.cs", "private sealed class " + alsoRemoved + " : Order { } ", ""));
        }

        if (rebase)
        {
            // Now Base names a type that is no configuration, but Lease inherited the one of EfHost.
            edited = Edit(edited, ("Lib.cs", "PoolBase : EfHost", "PoolBase : PlainHost"));
        }

        var reasons = new Dictionary<string, string>();
        await Assert.That(Select(files, edited, reasons: reasons)).IsEqualTo(expected).Because(scenario);
        if (expected == "all")
        {
            await Assert.That(reasons["Uses"]).Contains($"Pool.cs: Lib.Pool<T>.Lease no longer lists {type.Replace(" ", "")}, which could have been an Entity Framework configuration");
        }
    }

    [Test]
    [Arguments("name that the assembly attributes do not mention", "\"lib\"", "Attempts")]
    [Arguments("name that the assembly attributes mention", "nameof(Lib.Retry.Limit)", "all")]
    public async Task A_Changed_Name_Only_Rebinds_Assembly_Attributes_That_Mention_It(string scenario, string value, string expected)
    {
        var files = new Dictionary<string, string>
        {
            ["Adder.cs"] = "namespace Lib; public static class Adder { public static int Add(int a, int b) => a + b; }",
            ["Retry.cs"] = "namespace Lib; public static class Retry { public static int Limit(int attempts, bool forever = false) => forever ? int.MaxValue : attempts; }",
            ["Setup.cs"] = "[assembly: System.Reflection.AssemblyMetadata(\"setup\", " + value + ")]\n" +
                "namespace Lib; public static class Setup { public static int Attempts() => Retry.Limit(3, forever: false); }",
            ["Suite.cs"] = "using Lib; using TUnit.Core; public class AdderTests { [Test] public void Adds() => Adder.Add(1, 2); } " +
                "public class SetupTests { [Test] public void Attempts() => Setup.Attempts(); }"
        };
        var edited = Edit(files, ("Retry.cs", "public static int Limit(int attempts, bool forever = false) => forever ? int.MaxValue : attempts", "[System.ComponentModel.Browsable(false)] public static int Limit(int attempts) => attempts"),
            ("Setup.cs", "Retry.Limit(3, forever: false)", "Retry.Limit(3)"));
        var reasons = new Dictionary<string, string>();
        await Assert.That(Select(files, edited, reasons: reasons)).IsEqualTo(expected).Because(scenario);
        if (expected == "all")
        {
            await Assert.That(reasons["Adds"]).IsEqualTo("Can run changed assembly attributes of Fixture");
        }
    }

    [Test]
    [Arguments("class A { #if DEBUG\n int a;\n#endif\n }", "class A { #if DEBUG\n int b;\n#endif\n }", "#if DEBUG")]
    [Arguments("class A { [TUnit.Core.BeforeEvery(TUnit.Core.HookType.Test)] public static void Setup() { } }", "class A { }", "A::Setup has an attribute that may be a hook (BeforeEvery)")]
    [Arguments("global using System.Linq; class A { }", "class A { }", "a global using directive changed")]
    [Arguments("class A : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<int> { }", "class A { }", "A no longer implements IEntityTypeConfiguration")]
    public async Task Says_Why_A_File_Cannot_Be_Compared(string before, string after, string reason)
    {
        var source = new SourceImpact();
        source.Read("Code.cs", before.Replace("#if", "\n#if"), after.Replace("#if", "\n#if"), true);
        await Assert.That(source.IsOpaque("Code.cs")).IsTrue();
        await Assert.That(source.OpaqueReason("Code.cs")).Contains(reason);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task The_Reason_For_Keeping_A_Project_Names_The_File(bool workspaceFailed)
    {
        var files = new Dictionary<string, string>(Files) { ["Code.cs"] = "namespace Lib; public class Hooks { [TUnit.Core.BeforeEvery(TUnit.Core.HookType.Test)] public static void Setup() { } }" };
        var edited = new Dictionary<string, string>(files) { ["Code.cs"] = "namespace Lib; public class Hooks { }" };
        var source = new SourceImpact();
        source.Read("Code.cs", files["Code.cs"], edited["Code.cs"], true);
        if (workspaceFailed)
        {
            // The fallback keeps no analysis, only the reason.
            source = source.Fallback();
            await Assert.That(source.IsOpaque("Code.cs")).IsFalse();
        }

        ProjectInfo library = new("Lib.csproj") { Assemblies = { "Fixture" }, Inputs = { "Code.cs" } };
        ProjectInfo suite = new("Suite.csproj") { Assemblies = { "Fixture" }, IsTest = true, References = { "Lib.csproj" }, Inputs = { "Suite.cs" } };
        var build = Impact.Analyze([library, suite], new(), ["Code.cs"], []);
        var planner = new TestPlanner([library, suite], new(), build, [], ["Code.cs"], source, false, true);
        var reason = planner.Reason(suite, new ImpactTest("Adds", "Suite.AdderTests", "Adds", []), []);
        await Assert.That(reason).Contains("Code.cs cannot be compared: Lib.Hooks::Setup has an attribute that may be a hook (BeforeEvery)");
    }

    [Test]
    [Arguments("added static method", "public static int Add(int a, int b) => a + b;", "public static int Add(int a, int b) => a + b; public static int Twice(int a) => a * 2;", "")]
    [Arguments("added instance method", "public int Ping() => 1;", "public int Ping() => 1; public int Pong() => 2;", "")]
    [Arguments("added constant", "public const string NotFound = \"NOT_FOUND\";", "public const string NotFound = \"NOT_FOUND\"; public const string Gone = \"GONE\";", "")]
    [Arguments("added property without initializer", "public int Ping() => 1;", "public int Ping() => 1; public string? Tag { get; set; }", "")]
    [Arguments("added auto-property with initializer", "public int Ping() => 1;", "public int Ping() => 1; public int Count { get; set; } = 1;", "Pings")]
    [Arguments("added event without initializer", "public int Ping() => 1;", "public int Ping() => 1; public event System.Action? Pinged;", "")]
    [Arguments("added static method in file with generic type", "public static int Add(int a, int b) => a + b;", "public static int Add(int a, int b) => a + b; public static int Twice(int a) => a * 2;", "")]
    public async Task Adding_Unused_Member_Or_Constant_Does_Not_Keep_Unrelated_Users(string scenario, string old, string replacement, string expected)
    {
        // Issue #8198: adding a method, property, event or const must not mark the whole type as changed.
        var extraGeneric = scenario.Contains("generic") ? "\npublic class Box<T> { }" : "";
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = """
                namespace Lib;
                public static class Adder { public static int Add(int a, int b) => a + b; }
                public sealed class MyHub { public int Ping() => 1; }
                public static class Codes { public const string NotFound = "NOT_FOUND"; }
                public static class Lookup { public static string Find(bool found) => found ? "ok" : Codes.NotFound; }
                """ + extraGeneric,
            ["Suite.cs"] = """
                using Lib;
                using TUnit.Core;
                public class Tests
                {
                    [Test] public void Adds() => _ = Adder.Add(1, 2);
                    [Test] public void Pings() => _ = new MyHub().Ping();
                    [Test] public void Finds() => _ = Lookup.Find(false);
                    [Test] public void Unrelated() => _ = 1 + 1;
                }
                """
        };
        await Assert.That(Select(files, Edit(files, ("Lib.cs", old, replacement)))).IsEqualTo(expected).Because(scenario);
    }

    // The edit changes the declaration of Edited. "Calls" uses it, and "Other" only uses another member of the type (#8324).
    [Test]
    [Arguments("accessibility", "private int Edited(int a) => a;", "public int Edited(int a) => a;")]
    [Arguments("optional parameter", "public int Edited(int a) => a;", "public int Edited(int a, int b = 1) => a;")]
    [Arguments("return type", "public int Edited(int a) => a;", "public long Edited(int a) => a;")]
    [Arguments("async", "public System.Threading.Tasks.Task Edited(int a) => null!;", "public async System.Threading.Tasks.Task Edited(int a) => await System.Threading.Tasks.Task.Yield();")]
    [Arguments("static", "public static int Edited(int a) => a;", "public static int Edited(int a, int b = 1) => a;")]
    [Arguments("private static", "private static int Edited(int a) => a;", "private static int Edited(int a, int b = 1) => a;")]
    public async Task A_Changed_Declaration_Only_Keeps_What_Calls_The_Method(string scenario, string old, string text)
    {
        foreach (var kind in (string[])["class", "record", "struct"])
        {
            var files = new Dictionary<string, string>
            {
                ["Lib.cs"] = "namespace Lib; public interface IService { int Other(int a); } public " + kind + " Service : IService { public int Other(int a) => a; public int Call() { _ = Edited(1); return 1; } " + old + " }",
                ["Suite.cs"] = "using Lib; using TUnit.Core; public class Tests { [Test] public void Calls() => new Service().Call(); [Test] public void Other() { " +
                    // Boxing a struct names it, so everything that reflection finds in it counts.
                    (kind == "struct" ? "new Service().Other(1);" : "IService service = new Service(); service.Other(1);") + " } }"
            };
            await Assert.That(Select(files, Edit(files, ("Lib.cs", old, text)))).IsEqualTo("Calls").Because(scenario + " in a " + kind);
        }
    }

    [Test]
    [Arguments("a base type", "public class Root { public int Edited(long a) => 1; } public class Service : Root { public int Other() => 1; public int Edited(int a) => 1; }",
        "Edited(int a)", "Edited(string a)", "_ = new Service().Edited(1);")]
    [Arguments("a delegate property of a base type", "public class Root { public System.Func<int, int> Edited => value => value + 10; } public class Service : Root { public int Other() => 1; public int Edited(int a) => a; }",
        "public int Edited(int a)", "private int Edited(int a)", "_ = new Service().Edited(1);")]
    [Arguments("a delegate field of a base type", "public class Root { public System.Func<int, int> Edited = value => value + 10; } public class Service : Root { public int Other() => 1; public int Edited(int a) => a; }",
        "public int Edited(int a)", "private int Edited(int a)", "_ = new Service().Edited(1);")]
    [Arguments("a base type, for a call without a receiver", "public class Root { public int Edited(long a) => 1; } public class Service : Root { public int Other() => 1; public int Go() => Edited(1); public int Edited(int a) => 1; }",
        "Edited(int a)", "Edited(string a)", "_ = new Service().Go();")]
    [Arguments("a base type, for a method group", "public class Root { public int Edited(int a) => 1; } public class Service : Root { public int Other() => 1; public int Edited(object a) => 1; public int Edited(int a, int b) => 1; }",
        "Edited(object a)", "Edited(string a)", "System.Func<int, int> run = new Service().Edited; _ = run(1);")]
    [Arguments("an extension method", "public static class More { public static int Edited(this Service service, int a) => a; } public class Root { } public class Service : Root { public int Other() => 1; public int Edited(int a) => a; }",
        "public int Edited(int a) => a; }", "public int Edited(string a) => 1; }", "_ = new Service().Edited(1);")]
    [Arguments("an extension method, behind a conditional access", "public static class More { public static int Edited(this Service service, int a) => a; } public class Root { } public class Service : Root { public int Other() => 1; public int Edited(int a) => a; }",
        "public int Edited(int a) => a; }", "public int Edited(string a) => 1; }", "Service? service = new(); _ = service?.Edited(1);")]
    public async Task A_Call_That_Binds_To_Another_Type_After_The_Edit_Is_Kept(string scenario, string code, string old, string text, string use)
    {
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = "namespace Lib; " + code,
            ["Suite.cs"] = "using Lib; using TUnit.Core; public class Tests { [Test] public void Calls() { " + use + " } [Test] public void Unrelated() { } }"
        };
        await Assert.That(Select(files, Edit(files, ("Lib.cs", old, text)))).IsEqualTo("Calls").Because(scenario);
    }

    // The call looks in types that never had the edited method, so it cannot have run it.
    [Test]
    [Arguments("inherited call", "_ = new Other().Edited(1);")]
    [Arguments("inherited call without a receiver", "_ = new Other().Go();")]
    public async Task A_Call_Of_An_Unrelated_Method_With_The_Same_Name_Is_Not_Kept(string scenario, string use)
    {
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = "namespace Lib; public class Root { public int Edited(int a) => 1; } public class Other : Root { public int Go() => Edited(1); } " +
                "public class Base { public int Edited(long a) => 1; } public class Middle : Base { public int Edited(int a) => a; } public class Leaf : Middle { }",
            ["Suite.cs"] = "using Lib; using TUnit.Core; public class Tests { [Test] public void Unrelated() { " + use + " } [Test] public void Calls() => _ = new Leaf().Edited(1); }"
        };
        await Assert.That(Select(files, Edit(files, ("Lib.cs", "public int Edited(int a) => a;", "public int Edited(string a) => 1;")))).IsEqualTo("Calls").Because(scenario);
    }

    [Test]
    public async Task A_Name_From_A_Static_Import_That_Binds_To_Another_Type_After_The_Edit_Is_Kept()
    {
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = "namespace Lib; public static class One { public static int Edited(int a) => a; } public static class Two { public static int Edited(long a) => 2; }",
            ["Suite.cs"] = "using static Lib.One; using static Lib.Two; using TUnit.Core; public class Tests { [Test] public void Calls() => _ = Edited(1); [Test] public void Other() { } }"
        };
        await Assert.That(Select(files, Edit(files, ("Lib.cs", "Edited(int a) => a", "Edited(string a) => 1")))).IsEqualTo("Calls");
    }

    // The method can have implemented the member, and the interface or a base type does now. The call names neither.
    [Test]
    [Arguments("default of the interface", "public interface IService { int Edited(int a) => 1; } public class Service : IService { public int Edited(int a) => a; }")]
    [Arguments("base type", "public interface IService { int Edited(int a); } public class Root { public int Edited(int a) => 1; } public class Service : Root, IService { public int Edited(int a) => a; }")]
    [Arguments("derived type", "public interface IService { int Edited(int a) => 1; } public class Root { public int Edited(int a) => a; } public class Service : Root, IService { }")]
    public async Task A_Method_That_No_Longer_Implements_An_Interface_Keeps_The_Type(string scenario, string code)
    {
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = "namespace Lib; " + code,
            ["Suite.cs"] = "using Lib; using TUnit.Core; public class Tests { [Test] public void Calls() { IService service = new Service(); service.Edited(1); } [Test] public void Other() { } }"
        };
        await Assert.That(Select(files, Edit(files, ("Lib.cs", "public int Edited(int a) => a;", "public int Edited(string a) => 1;")))).IsEqualTo("Calls").Because(scenario);
    }

    [Test]
    [Arguments("virtual", "public class Service { public int Other() => 1; public virtual int Edited(int a) => 1; }", "Edited(int a)", "Edited(long a)")]
    [Arguments("virtual before", "public class Service { public int Other() => 1; public virtual int Edited(int a) => a; }", "public virtual int", "public int")]
    [Arguments("attribute", "public class Service { public int Other() => 1; public int Edited(int a) => a; }", "public int Edited", "[System.Obsolete] public int Edited")]
    [Arguments("attribute of a parameter", "public class Service { public int Other() => 1; public int Edited(object? a) => 1; }", "object? a", "[System.Diagnostics.CodeAnalysis.AllowNull] object a")]
    [Arguments("method that C# calls", "public class Service { public int Other() => 1; public void Deconstruct(out int a, out int b) { a = 1; b = 1; } }", "out int b", "out long b")]
    [Arguments("renamed", "public class Service { public int Other() => 1; public int Edited(int a) => a; }", "Edited(int a)", "Renamed(int a)")]
    [Arguments("two overloads", "public class Service { public int Other() => 1; public int Edited(int a) => a; public int Edited(int a, int b) => a; }", "(int a", "(long c, int a")]
    public async Task A_Declaration_That_Matters_Without_A_Call_Keeps_The_Type(string scenario, string code, string old, string text)
    {
        var files = new Dictionary<string, string>
        {
            // Without a base type, a removed method is compared by its name.
            ["Lib.cs"] = "namespace Lib; public class Root { } " + code.Replace("class Service", "class Service : Root"),
            ["Suite.cs"] = "using Lib; using TUnit.Core; public class Tests { [Test] public void Uses() => new Service().Other(); [Test] public void Unrelated() { } }"
        };
        await Assert.That(Select(files, Edit(files, ("Lib.cs", old, text)))).IsEqualTo("Uses").Because(scenario);
    }

    [Test]
    public async Task A_Changed_Declaration_Keeps_The_Users_Of_A_Branch_That_The_Edit_Drops()
    {
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = "using System; namespace Lib; public class A { } public class B { } public class ForA { } public class ForB { } " +
                "public static class Helper { internal static object Get(Type type) { if (type == typeof(A)) return new ForA(); if (type == typeof(B)) return new ForB(); return null!; } } " +
                "public static class Resolver { public static object? Get<T>() => Helper.Get(typeof(T)); }",
            ["Suite.cs"] = "using Lib; using TUnit.Core; public class Tests { [Test] public void UsesA() => Resolver.Get<A>(); [Test] public void UsesB() => Resolver.Get<B>(); [Test] public void Other() { } }"
        };
        await Assert.That(Select(files, Edit(files, ("Lib.cs", "object Get(Type type)", "object? Get(Type type)"), ("Lib.cs", "if (type == typeof(B)) return new ForB(); ", ""))))
            .IsEqualTo("UsesA,UsesB");
    }

    [Test]
    public async Task A_Changed_Declaration_Keeps_Code_That_Lists_The_Members()
    {
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = "namespace Lib; public class Root { } public class Service : Root { public int Other() => 1; public int Edited(int a) => 1; }",
            ["Suite.cs"] = "using Lib; using TUnit.Core; public class Tests { [Test] public void Reflects() => _ = typeof(Service).GetMethods().Length; " +
                "[Test] public void Searches() => _ = typeof(Tests).Assembly.GetTypes().Length; [Test] public void Uses() => new Service().Other(); }"
        };
        await Assert.That(Select(files, Edit(files, ("Lib.cs", "Edited(int a)", "Edited(long a)")))).IsEqualTo("Reflects,Searches");
    }

    // A type that MVC found before the edit is gone from the index, or no longer one of those types (#8321).
    [Test]
    [Arguments("removed", "public class PingController { public int Get() => 1; }", "public class PingController { public int Get() => 1; }", "", "Mvc")]
    [Arguments("other base", "public class Ping : Microsoft.AspNetCore.Mvc.ControllerBase { }", " : Microsoft.AspNetCore.Mvc.ControllerBase", "", "Mvc")]
    [Arguments("added", "public class Marker { }", "public class Marker { }", "public class PingController { public int Get() => 1; } public class Marker { }", "Mvc")]
    [Arguments("added action", "public class PingController { }", "public class PingController { }", "public class PingController { public int Get() => 1; }", "Mvc")]
    [Arguments("field of another class", "public class Marker { public int A = 1; }", "public class Marker { public int A = 1; }", "public class Marker { public int A = 2; }", "")]
    public async Task Adding_Controllers_Keeps_The_Test_When_MVC_Can_Find_Other_Types(string scenario, string code, string old, string text, string expected)
    {
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = "namespace Lib; public class Kept { } " + code,
            ["Suite.cs"] = "using Microsoft.Extensions.DependencyInjection; using TUnit.Core; public class Tests { [Test] public void Mvc() => Registration.AddControllers(null!); [Test] public void Other() { } }"
        };
        await Assert.That(Select(files, Edit(files, ("Lib.cs", old, text)))).IsEqualTo(expected).Because(scenario);
    }

    [Test]
    [Arguments("typeof GetMethods", "typeof(Lib.Adder).GetMethods()", "public static int Add(int a, int b) => a + b;", "public static int Add(int a, int b) => a + b; public static int Twice(int a) => a * 2;")]
    [Arguments("typeof GetFields for const", "typeof(Lib.Codes).GetFields()", "public const string NotFound = \"NOT_FOUND\";", "public const string NotFound = \"NOT_FOUND\"; public const string Gone = \"GONE\";")]
    [Arguments("runtime GetType GetFields", "new Lib.MyHub().GetType().GetFields()", "public int Ping() => 1;", "public int Ping() => 1; public const int Max = 5;")]
    public async Task Adding_Member_Or_Constant_Still_Keeps_Reflecting_Tests(string scenario, string reflection, string old, string replacement)
    {
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = """
                namespace Lib;
                public static class Adder { public static int Add(int a, int b) => a + b; }
                public sealed class MyHub { public int Ping() => 1; }
                public static class Codes { public const string NotFound = "NOT_FOUND"; }
                """,
            ["Suite.cs"] = """
                using TUnit.Core;
                public class Tests
                {
                    [Test] public void Reflects() => _ = REFLECT.Length;
                    [Test] public void Calls() => _ = Lib.Adder.Add(1, 2) + new Lib.MyHub().Ping();
                }
                """.Replace("REFLECT", reflection)
        };
        await Assert.That(Select(files, Edit(files, ("Lib.cs", old, replacement)))).IsEqualTo("Reflects").Because(scenario);
    }

    [Test]
    [Arguments("record class auto-property", "public record R { public int Ping() => 1; }", "public record R { public int Ping() => 1; public int Count { get; init; } }", "Compares,Hashes,Prints")]
    [Arguments("record class field", "public record R { public int Ping() => 1; }", "public record R { public int Ping() => 1; public int Count; }", "Compares,Hashes,Prints")]
    [Arguments("record struct auto-property", "public record struct R { public int Ping() => 1; }", "public record struct R { public int Ping() => 1; public int Count { get; init; } }", "Compares,Hashes,Prints")]
    [Arguments("record constant", "public record R { public int Ping() => 1; }", "public record R { public int Ping() => 1; public const int Max = 5; }", "")]
    [Arguments("record method", "public record R { public int Ping() => 1; }", "public record R { public int Ping() => 1; public int Pong() => 2; }", "")]
    public async Task Adding_State_To_Record_Keeps_Users_Of_Synthesized_Members(string scenario, string old, string replacement, string expected)
    {
        // The compiler-written ToString, Equals and GetHashCode of a record read every instance field and property, which
        // reachability follows from a call to them to the added member.
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = "namespace Lib;\n" + old + "\n",
            ["Suite.cs"] = """
                using Lib;
                using TUnit.Core;
                public class Tests
                {
                    [Test] public void Prints() => _ = new R().ToString();
                    [Test] public void Compares() => _ = new R().Equals(new R());
                    [Test] public void Hashes() => _ = new R().GetHashCode();
                    [Test] public void Unrelated() => _ = 1 + 1;
                }
                """
        };
        await Assert.That(Select(files, Edit(files, ("Lib.cs", old, replacement)))).IsEqualTo(expected).Because(scenario);
    }

    [Test]
    public async Task Reordering_Retained_Field_Initializers_Keeps_Users()
    {
        // A reads B before or after B is initialized, so moving A changes what Read returns.
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = """
                namespace Lib;
                public static class Box
                {
                    public static readonly int A = Box.B;
                    public static readonly int B = 1;
                    public static int Read() => A;
                }
                """.ReplaceLineEndings("\n"),
            ["Suite.cs"] = """
                using Lib;
                using TUnit.Core;
                public class Tests
                {
                    [Test] public void Reads() => _ = Box.Read();
                    [Test] public void Unrelated() => _ = 1 + 1;
                }
                """
        };
        var after = Edit(files, ("Lib.cs", "    public static readonly int A = Box.B;\n    public static readonly int B = 1;", "    public static readonly int B = 1;\n    public static readonly int A = Box.B;"));
        await Assert.That(Select(files, after)).IsEqualTo("Reads");
    }

    [Test]
    public async Task Reordering_Retained_Interface_Field_Initializers_Keeps_Users()
    {
        // Interfaces narrow member edits too; a static field moved past the one it reads still changes Read.
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = """
                namespace Lib;
                public interface Flags
                {
                    static readonly int A = Flags.B;
                    static readonly int B = 1;
                    static int Read() => A;
                }
                """.ReplaceLineEndings("\n"),
            ["Suite.cs"] = """
                using Lib;
                using TUnit.Core;
                public class Tests
                {
                    [Test] public void Reads() => _ = Flags.Read();
                    [Test] public void Unrelated() => _ = 1 + 1;
                }
                """
        };
        var after = Edit(files, ("Lib.cs", "    static readonly int A = Flags.B;\n    static readonly int B = 1;", "    static readonly int B = 1;\n    static readonly int A = Flags.B;"));
        await Assert.That(Select(files, after)).IsEqualTo("Reads");
    }

    [Test]
    public async Task Adding_Field_To_Struct_Or_StructLayout_Still_Keeps_Users()
    {
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = """
                using System.Runtime.InteropServices;
                namespace Lib;
                public struct Point { public int X; public int Read() => X; }
                [StructLayout(LayoutKind.Sequential)]
                public sealed class LayoutBox { public int X; public int Read() => X; }
                """,
            ["Suite.cs"] = """
                using Lib;
                using TUnit.Core;
                public class Tests
                {
                    [Test] public void UsesPoint() => _ = default(Point).Read();
                    [Test] public void UsesBox() => _ = new LayoutBox().Read();
                    [Test] public void Unrelated() => _ = 1 + 1;
                }
                """
        };
        await Assert.That(Select(files, Edit(files, ("Lib.cs", "public sealed class LayoutBox { public int X;", "public sealed class LayoutBox { public int X; public int Y;")))).IsEqualTo("UsesBox");
        await Assert.That(Select(files, Edit(files, ("Lib.cs", "public struct Point { public int X;", "public struct Point { public int X; public int Y;")))).IsEqualTo("UsesPoint");
    }

    [Test]
    [Arguments("edited interface method signature", "void B(int y);", "void B(long y);", "")]
    [Arguments("added interface method", "void B(int y);", "void B(int y); void C();", "")]
    [Arguments("edited interface method with caller", "void B(int y);", "void B(long y);", "CallsB")]
    [Arguments("changed base type argument", "HubBase<IClient>", "HubBase<IOtherClient>", "Pings")]
    public async Task Changing_Interface_Member_Does_Not_Keep_Class_Using_Interface_As_Generic_Base_Argument(string scenario, string old, string replacement, string expected)
    {
        // Issue #8199: Hub<IClient> must not count as changed when a member of IClient is edited or added.
        var caller = scenario == "edited interface method with caller"
            ? "[Test] public void CallsB() => new MyHub().Clients!.B(1);"
            : "";
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = """
                namespace Lib;
                public interface IClient
                {
                    void A(string x);
                    void B(int y);
                }
                public interface IOtherClient { }
                public abstract class HubBase<T> where T : class
                {
                    public T? Clients { get; set; }
                }
                public sealed class MyHub : HubBase<IClient>
                {
                    public int Ping() => 1;
                }
                """,
            ["Suite.cs"] = """
                using Lib;
                using TUnit.Core;
                public class Tests
                {
                    [Test] public void Pings() => _ = new MyHub().Ping();
                    [Test] public void Unrelated() => _ = 1 + 1;
                    CALLER
                }
                """.Replace("CALLER", caller)
        };
        await Assert.That(Select(files, Edit(files, ("Lib.cs", old, replacement)))).IsEqualTo(expected).Because(scenario);
    }

    [Test]
    public async Task Adding_Interface_Member_Still_Keeps_Implementers_Of_The_Interface()
    {
        var files = new Dictionary<string, string>
        {
            ["Lib.cs"] = """
                namespace Lib;
                public interface IClient { void A(); }
                public abstract class HubBase<T> where T : class { public T? Clients { get; set; } }
                public sealed class MyHub : HubBase<IClient> { public int Ping() => 1; }
                public sealed class ClientImpl : IClient { public void A() { } }
                """,
            ["Suite.cs"] = """
                using Lib;
                using TUnit.Core;
                public class Tests
                {
                    [Test] public void Pings() => _ = new MyHub().Ping();
                    [Test] public void UsesImpl() => new ClientImpl().A();
                    [Test] public void Unrelated() => _ = 1 + 1;
                }
                """
        };
        await Assert.That(Select(files, Edit(files, ("Lib.cs", "void A(); }", "void A(); void C() { } }")))).IsEqualTo("UsesImpl");
    }

    [Test]
    [Arguments("value changed", "<value>Hello</value>", "<value>Hi</value>", "Greets")]
    [Arguments("unrelated key changed", "<value>Bye</value>", "<value>Cya</value>", "")]
    [Arguments("comment only changed", "<comment>old</comment>", "<comment>new</comment>", "")]
    [Arguments("entries reordered", "<data name=\"Greeting\"><value>Hello</value><comment>old</comment></data><data name=\"Farewell\"><value>Bye</value></data>",
        "<data name=\"Farewell\"><value>Bye</value></data><data name=\"Greeting\"><value>Hello</value><comment>old</comment></data>", "")]
    [Arguments("dynamic key reader kept for changed key", "<value>Bye</value>", "<value>Cya</value>", "Dynamic")]
    public async Task Editing_A_Resx_Value_Only_Keeps_Tests_Reading_That_Key_Or_Dynamic_Readers(string scenario, string old, string replacement, string expected)
    {
        // Issue #8193: compare .resx files by entry and match against ResourceManager / IStringLocalizer readers.
        const string resx = """
            <?xml version="1.0" encoding="utf-8"?>
            <root>
              <data name="Greeting"><value>Hello</value><comment>old</comment></data><data name="Farewell"><value>Bye</value></data>
            </root>
            """;
        var includeDynamic = scenario == "dynamic key reader kept for changed key";
        var code = """
            using System.Resources;
            namespace Lib;
            public static class Adder { public static int Add(int a, int b) => a + b; }
            public static class Greeter
            {
                private static readonly ResourceManager Resources = new("Lib.Messages", typeof(Greeter).Assembly);
                public static string Greet() => Resources.GetString("Greeting")!;
                public static string ReadDynamic(string k) => Resources.GetString(k)!;
            }
            """;
        var suite = """
            using Lib;
            using TUnit.Core;
            public class Tests
            {
                [Test] public void Adds() => _ = Adder.Add(1, 2);
                [Test] public void Greets() => _ = Greeter.Greet();
                [Test] public void Unrelated() => _ = 1 + 1;
                DYNAMIC
            }
            """.Replace("DYNAMIC", includeDynamic ? "[Test] public void Dynamic() => _ = Greeter.ReadDynamic(\"x\");" : "");
        ProjectInfo library = new("Lib.csproj")
        {
            Assemblies = { "Fixture" },
            Inputs = { "Lib.cs", "Messages.resx" },
            RuntimeInputs = { "Messages.resx" },
            EmbeddedResources = { ["Messages.resx"] = ["Lib.Messages"] }
        };
        ProjectInfo testProject = new("Suite.csproj")
        {
            Assemblies = { "Fixture" },
            IsTest = true,
            References = { "Lib.csproj" },
            Inputs = { "Suite.cs" }
        };
        var source = new SourceImpact();
        source.ReadResx("Messages.resx", resx, resx.Replace(old, replacement), ["Lib.Messages"]);
        var compilation = CSharpCompilation.Create("Fixture",
            [CSharpSyntaxTree.ParseText(code, path: Path.GetFullPath("Lib.cs")), CSharpSyntaxTree.ParseText(suite, path: Path.GetFullPath("Suite.cs"))],
            ImpactReachabilityTests.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        await Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var (index, _) = WorkspaceAnalysis.Refresh(compilation, null, WorkspaceAnalysis.HashFiles(compilation, default), default, reachable: true);
        foreach (var (path, part) in index.Files)
        {
            source.MergeFile("Fixture", part.Index, part.Reach ?? [], compilation: compilation, path: path);
        }

        string[] changes = ["Messages.resx"];
        ProjectInfo[] projects = [library, testProject];
        var build = Impact.Analyze(projects, new(), changes, []);
        var planner = new TestPlanner(projects, new(), build, [], changes, source, false, true);
        var tests = compilation.SyntaxTrees.Select(tree => compilation.GetSemanticModel(tree))
            .SelectMany(model => model.SyntaxTree.GetRoot().DescendantNodes().Select(node => model.GetDeclaredSymbol(node)).OfType<IMethodSymbol>())
            .Where(method => method.GetAttributes().Any(attribute => attribute.AttributeClass?.Name == "TestAttribute")).ToArray();
        var kept = tests.Where(test => planner.Reason(testProject, new ImpactTest(test.Name, test.ContainingType.ToDisplayString(), test.Name, []), []) != null)
            .Select(test => test.Name).Order(StringComparer.Ordinal).ToArray();
        await Assert.That(string.Join(",", kept)).IsEqualTo(expected).Because(scenario);
    }

    [Test]
    [Arguments("a localizer whose resources sit in a ResourcesPath folder", "Lib.Resources.Greeter", true)]
    [Arguments("a localizer of a nested type", "Lib.Outer+Greeter", true)]
    [Arguments("a localizer of another type", "Lib.Resources.Other", false)]
    [Arguments("a reassigned local manager", "Lib.Two", true)]
    [Arguments("a local manager assigned once", "Lib.Two", false)]
    [Arguments("a manager property that other types can set", "Lib.Two", true)]
    [Arguments("a manager field assigned from a parameter", "Lib.Two", true)]
    [Arguments("a local manager replaced through deconstruction", "Lib.Two", true)]
    [Arguments("a local manager reassigned from a field", "Lib.Two", true)]
    [Arguments("a local manager copied from a field", "Lib.Two", true)]
    [Arguments("a local manager copied from a field", "Lib.One", false)]
    [Arguments("a manager built with reordered named arguments", "Lib.Messages", true)]
    [Arguments("a manager built with reordered named arguments", "Lib.Other", false)]
    [Arguments("a manager named by a nested type", "Lib.Messages", true)]
    [Arguments("a manager named by a nested type", "Lib.Outer.Messages", false)]
    [Arguments("a manager named by a generic type", "Lib.Box`1", true)]
    [Arguments("a manager named by a top-level type", "Lib.Reader", true)]
    [Arguments("a manager method captured as a delegate", "Lib.Messages", true)]
    [Arguments("a manager method captured as a delegate", "Lib.Other", false)]
    [Arguments("a manager method passed as a method group", "Lib.Messages", true)]
    [Arguments("a manifest stream method captured as a delegate", "Lib.Other", true)]
    [Arguments("a localizer of a type parameter", "Lib.Greeter", true)]
    [Arguments("a lazily created Designer.cs manager", "Lib.Other", false)]
    [Arguments("a lazily created Designer.cs manager", "Lib.Messages", true)]
    public async Task A_Resource_Read_Matches_Every_Base_Name_The_Reader_Can_Use(string scenario, string changedBase, bool kept)
    {
        // A read whose base name is not certain must match every resource it can read, or a changed entry skips its readers.
        var reader = scenario switch
        {
            "a localizer whose resources sit in a ResourcesPath folder" or "a localizer of another type" =>
                "public sealed class Greeter(IStringLocalizer<Greeter> localizer) { public string Read() => localizer[\"Greeting\"]; }",
            "a localizer of a type parameter" =>
                "public sealed class Greeter { } public static class Reader { public static string Read<T>(IStringLocalizer<T> localizer) => localizer[\"Greeting\"]; }",
            "a localizer of a nested type" =>
                "public static class Outer { public sealed class Greeter(IStringLocalizer<Greeter> localizer) { public string Read() => localizer[\"Greeting\"]; } }",
            "a reassigned local manager" =>
                "public static class Reader { public static string Read() { var rm = new ResourceManager(\"Lib.One\", typeof(Reader).Assembly); " +
                "rm = new ResourceManager(\"Lib.Two\", typeof(Reader).Assembly); return rm.GetString(\"Greeting\")!; } }",
            "a local manager assigned once" =>
                "public static class Reader { public static string Read() { var rm = new ResourceManager(\"Lib.One\", typeof(Reader).Assembly); " +
                "return rm.GetString(\"Greeting\")!; } }",
            "a local manager replaced through deconstruction" =>
                "public static class Reader { public static string Read() { var rm = new ResourceManager(\"Lib.One\", typeof(Reader).Assembly); int ignored; " +
                "(rm, ignored) = (new ResourceManager(\"Lib.Two\", typeof(Reader).Assembly), 0); return rm.GetString(\"Greeting\")!; } }",
            "a local manager reassigned from a field" =>
                "public static class Reader { private static readonly ResourceManager Other = new(\"Lib.Two\", typeof(Reader).Assembly); " +
                "public static string Read() { var rm = new ResourceManager(\"Lib.One\", typeof(Reader).Assembly); rm = Other; return rm.GetString(\"Greeting\")!; } }",
            "a local manager copied from a field" =>
                "public static class Reader { private static readonly ResourceManager Other = new(\"Lib.Two\", typeof(Reader).Assembly); " +
                "public static string Read() { var rm = Other; return rm.GetString(\"Greeting\")!; } }",
            "a manager built with reordered named arguments" =>
                "public static class Reader { public static string Read() { var rm = new ResourceManager(usingResourceSet: typeof(ResourceSet), " +
                "baseName: \"Lib.Messages\", assembly: typeof(Reader).Assembly); return rm.GetString(\"Greeting\")!; } }",
            "a manager named by a nested type" =>
                "public static class Outer { public sealed class Messages { } } " +
                "public static class Reader { public static string Read() { var rm = new ResourceManager(typeof(Outer.Messages)); return rm.GetString(\"Greeting\")!; } }",
            "a manager named by a generic type" =>
                "public sealed class Box<T> { } " +
                "public static class Reader { public static string Read() { var rm = new ResourceManager(typeof(Box<int>)); return rm.GetString(\"Greeting\")!; } }",
            "a manager named by a top-level type" =>
                "public static class Reader { public static string Read() { var rm = new ResourceManager(typeof(Reader)); return rm.GetString(\"Greeting\")!; } }",
            "a manager method captured as a delegate" =>
                "public static class Reader { private static readonly ResourceManager Manager = new(\"Lib.Messages\", typeof(Reader).Assembly); " +
                "public static string Read() { System.Func<string, string?> read = Manager.GetString; return read(\"Greeting\")!; } }",
            "a manager method passed as a method group" =>
                "public static class Reader { public static object? Read() { var rm = new ResourceManager(\"Lib.Messages\", typeof(Reader).Assembly); " +
                "return Apply(rm.GetObject, \"Greeting\"); } private static object? Apply(System.Func<string, object?> f, string key) => f(key); }",
            "a manifest stream method captured as a delegate" =>
                "public static class Reader { public static string Read() { System.Func<string, System.IO.Stream?> open = typeof(Reader).Assembly.GetManifestResourceStream; " +
                "return open(\"Lib.Messages.resources\") is null ? \"\" : \"x\"; } }",
            "a manager property that other types can set" =>
                "public static class Reader { public static ResourceManager Manager { get; set; } = new(\"Lib.One\", typeof(Reader).Assembly); " +
                "public static string Read() => Manager.GetString(\"Greeting\")!; }",
            "a manager field assigned from a parameter" =>
                "public static class Reader { private static ResourceManager _manager = new(\"Lib.One\", typeof(Reader).Assembly); " +
                "public static void Use(ResourceManager manager) => _manager = manager; public static string Read() => _manager.GetString(\"Greeting\")!; }",
            _ =>
                "public static class Reader { private static ResourceManager? resourceMan; " +
                "internal static ResourceManager ResourceManager { get { if (resourceMan is null) { var temp = new ResourceManager(\"Lib.Messages\", typeof(Reader).Assembly); resourceMan = temp; } return resourceMan; } } " +
                "public static string Read() => ResourceManager.GetString(\"Greeting\")!; }"
        };
        var code = """
            using System.Resources;
            using Microsoft.Extensions.Localization;
            namespace Microsoft.Extensions.Localization
            {
                public interface IStringLocalizer { string this[string name] { get; } }
                public interface IStringLocalizer<out T> : IStringLocalizer { }
            }
            namespace Lib
            {
                READER
            }
            """.Replace("READER", reader);
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(code)], ImpactReachabilityTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        await Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty().Because(scenario);
        var reads = Reachability.Index(compilation.GetSemanticModel(compilation.SyntaxTrees[0])).Members.Values
            .SelectMany(member => member.Resources ?? []).ToArray();
        await Assert.That(reads).IsNotEmpty().Because(scenario);
        await Assert.That(reads.Any(read => ResxImpact.Matches(read, changedBase + "::Greeting"))).IsEqualTo(kept)
            .Because($"{scenario}: {string.Join(", ", reads)}");
    }

    [Test]
    public async Task A_Resx_Beside_A_Same_Named_CSharp_File_Is_Named_After_Its_First_Class()
    {
        // MSBuild names Labels.resx beside Labels.cs after the first class that Labels.cs declares, not after the path.
        var directory = Path.Combine(Path.GetTempPath(), "tunit-impact-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "Labels.cs"), "namespace Widgets { internal record struct S; public partial class Display { class Inner { } } }");
            var resx = Path.Combine(directory, "Labels.fr.resx");
            await Assert.That(ResxImpact.DependentTypeName(resx, null, useConvention: true)).IsEqualTo("Widgets.Display");
            await Assert.That(ResxImpact.DependentTypeName(resx, null, useConvention: false)).IsNull();
            await Assert.That(ResxImpact.DependentTypeName(resx, "Labels.cs", useConvention: false)).IsEqualTo("Widgets.Display");
            await Assert.That(ResxImpact.DependentTypeName(Path.Combine(directory, "Other.resx"), null, useConvention: true)).IsNull();
            await Assert.That(ResxImpact.FirstClassName("namespace A.B; class C { }")).IsEqualTo("A.B.C");
            // As the SDK names them (checked with dotnet build): a record class counts, a record struct does not, and #if is not
            // evaluated, so a class in an inactive branch counts.
            await Assert.That(ResxImpact.FirstClassName("namespace Widgets { internal record R; public partial class Display { } }")).IsEqualTo("Widgets.R");
            await Assert.That(ResxImpact.FirstClassName("namespace Widgets { internal record class R; class D { } }")).IsEqualTo("Widgets.R");
            await Assert.That(ResxImpact.FirstClassName("namespace Widgets { record struct S; class D { } }")).IsEqualTo("Widgets.D");
            await Assert.That(ResxImpact.FirstClassName("namespace Widgets\n{\n#if FEATURE\n    class ConditionalLabels { }\n#endif\n    class FallbackLabels { }\n}\n"))
                .IsEqualTo("Widgets.ConditionalLabels");
            await Assert.That(ResxImpact.FirstClassName("namespace Widgets\n{\n#if FEATURE\n    class A { }\n#else\n    class B { }\n#endif\n}\n"))
                .IsEqualTo("Widgets.A");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    [Arguments("a compiled C# file", "Rules.cs", "Source")]
    [Arguments("a C# file only read by analyzers", "Rules.cs", "AnalyzerInput")]
    [Arguments("a C# file both compiled and read by analyzers", "Rules.cs", "Source")]
    [Arguments("a deleted C# file the merge base compiled and analyzers read", "Rules.cs", "Source")]
    [Arguments("an embedded resource", "Messages.resx", "EmbeddedResx")]
    [Arguments("an embedded resource also copied as content", "Messages.resx", "Opaque")]
    public async Task A_Changed_File_Is_Compared_By_Every_Role_A_Project_Gives_It(string scenario, string file, string expected)
    {
        ProjectInfo library = new("Lib.csproj");
        switch (scenario)
        {
            case "a compiled C# file":
                library.Sources.Add(file);
                break;
            case "a C# file only read by analyzers":
                library.AnalyzerInputs.Add(file);
                break;
            case "a C# file both compiled and read by analyzers":
                library.Sources.Add(file);
                library.AnalyzerInputs.Add(file);
                break;
            case "a deleted C# file the merge base compiled and analyzers read":
                // The current evaluation no longer lists it under Compile; the merge base did.
                library.BaselineSources.Add(file);
                library.AnalyzerInputs.Add(file);
                break;
            default:
                library.RuntimeInputs.Add(file);
                library.EmbeddedResources[file] = ["One.Messages", "Two.Messages"];
                if (scenario == "an embedded resource also copied as content")
                {
                    library.NonEmbeddedResx.Add(file);
                }

                break;
        }

        var kind = SourceImpact.Classify(file, types: true, [library], null, out var baseNames);
        await Assert.That(kind.ToString()).IsEqualTo(expected).Because(scenario);
        if (kind == SourceImpact.ChangedFileKind.EmbeddedResx)
        {
            // Target frameworks that name the file differently each keep their name.
            await Assert.That(baseNames!).IsEquivalentTo(["One.Messages", "Two.Messages"]);
        }
    }

    [Test]
    public async Task The_Merge_Base_Keeps_Every_Resource_Name_And_Use_Of_A_Resx()
    {
        ProjectInfo current = new("Lib.csproj") { EmbeddedResources = { ["Messages.resx"] = ["Two.Messages"] } };
        ProjectInfo previous = new("Lib.csproj") { EmbeddedResources = { ["Messages.resx"] = ["One.Messages"] }, NonEmbeddedResx = { "Messages.resx" } };
        GraphStore.MergeBaseline([current], [previous]);
        await Assert.That(current.EmbeddedResources["Messages.resx"]).IsEquivalentTo(["One.Messages", "Two.Messages"]);
        await Assert.That(current.NonEmbeddedResx).Contains("Messages.resx");
    }

    [Test]
    public async Task Culture_Specific_Resx_Maps_To_Neutral_Base_Name()
    {
        var baseName = ResxImpact.BaseName("/repo/src/Lib", "/repo/src/Lib/Messages.fr.resx", "Lib", null, null, null);
        await Assert.That(baseName).IsEqualTo("Lib.Messages");
        var regional = ResxImpact.BaseName("/repo/src/Lib", "/repo/src/Lib/Sub/Messages.en-US.resx", "Lib", null, null, null);
        await Assert.That(regional).IsEqualTo("Lib.Sub.Messages");
    }

    [Test]
    [Arguments(false, "")]
    [Arguments(true, "all")]
    public async Task Analyzer_Only_AdditionalFiles_Selects_No_Tests_Unless_Also_Runtime_Input(bool alsoRuntime, string expected)
    {
        // Issue #8194: editing an analyzer-only AdditionalFiles input (like BannedSymbols.txt) selects no tests when no generator output changes.
        ProjectInfo library = new("Lib.csproj")
        {
            Assemblies = { "Fixture" },
            Inputs = { "Lib.cs", "BannedSymbols.txt" },
            AnalyzerInputs = { "BannedSymbols.txt" }
        };
        if (alsoRuntime)
        {
            library.RuntimeInputs.Add("BannedSymbols.txt");
        }

        ProjectInfo testProject = new("Suite.csproj")
        {
            Assemblies = { "Fixture" },
            IsTest = true,
            References = { "Lib.csproj" },
            Inputs = { "Suite.cs" }
        };
        var source = new SourceImpact();
        if (SourceImpact.IsAnalyzerOnly("BannedSymbols.txt", [library, testProject], null))
        {
            source.ReadAnalyzerFile("BannedSymbols.txt", "M:System.Console.Beep");
        }
        else
        {
            source.Read("BannedSymbols.txt", null, null, true);
        }

        var compilation = CSharpCompilation.Create("Fixture",
            [CSharpSyntaxTree.ParseText(Library, path: Path.GetFullPath("Lib.cs")), CSharpSyntaxTree.ParseText(Suite, path: Path.GetFullPath("Suite.cs"))],
            ImpactReachabilityTests.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var (index, _) = WorkspaceAnalysis.Refresh(compilation, null, WorkspaceAnalysis.HashFiles(compilation, default), default, reachable: true);
        foreach (var (path, part) in index.Files)
        {
            source.MergeFile("Fixture", part.Index, part.Reach ?? [], compilation: compilation, path: path);
        }

        string[] changes = ["BannedSymbols.txt"];
        ProjectInfo[] projects = [library, testProject];
        var build = Impact.Analyze(projects, new(), changes, []);
        var planner = new TestPlanner(projects, new(), build, [], changes, source, false, true);
        var tests = compilation.SyntaxTrees.Select(tree => compilation.GetSemanticModel(tree))
            .SelectMany(model => model.SyntaxTree.GetRoot().DescendantNodes().Select(node => model.GetDeclaredSymbol(node)).OfType<IMethodSymbol>())
            .Where(method => method.GetAttributes().Any(attribute => attribute.AttributeClass?.Name == "TestAttribute")).ToArray();
        var kept = tests.Where(test => planner.Reason(testProject, new ImpactTest(test.Name, test.ContainingType.ToDisplayString(), test.Name, []), []) != null)
            .Select(test => test.Name).Order(StringComparer.Ordinal).ToArray();
        var result = kept.Length == tests.Length && tests.Length > 1 ? "all" : string.Join(",", kept);
        await Assert.That(result).IsEqualTo(expected);
    }

    [Test]
    [Arguments("plain top-level statement", "System.Console.WriteLine(greeting);", "System.Console.WriteLine(greeting + \"!\");", "InspectsProgram,ReadsEntryPoint,UsesWebApplicationFactory")]
    [Arguments("top-level local function", "static string Format(string s) => Greeter.Greet(s);", "static string Format(string s) => Greeter.Greet(s) + \"!\";", "InspectsProgram,ReadsEntryPoint,UsesWebApplicationFactory")]
    [Arguments("top-level statement with added using", "using App;\n", "using App;\nusing System.Text;\n", "ReadsEntryPoint,UsesWebApplicationFactory")]
    [Arguments("top-level statement and using changed together", "using App;\nvar greeting = Format(\"world\");", "using App;\nusing System.Text;\nvar greeting = Format(\"earth\");", "InspectsProgram,ReadsEntryPoint,UsesWebApplicationFactory")]
    [Arguments("partial class Program unchanged", "public partial class Program { public static int Helper() => 1; }", "public partial class Program { public static int Helper() => 1; }", "")]
    [Arguments("partial class Program member edited", "public static int Helper() => 1;", "public static int Helper() => 2;", "CallsProgramHelper,InspectsProgram,ReadsEntryPoint,UsesWebApplicationFactory")]
    public async Task Top_Level_Statement_Edits_Select_Only_Tests_That_Can_Run_The_Entry_Point(string scenario, string old, string replacement, string expected)
    {
        // Issue #8207: top-level statements compile to Program.<Main>$, so editing them should only keep tests
        // that can reach the entry point (e.g. WebApplicationFactory<Program>, typeof(Program), Assembly.EntryPoint).
        var files = new Dictionary<string, string>
        {
            ["Program.cs"] = """
                using App;
                var greeting = Format("world");
                System.Console.WriteLine(greeting);
                static string Format(string s) => Greeter.Greet(s);
                public partial class Program { public static int Helper() => 1; }
                """.ReplaceLineEndings("\n"),
            ["Greeter.cs"] = """
                namespace App;
                public static class Greeter { public static string Greet(string name) => "Hello, " + name; }
                """.ReplaceLineEndings("\n"),
            ["Lib.cs"] = Library.ReplaceLineEndings("\n"),
            ["Suite.cs"] = """
                using App;
                using Lib;
                using TUnit.Core;
                namespace Suite;
                public class AdderTests { [Test] public void Adds() => Adder.Add(1, 2); }
                public class GreeterTests { [Test] public void Greets() => Greeter.Greet("x"); }
                public class ProgramTests
                {
                    [Test] public void CallsProgramHelper() => Program.Helper();
                    [Test] public void InspectsProgram() => _ = typeof(Program).Name;
                    [Test] public void ReadsEntryPoint() => _ = typeof(Greeter).Assembly.EntryPoint;
                    [Test] public void UsesWebApplicationFactory() => _ = new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>();
                }
                """.ReplaceLineEndings("\n")
        };

        var after = old == replacement ? files : Edit(files, ("Program.cs", old, replacement));
        await Assert.That(Select(files, after, outputKind: OutputKind.ConsoleApplication)).IsEqualTo(expected).Because(scenario);
        if (scenario == "plain top-level statement")
        {
            // Without --reachable, top-level statement edits still fall back conservatively.
            await Assert.That(Select(files, after, types: false, outputKind: OutputKind.ConsoleApplication)).IsEqualTo("all");
        }
    }

    [Test]
    [Arguments("an edited statement", "Program.cs", "\"old\"", "\"new\"")]
    [Arguments("a using that rebinds a statement", "Program.cs", "using V1;", "using V2;")]
    [Arguments("a helper that the unchanged entry point calls", "Versions.cs", "\"v1\"", "\"v1!\"")]
    public async Task Top_Level_Statement_Edits_In_A_Test_Executable_Keep_Every_Test(string scenario, string file, string old, string replacement)
    {
        // The test executable's own top-level statements, and what they call, run before every test, though no test calls Program.<Main>$.
        var files = new Dictionary<string, string>
        {
            ["Versions.cs"] = """
                namespace V1 { public static class Source { public static string Name() => "v1"; } }
                namespace V2 { public static class Source { public static string Name() => "v2"; } }
                """.ReplaceLineEndings("\n"),
            ["Program.cs"] = """
                using V1;
                System.Environment.SetEnvironmentVariable("MODE", "old");
                System.Environment.SetEnvironmentVariable("NAME", Source.Name());
                """.ReplaceLineEndings("\n"),
            ["Lib.cs"] = Library.ReplaceLineEndings("\n"),
            ["Suite.cs"] = """
                using Lib;
                using TUnit.Core;
                namespace Suite;
                public class AdderTests { [Test] public void Adds() => Adder.Add(1, 2); }
                public class ModeTests { [Test] public void ReadsMode() => _ = System.Environment.GetEnvironmentVariable("MODE"); }
                """.ReplaceLineEndings("\n")
        };

        var platform = CSharpCompilation.Create("Microsoft.Testing.Platform", [CSharpSyntaxTree.ParseText("namespace Microsoft.Testing.Platform { public class Host { } }")],
            ImpactReachabilityTests.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)).ToMetadataReference();
        var after = Edit(files, (file, old, replacement));
        await Assert.That(Select(files, after, references: [platform], outputKind: OutputKind.ConsoleApplication)).IsEqualTo("all").Because(scenario);
        // An application's entry point runs only when a test calls it.
        await Assert.That(Select(files, after, outputKind: OutputKind.ConsoleApplication)).IsEqualTo("").Because(scenario);
    }

    [Test]
    public async Task Rebinding_A_Top_Level_Statement_Through_A_Changed_Using_Selects_Only_Entry_Point_Tests()
    {
        // Changing a using directive in a top-level file without editing any statement still marks Program.<Main>$
        // when the import rebinds a name in the top-level statements (#8207).
        var files = new Dictionary<string, string>
        {
            ["Versions.cs"] = """
                namespace V1 { public static class Source { public static string Name() => "v1"; } }
                namespace V2 { public static class Source { public static string Name() => "v2"; } }
                """.ReplaceLineEndings("\n"),
            ["Program.cs"] = """
                using V1;
                System.Console.WriteLine(Source.Name());
                """.ReplaceLineEndings("\n"),
            ["Lib.cs"] = Library.ReplaceLineEndings("\n"),
            ["Suite.cs"] = """
                using Lib;
                using TUnit.Core;
                namespace Suite;
                public class AdderTests { [Test] public void Adds() => Adder.Add(1, 2); }
                public class HostTests
                {
                    [Test] public void InspectsProgram() => _ = typeof(Program).Name;
                }
                """.ReplaceLineEndings("\n")
        };

        var after = Edit(files, ("Program.cs", "using V1;", "using V2;"));
        await Assert.That(Select(files, after, outputKind: OutputKind.ConsoleApplication)).IsEqualTo("InspectsProgram");
    }

    [Test]
    public async Task Top_Level_Statement_Using_Mutable_Static_State_Stays_Conservative()
    {
        var files = new Dictionary<string, string>
        {
            ["State.cs"] = "namespace App; public static class AppState { public static int Count; }",
            ["Program.cs"] = """
                using App;
                AppState.Count = 1;
                System.Console.WriteLine(AppState.Count);
                """.ReplaceLineEndings("\n"),
            ["Lib.cs"] = Library.ReplaceLineEndings("\n"),
            ["Suite.cs"] = """
                using Lib;
                using TUnit.Core;
                namespace Suite;
                public class AdderTests { [Test] public void Adds() => Adder.Add(1, 2); }
                public class HostTests { [Test] public void InspectsProgram() => _ = typeof(Program).Name; }
                """.ReplaceLineEndings("\n")
        };

        var after = Edit(files, ("Program.cs", "AppState.Count = 1;", "AppState.Count = 2;"));
        await Assert.That(Select(files, after, outputKind: OutputKind.ConsoleApplication)).IsEqualTo("all");
    }

    [Test]
    public async Task Editing_A_Callee_Of_A_Top_Level_Local_Function_Keeps_Entry_Point_Tests()
    {
        var files = new Dictionary<string, string>
        {
            ["Program.cs"] = """
                using App;
                System.Console.WriteLine(Format("world"));
                static string Format(string s) => Greeter.Greet(s);
                """.ReplaceLineEndings("\n"),
            ["Greeter.cs"] = """
                namespace App;
                public static class Greeter { public static string Greet(string name) => "Hello, " + name; }
                """.ReplaceLineEndings("\n"),
            ["Lib.cs"] = Library.ReplaceLineEndings("\n"),
            ["Suite.cs"] = """
                using App;
                using Lib;
                using TUnit.Core;
                namespace Suite;
                public class AdderTests { [Test] public void Adds() => Adder.Add(1, 2); }
                public class GreeterTests { [Test] public void Greets() => Greeter.Greet("x"); }
                public class HostTests { [Test] public void InspectsProgram() => _ = typeof(Program).Name; }
                """.ReplaceLineEndings("\n")
        };

        var after = Edit(files, ("Greeter.cs", "\"Hello, \" + name", "\"Hi, \" + name"));
        await Assert.That(Select(files, after, outputKind: OutputKind.ConsoleApplication)).IsEqualTo("Greets,InspectsProgram");
    }

    [Test]
    public async Task Adding_Or_Removing_All_Top_Level_Statements_Stays_Conservative()
    {
        var source = new SourceImpact();
        source.Read("Program.cs", "class Helper { }", "System.Console.WriteLine(1);\nclass Helper { }", types: true);
        await Assert.That(source.IsOpaque("Program.cs")).IsTrue();

        var removed = new SourceImpact();
        removed.Read("Program.cs", "System.Console.WriteLine(1);\nclass Helper { }", "class Helper { }", types: true);
        await Assert.That(removed.IsOpaque("Program.cs")).IsTrue();
    }
}
