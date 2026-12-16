extern alias analysis;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using analysis::TUnit.ImpactAnalysis;
using ImpactTest = analysis::TUnit.Engine.ImpactData.ImpactTest;

namespace TUnit.UnitTests;

public class ImpactReachabilityTests
{
    // Compiled separately, so the analysis sees these as code outside the repository.
    private const string Framework = """
        using System;
        using System.Reflection;
        namespace TUnit.Core
        {
            public enum HookType { Test, Class, Assembly, TestSession }
            public class TestAttribute : Attribute { }
            public class BeforeAttribute(HookType hookType) : Attribute { public HookType HookType => hookType; }
            public class BeforeEveryAttribute(HookType hookType) : Attribute { public HookType HookType => hookType; }
            public class MethodDataSourceAttribute(string name) : Attribute { public string Name => name; }
            public class ClassDataSourceAttribute<T> : Attribute { }
        }
        namespace Microsoft.EntityFrameworkCore
        {
            public interface IEntityTypeConfiguration<T> { void Configure(T builder); }
            public class ModelBuilder { public void ApplyConfigurationsFromAssembly(Assembly assembly) { } }
        }
        namespace Microsoft.Extensions.DependencyInjection
        {
            public interface IServiceCollection { }
            public static class Registration
            {
                public static void AddSingleton<T>(this IServiceCollection services) { }
                public static void AddOptions(this IServiceCollection services) { }
                public static void AddControllers(this IServiceCollection services) { }
            }
        }
        namespace Microsoft.AspNetCore.Mvc.Testing { public class WebApplicationFactory<T> { } }
        namespace Aspire.Hosting { public interface IProjectMetadata { string ProjectPath { get; } } }
        namespace ThirdParty
        {
            public interface IHandler { void Handle(); }
            public static class Library
            {
                public static void AddLibrary(this Microsoft.Extensions.DependencyInjection.IServiceCollection services) { }
                public static void Use(object value) { }
            }
        }
        """;

    private static readonly MetadataReference[] References = CreateReferences();

    private static MetadataReference[] CreateReferences()
    {
        var platform = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(path => Path.GetFileName(path).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(path) is "netstandard.dll" or "mscorlib.dll")
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)).ToArray();
        using var stream = new MemoryStream();
        var result = CSharpCompilation.Create("Framework", [CSharpSyntaxTree.ParseText(Framework)], platform,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)).Emit(stream);
        if (!result.Success)
        {
            throw new InvalidOperationException(string.Join("\n", result.Diagnostics));
        }

        return [.. platform, MetadataReference.CreateFromImage(stream.ToArray())];
    }

    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Threading.Tasks;
        using Microsoft.EntityFrameworkCore;
        using Microsoft.Extensions.DependencyInjection;
        using ThirdParty;
        using TUnit.Core;

        """;

    // Every scenario edits the body of App.Changed.
    private const string App = "public static class App { public static void Changed() { } public static void Other() { } }";

    private static SourceImpact Edit(string code, bool console = false)
    {
        var compilation = CSharpCompilation.Create("Fixture",
            [CSharpSyntaxTree.ParseText(Usings + code, path: "Fixture.cs"), CSharpSyntaxTree.ParseText(App, path: "App.cs")], References,
            new CSharpCompilationOptions(console ? OutputKind.ConsoleApplication : OutputKind.DynamicallyLinkedLibrary));
        var errors = compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        if (errors.Length > 0)
        {
            throw new InvalidOperationException(string.Join("\n", errors.Select(error => error.ToString())));
        }

        var source = new SourceImpact { Reach = new() };
        if (!source.Compare(App, App.Replace("void Changed() { }", "void Changed() { Other(); }")))
        {
            throw new InvalidOperationException("The edit must be a body edit.");
        }

        foreach (var model in compilation.SyntaxTrees.Select(tree => compilation.GetSemanticModel(tree)))
        {
            source.Index(model);
            source.Reach.Merge("Fixture", Reachability.Index(model));
        }

        return source;
    }

    private static string Outcome(SourceImpact source, string type = "Tests", string method = "Check")
    {
        var (hit, unknown) = source.Reach!.Follow(type, method, ["Fixture"], source.Changed);
        return hit != null ? "runs" : unknown != null ? "unknown: " + unknown : "unaffected";
    }

    [Test]
    [Arguments("direct call", "class Tests { [Test] public void Check() => App.Changed(); }")]
    [Arguments("stored method group", "class Tests { [Test] public void Check() { Action run = App.Changed; Library.Use(run); } }")]
    [Arguments("interface on a created type", """
        interface IPrice { void Read(); }
        class Price : IPrice { public void Read() => App.Changed(); }
        class Tests { [Test] public void Check() => Run(new Price()); static void Run(IPrice price) => price.Read(); }
        """)]
    [Arguments("type created after the interface call is seen", """
        interface IPrice { void Read(); }
        class Price : IPrice { public void Read() => App.Changed(); }
        class Tests { [Test] public void Check() { IPrice price = Make(); price.Read(); } static IPrice Make() => Build(); static IPrice Build() => new Price(); }
        """)]
    [Arguments("interface call that lands on an override", """
        interface IPrice { void Read(); }
        class Price : IPrice { public virtual void Read() { } }
        class Discount : Price { public override void Read() => App.Changed(); }
        class Tests { [Test] public void Check() { IPrice price = new Discount(); price.Read(); } }
        """)]
    [Arguments("override called through the base class", """
        abstract class Price { public void Read() => Load(); protected abstract void Load(); }
        class Discount : Price { protected override void Load() => App.Changed(); }
        class Tests { [Test] public void Check() => new Discount().Read(); }
        """)]
    [Arguments("boxed struct", """
        interface IPrice { void Read(); }
        struct Price : IPrice { public void Read() => App.Changed(); }
        class Tests { [Test] public void Check() { IPrice price = default(Price); price.Read(); } }
        """)]
    [Arguments("external interface", """
        class Handler : IHandler { public void Handle() => App.Changed(); }
        class Tests { [Test] public void Check() => Library.Use(new Handler()); }
        """)]
    [Arguments("registered service", """
        class Service { public Service() => App.Changed(); }
        class Tests { [Test] public void Check() => Register(null!); static void Register(IServiceCollection services) => services.AddSingleton<Service>(); }
        """)]
    [Arguments("typeof", "class Service { void Run() => App.Changed(); } class Tests { [Test] public void Check() => Library.Use(typeof(Service)); }")]
    [Arguments("type by constant name", "class Service { void Run() => App.Changed(); } class Tests { [Test] public void Check() => Library.Use(Type.GetType(\"Service\")!); }")]
    [Arguments("unsafe accessor", """
        class Service { void Run() => App.Changed(); }
        class Tests
        {
            [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = "Run")] static extern void Run(Service service);
            [Test] public void Check() => Run(null!);
        }
        """)]
    [Arguments("static initializer", """
        static class Cache { public static readonly int Size = Read(); public static readonly int Other = 1; static int Read() { App.Changed(); return 1; } }
        class Tests { [Test] public void Check() => Library.Use(Cache.Other); }
        """)]
    [Arguments("test class constructor", "class Tests { public Tests() => App.Changed(); [Test] public void Check() { } }")]
    [Arguments("test class field", "class Tests { int _size = Read(); static int Read() { App.Changed(); return 1; } [Test] public void Check() { } }")]
    [Arguments("disposal of the test class", "class Tests : IDisposable { public void Dispose() => App.Changed(); [Test] public void Check() { } }")]
    [Arguments("using declaration", """
        class Scope : IDisposable { public void Dispose() => App.Changed(); }
        class Tests { [Test] public void Check() { using var scope = new Scope(); } }
        """)]
    [Arguments("hook in the class", "class Tests { [Before(HookType.Test)] public void Setup() => App.Changed(); [Test] public void Check() { } }")]
    [Arguments("hook in a base class", """
        class Base { [Before(HookType.Class)] public static void Setup() => App.Changed(); }
        class Tests : Base { [Test] public void Check() { } }
        """)]
    [Arguments("session hook elsewhere", "class Hooks { [Before(HookType.TestSession)] public static void Setup() => App.Changed(); } class Tests { [Test] public void Check() { } }")]
    [Arguments("hook before every test", "class Hooks { [BeforeEvery(HookType.Test)] public static void Setup() => App.Changed(); } class Tests { [Test] public void Check() { } }")]
    [Arguments("module initializer", """
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Run() => App.Changed(); }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("method data source", """
        class Tests { public static int[] Rows() { App.Changed(); return [1]; } [Test, MethodDataSource("Rows")] public void Check(int row) { } }
        """)]
    [Arguments("fixture on the class", "class Fixture { public Fixture() => App.Changed(); } [ClassDataSource<Fixture>] class Tests(Fixture fixture) { [Test] public void Check() => Library.Use(fixture); }")]
    [Arguments("fixture on a parameter", "class Fixture { public Fixture() => App.Changed(); } class Tests { [Test] public void Check([ClassDataSource<Fixture>] Fixture fixture) { } }")]
    [Arguments("fixture on a property the test ignores", """
        class Fixture { public Fixture() => App.Changed(); }
        class Tests { [ClassDataSource<Fixture>] public required Fixture Data { get; init; } [Test] public void Check() { } }
        """)]
    [Arguments("custom attribute", "class AuditAttribute : Attribute { public AuditAttribute() => App.Changed(); } class Tests { [Test, Audit] public void Check() { } }")]
    [Arguments("model configuration", """
        class Order { }
        class OrderConfiguration : IEntityTypeConfiguration<Order> { public void Configure(Order builder) => App.Changed(); }
        class Tests { [Test] public void Check() => new ModelBuilder().ApplyConfigurationsFromAssembly(typeof(Tests).Assembly); }
        """)]
    [Arguments("implicit conversion", """
        class Price { public static implicit operator int(Price price) { App.Changed(); return 1; } }
        class Tests { [Test] public void Check() { int value = new Price(); Library.Use(value); } }
        """)]
    [Arguments("collection initializer", """
        class Basket : List<int> { public void Add(string item) => App.Changed(); }
        class Tests { [Test] public void Check() => Library.Use(new Basket { "x" }); }
        """)]
    public async Task Keeps_Tests_That_Can_Run_The_Change(string scenario, string code)
    {
        await Assert.That(Outcome(Edit(code))).IsEqualTo("runs").Because(scenario);
    }

    [Test]
    [Arguments("dynamic", "class Tests { [Test] public void Check() { dynamic value = 1; value.Run(); } }")]
    [Arguments("type search", "class Tests { [Test] public void Check() => Library.Use(typeof(Tests).Assembly.GetTypes()); }")]
    [Arguments("type by name", "class Tests { [Test] public void Check() => Library.Use(Type.GetType(\"Missing\")!); }")]
    [Arguments("type by computed name", "class Tests { [Test] public void Check() => Library.Use(Type.GetType(Environment.NewLine)!); }")]
    [Arguments("other process", "class Tests { [Test] public void Check() => System.Diagnostics.Process.Start(\"app\"); }")]
    [Arguments("controllers", "class Tests { [Test] public void Check() => Register(null!); static void Register(IServiceCollection services) => services.AddControllers(); }")]
    [Arguments("library registration", "class Tests { [Test] public void Check() => Register(null!); static void Register(IServiceCollection services) => services.AddLibrary(); }")]
    [Arguments("in-process application", "class Tests { [Test] public void Check() => Library.Use(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Tests>()); }")]
    [Arguments("derived application factory", """
        class Factory : Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Tests> { }
        [ClassDataSource<Factory>] class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("Aspire project", """
        class Api : Aspire.Hosting.IProjectMetadata { public string ProjectPath => ""; }
        class Tests { [Test] public void Check() => Start<Api>(); static void Start<T>() { } }
        """)]
    public async Task Keeps_Tests_With_Calls_It_Cannot_Follow(string scenario, string code)
    {
        await Assert.That(Outcome(Edit(code))).StartsWith("unknown").Because(scenario);
    }

    [Test]
    [Arguments("no call", "class Tests { [Test] public void Check() => App.Other(); }")]
    [Arguments("external call", "class Tests { [Test] public async Task Check() { await Task.Yield(); Library.Use(1); } }")]
    [Arguments("platform type by name", "class Tests { [Test] public void Check() => Library.Use(Type.GetType(\"Any.Name, System.Net.Http\")!); }")]
    [Arguments("framework registration", "class Tests { [Test] public void Check() => Register(null!); static void Register(IServiceCollection services) => services.AddOptions(); }")]
    [Arguments("other implementation", """
        interface IPrice { void Read(); }
        class Price : IPrice { public void Read() { } }
        class Discount : IPrice { public void Read() => App.Changed(); }
        class Tests { [Test] public void Check() { IPrice price = new Price(); price.Read(); } }
        """)]
    [Arguments("hook of another class", "class Others { [Before(HookType.Test)] public void Setup() => App.Changed(); } class Tests { [Test] public void Check() { } }")]
    [Arguments("other test in the class", "class Tests { [Test] public void Check() { } [Test] public void Another() => App.Changed(); }")]
    public async Task Drops_Tests_That_Cannot_Run_The_Change(string scenario, string code)
    {
        await Assert.That(Outcome(Edit(code))).IsEqualTo("unaffected").Because(scenario);
    }

    [Test]
    public async Task Follows_Top_Level_Statements()
    {
        var source = Edit("""
            App.Changed();
            class Tests { [Test] public void Check() => Library.Use(typeof(Program)); }
            """, console: true);
        await Assert.That(Outcome(source)).IsEqualTo("runs");
    }

    [Test]
    public async Task Follows_Inherited_And_Generic_Tests()
    {
        var source = Edit("""
            class Base<T> { [Test] public void Check() => App.Changed(); }
            class Derived : Base<int> { [Test] public void Own() { } }
            """);
        await Assert.That(Outcome(source, "Base`1")).IsEqualTo("runs");
        await Assert.That(Outcome(source, "Derived")).IsEqualTo("runs");
        await Assert.That(Outcome(source, "Derived", "Own")).IsEqualTo("unaffected");
        await Assert.That(Outcome(source, "Derived", "Missing")).StartsWith("unknown");
        await Assert.That(Outcome(source, "Missing")).StartsWith("unknown");
    }

    [Test]
    public async Task Planner_Narrows_An_Application_Edit_Only_When_Asked()
    {
        const string code = """
            interface IPrice { void Read(); }
            class Price : IPrice { public void Read() { } }
            class Tests
            {
                [Test] public void Check() => App.Changed();
                [Test] public void Other() { IPrice price = new Price(); price.Read(); }
                [Test] public void Search() => Library.Use(typeof(Tests).Assembly.GetTypes());
            }
            """;
        var project = new ProjectInfo("Tests.csproj") { Assemblies = { "Fixture" }, IsTest = true };
        var source = Edit(code);
        await Assert.That(Kept(source)).IsEqualTo("Check,Search");

        source.Reach = null;
        await Assert.That(Kept(source)).IsEqualTo("Check,Other,Search");

        source = Edit(code);
        source.Unresolved.Add(Path.GetFullPath("Tests.csproj"));
        await Assert.That(Kept(source)).IsEqualTo("Check,Other,Search");

        string Kept(SourceImpact impact)
        {
            var planner = new TestPlanner([project], new(), [new Selection(project.Path, true, "App.cs", [])], [], ["App.cs"], impact, false, true);
            var setup = planner.SetupMayReachChange(project, false);
            return string.Join(",", new[] { "Check", "Other", "Search" }.Where(method =>
                planner.Reason(project, new ImpactTest(method, "Tests", method, []), [], sharedSetup: setup) != null));
        }
    }

    [Test]
    public async Task Static_State_Keeps_Project_Selection()
    {
        // Another test can observe the value without running the changed method.
        const string code = "static class State { public static int Value; public static void Set() { Value = 1; } } class Tests { [Test] public void Check() { } }";
        var source = new SourceImpact { Reach = new() };
        await Assert.That(source.Compare(Usings + code, Usings + code.Replace("Value = 1", "Value = 2"))).IsTrue();
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(Usings + code)], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var model = compilation.GetSemanticModel(compilation.SyntaxTrees[0]);
        source.Index(model);
        source.Reach.Merge("Fixture", Reachability.Index(model));
        await Assert.That(source.CanFollowTests).IsFalse();
    }

    [Test]
    [Arguments("override", "class Base { public virtual void Read() { } } class Price : Base { public override void Read() => App.Changed(); }", "public override void Read() => App.Changed();")]
    [Arguments("hidden base method", "class Base { public void Read() { } } class Price : Base { public new void Read() => App.Changed(); }", "public new void Read() => App.Changed();")]
    [Arguments("disposal", "class Price { public void Dispose() => App.Changed(); }", "public void Dispose() => App.Changed();")]
    public async Task Removing_A_Method_That_Redirects_Calls_Keeps_Project_Selection(string scenario, string code, string removed)
    {
        // The deleted method is no longer in the index, so no test appears to run it.
        await Assert.That(new SourceImpact().Compare(code, code.Replace(removed, ""))).IsFalse().Because(scenario);
    }

    [Test]
    public async Task Removing_An_Overload_Keeps_Tests_That_Call_The_Other()
    {
        const string removed = "public void Read(int value) { }";
        const string code = "class Price { public void Read(long value) { } " + removed + " } " +
            "class Tests { [Test] public void Check() => new Price().Read(1); [Test] public void Other() => new Price(); }";
        var after = code.Replace(removed, "");
        var source = new SourceImpact { Reach = new() };
        await Assert.That(source.Compare(code, after)).IsTrue();
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(Usings + after)], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var model = compilation.GetSemanticModel(compilation.SyntaxTrees[0]);
        source.Index(model);
        source.Reach.Merge("Fixture", Reachability.Index(model));
        await Assert.That(source.CanFollowTests).IsTrue();
        await Assert.That(Outcome(source)).IsEqualTo("runs");
        await Assert.That(Outcome(source, method: "Other")).IsEqualTo("unaffected");
    }

    [Test]
    public async Task Index_Survives_The_Cache()
    {
        const string code = "class Tests { [Test] public void Check() => App.Changed(); }";
        var source = Edit(code);
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(Usings + code + App)], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var part = Reachability.Index(compilation.GetSemanticModel(compilation.SyntaxTrees[0]));
        var directory = Directory.CreateTempSubdirectory("reach-");
        try
        {
            var file = Path.Combine(directory.FullName, "part.bin");
            await CacheFile.WriteAsync(file, part);
            source.Reach = new();
            source.Reach.Merge("Fixture", (await CacheFile.ReadAsync<Reachability.Part>(file))!);
            await Assert.That(Outcome(source)).IsEqualTo("runs");
        }
        finally
        {
            directory.Delete(true);
        }
    }
}
