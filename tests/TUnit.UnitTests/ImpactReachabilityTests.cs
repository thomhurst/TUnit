extern alias analysis;

using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using analysis::TUnit.ImpactAnalysis;
using ProjectInfo = analysis::TUnit.ImpactAnalysis.ProjectInfo;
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
            // As in TUnit, it takes the place of the test, to report it.
            public abstract class BaseTestAttribute(string file, int line) : Attribute { }
            public class TestAttribute([System.Runtime.CompilerServices.CallerFilePath] string file = "", [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
                : BaseTestAttribute(file, line) { }
            public class BeforeAttribute(HookType hookType) : Attribute { public HookType HookType => hookType; }
            public class BeforeEveryAttribute(HookType hookType) : Attribute { public HookType HookType => hookType; }
            public class MethodDataSourceAttribute(string name) : Attribute { public string Name => name; }
            public class ClassDataSourceAttribute<T> : Attribute { }
            public class ClassDataSourceAttribute(params Type[] types) : Attribute { public Type[] Types => types; }
        }
        namespace Microsoft.EntityFrameworkCore
        {
            public interface IEntityTypeConfiguration<T> { void Configure(T builder); }
            public class ModelBuilder { public ModelBuilder ApplyConfigurationsFromAssembly(Assembly assembly, Func<Type, bool>? predicate = null) => this; }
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
        namespace Microsoft.AspNetCore.Mvc { public abstract class ControllerBase { } public class ControllerAttribute : Attribute { } }
        namespace Microsoft.AspNetCore.Mvc.ApplicationParts { public interface IApplicationFeatureProvider { } }
        namespace Microsoft.AspNetCore.Mvc.ApplicationModels { public interface IApplicationModelConvention { } }
        namespace Matching
        {
            public static class Creation { public static void CreateHandler(this Type type) { } public static Func<Type, string> Selector() => null!; }
            public class TypeComparer : System.Collections.Generic.IComparer<Type> { public int Compare(Type? left, Type? right) => 0; }
            public class TextComparer : System.Collections.Generic.IComparer<string> { public int Compare(string? left, string? right) => 0; }
            public class Matcher
            {
                public static bool operator ==(Type type, Matcher matcher) => true;
                public static bool operator !=(Type type, Matcher matcher) => false;
                public static bool operator +(Matcher matcher, object value) => true;
                public static Matcher operator -(Matcher matcher, Type type) => matcher;
                public object this[Type type] => type;
                public override bool Equals(object? other) => false;
                public override int GetHashCode() => 0;
            }
        }
        namespace System.ComponentModel.Composition.Hosting { public class DirectoryCatalog { } public class AssemblyCatalog { public AssemblyCatalog(string path) { } } }
        namespace Microsoft.AspNetCore.Components { public interface IComponent { } }
        namespace MessagePack
        {
            public abstract class MessagePackFormatterFactory { public virtual object CreateFormatter(Type type) => null!; }
            // A base whose constructor calls a member that a derived type can override.
            public abstract class StartingFactory { protected StartingFactory() => Start(); protected virtual void Start() { } }
            public sealed class SourceGeneratedFormatterFactory
            {
                public static SourceGeneratedFormatterFactory Instance { get; } = new();
                public void Register<T>(MessagePackFormatterFactory factory) { }
                public void RegisterHarvested<T>(MessagePackFormatterFactory factory) { }
            }
            public static class MessagePackSerializer { public static byte[] Serialize<T>(T value) => []; }
        }
        namespace Aspire.Hosting { public interface IProjectMetadata { string ProjectPath { get; } } }
        namespace ThirdParty
        {
            public interface IHandler { void Handle(); }
            public interface ILogger<T> { }
            public static class Library
            {
                public static void AddLibrary(this Microsoft.Extensions.DependencyInjection.IServiceCollection services) { }
                public static void Use(object value) { }
                public static void Scan(Module module) { }
                public static void ScanAll<T>(T[] values) { }
                public static void ScanProvider(ICustomAttributeProvider provider) { }
                public static void Inspect(FormattableString text) { }
                public static void RunAll(Type type) { }
                public static void InvokeStatic(this MethodInfo method) { }
            }
            public sealed class Runner : System.Collections.IEnumerable
            {
                public Runner(MethodInfo method) { } public Runner() { } public MethodInfo? Method { get; set; }
                public void Add(MethodInfo method) { }
                public System.Collections.IEnumerator GetEnumerator() => throw null!;
            }
            public static class Scanner<T> { public static void Scan(T value) { } }
            public static class Registry
            {
                public static void Register<T>(Func<T> factory) { }
                public static void RegisterNamed(string name, Func<object> factory) { }
                public static void RegisterValue<T>(T value) { }
                public static void RegisterWhen<T>(object signal, Func<T> factory) { }
                public static void RegisterValues<T>(System.Collections.Generic.HashSet<T> values) { }
                public static void RegisterWith<T>(object factory) { }
                public static void RegisterAt<T>(object factory, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0) { }
                public static int Line([System.Runtime.CompilerServices.CallerLineNumber] int line = 0) => line;
                public static string File([System.Runtime.CompilerServices.CallerFilePath] string file = "") => file;
                public static decimal ResolveDecimal() => 0;
                public static T Resolve<T>() => default!;
            }
            public sealed class Grid { public int this[int index, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0] => line; }
            public static class Registry<T>
            {
                public static T Resolve() => default!;
            }
            public sealed class Registrations
            {
                public static Registrations Shared { get; } = new();
                public void Register<T>(Func<T> factory) { }
            }
            public class Matcher
            {
                public static bool operator ==(Type type, Matcher matcher) => true;
                public static bool operator !=(Type type, Matcher matcher) => false;
                public override bool Equals(object? other) => false;
                public override int GetHashCode() => 0;
            }
        }
        """;

    internal static readonly MetadataReference[] References = CreateReferences();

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

        // From a file: the analysis reads the code of constructors of a library from it.
        var path = Path.Combine(Path.GetTempPath(), $"TUnit.Impact.Framework.{Guid.NewGuid():N}.dll");
        File.WriteAllBytes(path, stream.ToArray());
        return [.. platform, MetadataReference.CreateFromFile(path)];
    }

    // Calls on a dynamic value go through this library.
    private static readonly MetadataReference Dynamic = MetadataReference.CreateFromFile(typeof(Microsoft.CSharp.RuntimeBinder.Binder).Assembly.Location);

    private static MetadataReference CreateLibrary(string name, string code, bool onlyReference = false, string? path = null, params MetadataReference[] references)
    {
        using var stream = new MemoryStream();
        var result = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(Usings + code)], [.. References, Dynamic, .. references],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)).Emit(stream, options: new(metadataOnly: onlyReference, includePrivateMembers: !onlyReference));
        if (!result.Success)
        {
            throw new InvalidOperationException(string.Join("\n", result.Diagnostics));
        }

        path ??= Path.Combine(Path.GetTempPath(), $"TUnit.Impact.{name}.{Guid.NewGuid():N}.dll");
        File.WriteAllBytes(path, stream.ToArray());
        return MetadataReference.CreateFromFile(path);
    }

    internal const string Usings = """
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

    private static SourceImpact Edit(string code, bool console = false, MetadataReference? outside = null, IReadOnlySet<string>? external = null,
        string body = "Other();", string before = "", string app = App)
    {
        var compilation = CSharpCompilation.Create("Fixture",
            [CSharpSyntaxTree.ParseText(Usings + code, path: "Fixture.cs"), CSharpSyntaxTree.ParseText(Usings + app, path: "App.cs")],
            outside == null ? References : [.. References, outside],
            new CSharpCompilationOptions(console ? OutputKind.ConsoleApplication : OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        var errors = compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        if (errors.Length > 0)
        {
            throw new InvalidOperationException(string.Join("\n", errors.Select(error => error.ToString())));
        }

        var source = new SourceImpact { Reach = new() };
        if (!source.Compare(Usings + Body(before), Usings + Body(body)))
        {
            throw new InvalidOperationException("The edit must be a body edit.");
        }

        string Body(string statements)
        {
            var start = app.IndexOf("{ }", app.IndexOf("void Changed", StringComparison.Ordinal), StringComparison.Ordinal);
            return app[..start] + "{ " + statements + " }" + app[(start + 3)..];
        }

        foreach (var model in compilation.SyntaxTrees.Select(tree => compilation.GetSemanticModel(tree)))
        {
            source.Index(model);
            source.Reach.Merge("Fixture", Reachability.Index(model, external: external));
        }

        return source;
    }

    private static string Outcome(SourceImpact source, string type = "Tests", string method = "Check")
    {
        var (hit, unknown) = source.Reach!.Follow(type, method, ["Fixture"], source.Changed, source.Touched);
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
    [Arguments("conversion of what a generic library method returns", """
        class Price { public static implicit operator Price(int[] values) { App.Changed(); return new Price(); } }
        class Tests { [Test] public void Check() { Price price = System.Array.Empty<int>(); } }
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
    [Arguments("inferred fixture on a property", """
        class Fixture { public Fixture() => App.Changed(); }
        class Tests { [ClassDataSource] public Fixture Data { get; set; } = null!; [Test] public void Check() { } }
        """)]
    [Arguments("inferred fixture on a parameter", "class Fixture { public Fixture() => App.Changed(); } class Tests { [Test] public void Check([ClassDataSource] Fixture fixture) { } }")]
    [Arguments("inferred fixture of a method", "class Fixture { public Fixture() => App.Changed(); } class Tests { [Test, ClassDataSource] public void Check(Fixture fixture) { } }")]
    [Arguments("inferred fixture of a class", "class Fixture { public Fixture() => App.Changed(); } [ClassDataSource] class Tests(Fixture fixture) { [Test] public void Check() { } }")]
    [Arguments("field of a serialized type", """
        class Payload { public Payload() => App.Changed(); }
        class Envelope { public Payload? Content; }
        class Tests { [Test] public void Check() => Library.Use(typeof(Envelope)); }
        """)]
    [Arguments("object passed to a library", """
        class Report { public int Total() { App.Changed(); return 1; } }
        class Tests { [Test] public void Check() => Library.Use(new Report()); }
        """)]
    [Arguments("tuple equality", """
        struct Price { public static bool operator ==(Price a, Price b) { App.Changed(); return true; } public static bool operator !=(Price a, Price b) => false;
            public override bool Equals(object? other) => false; public override int GetHashCode() => 0; }
        class Tests { [Test] public void Check() { if ((default(Price), 1) == (default(Price), 1)) return; } }
        """)]
    [Arguments("index from end", """
        struct Window { public int Length { get { App.Changed(); return 1; } } public int this[int index] => index; }
        class Tests { [Test] public void Check() { Window window = default; _ = window[^1]; } }
        """)]
    [Arguments("range", """
        struct Window { public int Length => 1; public Window Slice(int start, int length) { App.Changed(); return this; } }
        class Tests { [Test] public void Check() { Window window = default; _ = window[..1]; } }
        """)]
    [Arguments("list pattern", """
        struct Window { public int Length => 1; public int this[int index] { get { App.Changed(); return index; } } }
        class Tests { [Test] public void Check() { Window window = default; _ = window is [1]; } }
        """)]
    [Arguments("continuation of a default awaiter", """
        struct Awaiter : System.Runtime.CompilerServices.INotifyCompletion
        {
            public bool IsCompleted => false; public void GetResult() { }
            public void OnCompleted(Action continuation) { App.Changed(); continuation(); }
        }
        class Work { public Awaiter GetAwaiter() => default; }
        class Tests { [Test] public async Task Check() => await new Work(); }
        """)]
    [Arguments("continuation of an awaiter in an array", """
        struct Awaiter : System.Runtime.CompilerServices.INotifyCompletion
        {
            public bool IsCompleted => false; public void GetResult() { }
            public void OnCompleted(Action continuation) { App.Changed(); continuation(); }
        }
        class Work { static readonly Awaiter[] Pool = new Awaiter[1]; public Awaiter GetAwaiter() => Pool[0]; }
        class Tests { [Test] public async Task Check() => await new Work(); }
        """)]
    [Arguments("spread", """
        struct Window { public int Count { get { App.Changed(); return 1; } } public List<int>.Enumerator GetEnumerator() => new List<int>().GetEnumerator(); }
        class Tests { [Test] public void Check() { Window window = default; int[] values = [.. window]; } }
        """)]
    [Arguments("instance reflection", """
        class Service { public void Run() => App.Changed(); }
        class Tests { [Test] public void Check() { var service = new Service(); service.GetType().GetMethod("Run")!.Invoke(service, null); } }
        """)]
    [Arguments("member by name", """
        class Service { public void Run() => App.Changed(); }
        class Tests { [Test] public void Check() { var service = new Service(); service.GetType().GetMethod("Run")!.CreateDelegate(typeof(Action), null); } }
        """)]
    [Arguments("instance reflection on a struct", """
        struct Service { public void Run() => App.Changed(); }
        class Tests { [Test] public void Check() { Service service = default; service.GetType().GetMethod("Run"); } }
        """)]
    [Arguments("conditional reflection on a struct", """
        struct Service { public Service() { } public static void Run() => App.Changed(); }
        class Tests { [Test] public void Check() { Service? service = new Service(); service?.GetType().GetMethod("Run")!.Invoke(null, null); } }
        """)]
    [Arguments("run-time type passed on", """
        struct Service { public Service() => App.Changed(); }
        class Tests { [Test] public void Check() { Service service = default; Activator.CreateInstance(service.GetType()); } }
        """)]
    [Arguments("run-time type of a base class", """
        class Base { }
        class Service : Base { public void Run() => App.Changed(); }
        class Tests { [Test] public void Check() { Base value = new Service(); Library.Use(value.GetType()); } }
        """)]
    [Arguments("event initializer", """
        class Service { public event Action Ready = Build(); static Action Build() { App.Changed(); return () => { }; } public void Raise() => Ready(); }
        class Tests { [Test] public async Task Check() { await Task.Yield(); new Service(); } }
        """)]
    [Arguments("static event initializer", """
        static class Service { public static event Action Ready = Build(); static Action Build() { App.Changed(); return () => { }; } public static void Go() { } public static void Raise() => Ready(); }
        class Tests { [Test] public void Check() => Service.Go(); }
        """)]
    [Arguments("type created after the member lookup", """
        class Service { public void Run() => App.Changed(); }
        class Tests { [Test] public void Check() { Find(Make()); } static object Make() => Build(); static Service Build() => new(); static void Find(object value) => value.GetType().GetMethods(); }
        """)]
    [Arguments("nested type of a known type", "class Tests { class Inner { void Run() => App.Changed(); } [Test] public void Check() => typeof(Tests).GetNestedType(Environment.NewLine); }")]
    [Arguments("enumerator of a spread", """
        struct Items { public bool MoveNext() { App.Changed(); return false; } public int Current => 1; }
        struct Window { public Items GetEnumerator() => default; }
        class Tests { [Test] public void Check() { Window window = default; int[] values = [.. window]; } }
        """)]
    [Arguments("element conversion of a spread", """
        class Price { public static implicit operator int(Price price) { App.Changed(); return 1; } }
        class Tests { [Test] public void Check() => Copy([]); static void Copy(Price[] prices) { int[] values = [.. prices]; } }
        """)]
    [Arguments("continuation of a critical awaiter", """
        struct Awaiter : System.Runtime.CompilerServices.ICriticalNotifyCompletion
        {
            public bool IsCompleted => false; public void GetResult() { } public void OnCompleted(Action continuation) { }
            public void UnsafeOnCompleted(Action continuation) { App.Changed(); continuation(); }
        }
        struct Work { public Awaiter GetAwaiter() => default; }
        class Tests { [Test] public async Task Check() => await default(Work); }
        """)]
    [Arguments("members of a known type", "class Service { void Run() => App.Changed(); } class Tests { [Test] public void Check() => typeof(Service).GetMethods(); }")]
    [Arguments("collection initializer", """
        class Basket : List<int> { public void Add(string item) => App.Changed(); }
        class Tests { [Test] public void Check() => Library.Use(new Basket { "x" }); }
        """)]
    [Arguments("static constructor of a struct before an instance method", """
        struct Service { static Service() => App.Changed(); public void Run() { } }
        class Tests { [Test] public void Check() => default(Service).Run(); }
        """)]
    [Arguments("run-time type in a formattable string", """
        class Service { public void Run() => App.Changed(); }
        class Tests { [Test] public void Check() { var service = new Service(); Library.Inspect($"{service.GetType()}"); } }
        """)]
    [Arguments("builder of a task-like return type", """
        [System.Runtime.CompilerServices.AsyncMethodBuilder(typeof(WorkBuilder))]
        struct Work { public WorkAwaiter GetAwaiter() => default; }
        struct WorkAwaiter : System.Runtime.CompilerServices.INotifyCompletion { public bool IsCompleted => true; public void GetResult() { } public void OnCompleted(Action continuation) { } }
        struct WorkBuilder
        {
            public static WorkBuilder Create() { App.Changed(); return default; }
            public Work Task => default;
            public void Start<TMachine>(ref TMachine machine) where TMachine : System.Runtime.CompilerServices.IAsyncStateMachine => machine.MoveNext();
            public void SetStateMachine(System.Runtime.CompilerServices.IAsyncStateMachine machine) { }
            public void SetResult() { }
            public void SetException(Exception exception) { }
            public void AwaitOnCompleted<TAwaiter, TMachine>(ref TAwaiter awaiter, ref TMachine machine)
                where TAwaiter : System.Runtime.CompilerServices.INotifyCompletion where TMachine : System.Runtime.CompilerServices.IAsyncStateMachine { }
            public void AwaitUnsafeOnCompleted<TAwaiter, TMachine>(ref TAwaiter awaiter, ref TMachine machine)
                where TAwaiter : System.Runtime.CompilerServices.ICriticalNotifyCompletion where TMachine : System.Runtime.CompilerServices.IAsyncStateMachine { }
        }
        class Service { public static async Work Run() { await Task.Yield(); } }
        class Tests { [Test] public async Task Check() => await Service.Run(); }
        """)]
    [Arguments("builder of a task-like lambda", """
        [System.Runtime.CompilerServices.AsyncMethodBuilder(typeof(WorkBuilder))]
        struct Work { public WorkAwaiter GetAwaiter() => default; }
        struct WorkAwaiter : System.Runtime.CompilerServices.INotifyCompletion { public bool IsCompleted => true; public void GetResult() { } public void OnCompleted(Action continuation) { } }
        struct WorkBuilder
        {
            public static WorkBuilder Create() { App.Changed(); return default; }
            public Work Task => default;
            public void Start<TMachine>(ref TMachine machine) where TMachine : System.Runtime.CompilerServices.IAsyncStateMachine => machine.MoveNext();
            public void SetStateMachine(System.Runtime.CompilerServices.IAsyncStateMachine machine) { }
            public void SetResult() { }
            public void SetException(Exception exception) { }
            public void AwaitOnCompleted<TAwaiter, TMachine>(ref TAwaiter awaiter, ref TMachine machine)
                where TAwaiter : System.Runtime.CompilerServices.INotifyCompletion where TMachine : System.Runtime.CompilerServices.IAsyncStateMachine { }
            public void AwaitUnsafeOnCompleted<TAwaiter, TMachine>(ref TAwaiter awaiter, ref TMachine machine)
                where TAwaiter : System.Runtime.CompilerServices.ICriticalNotifyCompletion where TMachine : System.Runtime.CompilerServices.IAsyncStateMachine { }
        }
        delegate Work Job();
        class Tests { [Test] public async Task Check() { Job run = async () => await Task.Yield(); await run(); } }
        """)]
    [Arguments("data source on a primary constructor parameter", """
        class Tests([MethodDataSource(nameof(Tests.Rows))] int value) { public static int[] Rows() { App.Changed(); return [1]; } [Test] public async Task Check() => await Task.Yield(); }
        """)]
    [Arguments("data source on a primary constructor parameter with a base call", """
        class Base(int value) { }
        class Tests([MethodDataSource(nameof(Tests.Rows))] int value) : Base(value) { public static int[] Rows() { App.Changed(); return [1]; } [Test] public async Task Check() => await Task.Yield(); }
        """)]
    [Arguments("generic method group", """
        static class Worker { public static void Run<T>() => App.Changed(); }
        class Tests { [Test] public void Check() { Action run = Worker.Run<int>; run(); } }
        """)]
    [Arguments("run-time type passed to a library operator", """
        class Service { public void Run() => App.Changed(); }
        class Tests { [Test] public void Check() { var service = new Service(); Library.Use(service.GetType() == new Matcher()); } }
        """)]
    [Arguments("run-time type passed to a source operator", """
        class Service { public void Run() => App.Changed(); }
        class Probe { public static bool operator ==(Type type, Probe probe) => true; public static bool operator !=(Type type, Probe probe) => false; public override bool Equals(object? other) => false; public override int GetHashCode() => 0; }
        class Tests { [Test] public void Check() { var service = new Service(); Library.Use(service.GetType() == new Probe()); } }
        """)]
    [Arguments("test of a class that a library receives", """
        class Hooks { [Before(HookType.TestSession)] public static void Log() => Library.Use(typeof(Tests)); }
        class Tests { [Test] public void Check() { } [Test] public void Another() => App.Changed(); }
        """)]
    [Arguments("registration of a value that a conversion of the repository makes", """
        class Options { public static implicit operator Options(int value) { App.Changed(); return new Options(); } }
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Run() => Registry.RegisterValue<Options>(42); }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("registration of a collection of the repository", """
        class Options : System.Collections.Generic.List<int> { public Options() => App.Changed(); }
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Run() => Registry.RegisterValue<Options>([]); }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("registration of a value that a framework call creates from a type", """
        class Marker { public Marker() => App.Changed(); }
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Run() => Registry.RegisterValue<object>(System.Activator.CreateInstance(typeof(Marker))); }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("registration of a value in an array that a framework call formats", """
        struct Widget { public override string ToString() { App.Changed(); return ""; } }
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Run() => Registry.RegisterWhen<Widget>(string.Format("{0}", new object[] { default(Widget) }), () => new Widget()); }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("registration of a value that a framework call formats", """
        struct Widget { public override string ToString() { App.Changed(); return ""; } }
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Run() => Registry.RegisterWhen<Widget>(string.Format("{0}", default(Widget)), () => new Widget()); }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("registration of a set that hashes values of the repository", """
        struct Widget { public override int GetHashCode() { App.Changed(); return 0; } }
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Run() => Registry.RegisterValues<Widget>([default(Widget)]); }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("registration with a method of the repository in a System namespace", """
        namespace System.Example { static class Options { public static string Describe(string name) { App.Changed(); return name; } } }
        class Widget { }
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Run() => Registry.RegisterWhen<Widget>(System.Example.Options.Describe("x"), () => new Widget()); }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("test that runs another test of its class by name", """
        class Tests { [Test] public void Check() => GetType().GetMethod("Another")!.Invoke(this, null); [Test] public void Another() => App.Changed(); }
        """)]
    [Arguments("test that runs a static test of its class by name", """
        class Tests { [Test] public void Check() => GetType().GetMethod("Another")!.Invoke(null, null); [Test] public static void Another() => App.Changed(); }
        """)]
    [Arguments("attribute of another test that a member lookup reads", """
        class AuditAttribute : System.Attribute { public AuditAttribute() => App.Changed(); }
        class Tests { [Test] public void Check() => Library.Use(GetType().GetMethod("Another")!.GetCustomAttributes(true)); [Test, Audit] public void Another() { } }
        """)]
    [Arguments("type given to an attribute of another test that a member lookup reads", """
        class Helper { public Helper() => App.Changed(); }
        class AuditAttribute : System.Attribute { public AuditAttribute(System.Type type) => System.Activator.CreateInstance(type); }
        class Tests { [Test] public void Check() => Library.Use(GetType().GetMethod("Another")!.GetCustomAttributes(true)); [Test, Audit(typeof(Helper))] public void Another() { } }
        """)]
    [Arguments("test that runs a static test of its class with a method invoker", """
        class Tests { [Test] public void Check() => System.Reflection.MethodInvoker.Create(GetType().GetMethod("Another")!).Invoke(null); [Test] public static void Another() => App.Changed(); }
        """)]
    [Arguments("test that runs a static test of its class with an expression tree", """
        class Tests
        {
            [Test] public void Check() => System.Linq.Expressions.Expression.Lambda<System.Action>(System.Linq.Expressions.Expression.Call(GetType().GetMethod("Another")!)).Compile()();
            [Test] public static void Another() => App.Changed();
        }
        """)]
    [Arguments("test that gives the runner of a library a test of its class", """
        class Tests { [Test] public void Check() => Library.Use(new Runner(GetType().GetMethod("Another")!)); [Test] public static void Another() => App.Changed(); }
        """)]
    [Arguments("test that runs a test of its class with an extension method of a library", """
        class Tests { [Test] public void Check() => GetType().GetMethod("Another")!.InvokeStatic(); [Test] public static void Another() => App.Changed(); }
        """)]
    [Arguments("test that gives a library an invoker of a test of its class", """
        class Tests { [Test] public void Check() => Library.Use(System.Reflection.MethodInvoker.Create(GetType().GetMethod("Another")!)); [Test] public static void Another() => App.Changed(); }
        """)]
    [Arguments("test that gives a library a test of its class as an object", """
        class Tests { [Test] public void Check() => Library.Use((object)GetType().GetMethod("Another")!); [Test] public static void Another() => App.Changed(); }
        """)]
    [Arguments("test that keeps a test of its class in an object variable", """
        class Tests { [Test] public void Check() { object found = GetType().GetMethod("Another")!; Library.Use(found); } [Test] public static void Another() => App.Changed(); }
        """)]
    [Arguments("test that sets a property of a library to a test of its class", """
        class Tests { [Test] public void Check() => Library.Use(new Runner { Method = GetType().GetMethod("Another")! }); [Test] public static void Another() => App.Changed(); }
        """)]
    [Arguments("test that runs a test of its class with a conditional extension call of a library", """
        class Tests { [Test] public void Check() => GetType().GetMethod("Another")?.InvokeStatic(); [Test] public static void Another() => App.Changed(); }
        """)]
    [Arguments("test that adds a test of its class to a collection of a library", """
        class Tests { [Test] public void Check() => Library.Use(new Runner { GetType().GetMethod("Another")! }); [Test] public static void Another() => App.Changed(); }
        """)]
    [Arguments("test that returns a test of its class to a library callback", """
        class Tests { [Test] public void Check() => Library.Use(new System.Func<object>(() => GetType().GetMethod("Another")!)); [Test] public static void Another() => App.Changed(); }
        """)]
    [Arguments("test that hands a library the tests of its class as objects of a loop", """
        class Tests { [Test] public void Check() { foreach (object method in GetType().GetMethods()) Library.Use(method); } [Test] public static void Another() => App.Changed(); }
        """)]
    [Arguments("test that gives a library a formattable text that holds a test of its class", """
        class Tests { [Test] public void Check() => Library.Inspect($"{(object)GetType().GetMethod("Another")!}"); [Test] public static void Another() => App.Changed(); }
        """)]
    [Arguments("test that binds a test of its class to an object in a pattern", """
        class Tests { [Test] public void Check() { if (GetType().GetMethod("Another") is object found) Library.Use(found); } [Test] public static void Another() => App.Changed(); }
        """)]
    [Arguments("test that binds a test of its class to an object in a list pattern", """
        class Tests { [Test] public void Check() { if (GetType().GetMethods() is [object found, ..]) Library.Use(found); } [Test] public static void Another() => App.Changed(); }
        """)]
    [Arguments("test that calls a test of its class through a function pointer", """
        unsafe class Tests { [Test] public void Check() => ((delegate*<void>)GetType().GetMethod("Another")!.MethodHandle.GetFunctionPointer())(); [Test] public static void Another() => App.Changed(); }
        """)]
    [Arguments("test that gives a library the handle of a test of its class", """
        class Tests { [Test] public void Check() => Library.Use(GetType().GetMethod("Another")!.MethodHandle); [Test] public static void Another() => App.Changed(); }
        """)]
    [Arguments("test that gives a library the type of its class", """
        class Tests { [Test] public void Check() => Library.RunAll(GetType()); [Test] public static void Another() => App.Changed(); }
        """)]
    [Arguments("test that runs a test of its class that it finds by reflection", """
        class Tests { [Test] public void Check() => GetType().GetMethods()[1].Invoke(this, null); [Test] public void Another() => App.Changed(); }
        """)]
    [Arguments("factory that a module initializer registers for a type the test asks for", """
        interface IClock { int Hour(); }
        static class ClockFactory { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.Register<IClock>(Create); static IClock Create() { App.Changed(); return null!; } }
        class Tests { [Test] public void Check() => Registry.Resolve<IClock>(); }
        """)]
    [Arguments("factory registered for a type that the test uses before the initializer is followed", """
        interface IClock { int Hour(); }
        static class ClockFactory { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.Register<IClock>(Create); static IClock Create() { App.Changed(); return null!; } }
        class Tests { [Test] public void Check() { IClock? clock = null; Library.Use(clock!); } }
        """)]
    [Arguments("module initializer that runs the factory itself", """
        interface IClock { int Hour(); }
        static class ClockFactory { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.RegisterValue<IClock>(Create()); static IClock Create() { App.Changed(); return null!; } }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("module initializer that registers a type of the library", """
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.Register<string>(Create); static string Create() { App.Changed(); return ""; } }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("module initializer that creates a type with a framework call", """
        class Widget { public Widget() => App.Changed(); }
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Run() => System.Activator.CreateInstance<Widget>(); }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("module initializer that runs a lambda with a framework call", """
        class Marker { }
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Run() => System.Array.ForEach(new Marker[1], _ => App.Changed()); }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("method group of an object that the module initializer creates", """
        interface IClock { int Hour(); }
        class Factory { public Factory() => App.Changed(); public IClock Create() => null!; }
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Run() => Registry.Register<IClock>(new Factory().Create); }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("registration on a receiver that the module initializer computes", """
        interface IClock { int Hour(); }
        static class Startup
        {
            [System.Runtime.CompilerServices.ModuleInitializer] internal static void Run() => Make().Register<IClock>(() => null!);
            static Registrations Make() { App.Changed(); return Registrations.Shared; }
        }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("registration with an array size that the module initializer computes", """
        class Marker { }
        static class Startup
        {
            [System.Runtime.CompilerServices.ModuleInitializer] internal static void Run() => Registry.RegisterWhen<Marker>(new Marker[Count()], () => new Marker());
            static int Count() { App.Changed(); return 1; }
        }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("factory that a static field holds, registered for a type the test asks for", """
        class Widget { }
        sealed class Factory : IHandler { public static readonly Factory Instance = new Factory(); Factory() { } public void Handle() => App.Changed(); }
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.RegisterWith<Widget>(Factory.Instance); }
        class Tests { [Test] public void Check() => Registry.Resolve<Widget>(); }
        """)]
    [Arguments("MessagePack 4 registration of a type the test serializes", """
        namespace Lib { public sealed class Summary { } public sealed class SummaryFormatter : IHandler { public void Handle() => App.Changed(); } }
        namespace MessagePack.Generated
        {
            internal sealed class GeneratedMessagePackFormatterFactory : MessagePack.MessagePackFormatterFactory
            {
                public static readonly GeneratedMessagePackFormatterFactory Instance = new GeneratedMessagePackFormatterFactory();
                GeneratedMessagePackFormatterFactory() { }
                public override object CreateFormatter(System.Type type) => type == typeof(global::Lib.Summary) ? new global::Lib.SummaryFormatter() : null!;
            }
            internal static class GeneratedMessagePackRegistration
            {
                [System.Runtime.CompilerServices.ModuleInitializer]
                internal static void Register()
                {
                    MessagePack.SourceGeneratedFormatterFactory.Instance.Register<global::Lib.Summary>(GeneratedMessagePackFormatterFactory.Instance);
                }
            }
        }
        class Tests { [Test] public void Check() => MessagePack.MessagePackSerializer.Serialize(new Lib.Summary()); }
        """)]
    [Arguments("static field whose initializer runs code", """
        class Widget { }
        sealed class Factory { public static readonly Factory Instance = Make(); static Factory Make() { App.Changed(); return new Factory(); } }
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.RegisterWith<Widget>(Factory.Instance); }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("static field of a type with a static constructor", """
        class Widget { }
        sealed class Factory { public static readonly Factory Instance = new Factory(); static Factory() => App.Changed(); }
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.RegisterWith<Widget>(Factory.Instance); }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("static field of a type with another initializer that runs code", """
        class Widget { }
        sealed class Factory { public static readonly Factory Instance = new Factory(); static readonly int Count = Compute(); static int Compute() { App.Changed(); return Count; } }
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.RegisterWith<Widget>(Factory.Instance); }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("static field created by a constructor with code", """
        class Widget { }
        sealed class Factory { public static readonly Factory Instance = new Factory(); Factory() => App.Changed(); }
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.RegisterWith<Widget>(Factory.Instance); }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("static field created by a constructor whose base runs code", """
        class Widget { }
        class Base { public Base() => App.Changed(); }
        sealed class Factory : Base { public static readonly Factory Instance = new Factory(); }
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.RegisterWith<Widget>(Factory.Instance); }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("static field created by a library constructor that calls an override", """
        class Widget { }
        sealed class Factory : MessagePack.StartingFactory { public static readonly Factory Instance = new Factory(); protected override void Start() => App.Changed(); }
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.RegisterWith<Widget>(Factory.Instance); }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("static field of a type whose other initializer converts a constant with code", """
        class Widget { }
        sealed class Options { public static implicit operator Options(int value) { App.Changed(); return new Options(); } }
        sealed class Factory { public static readonly Factory Instance = new Factory(); static readonly Options Default = 1; }
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.RegisterWith<Widget>(Factory.Instance); }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("static field created by a constructor that runs another one with code", """
        class Widget { }
        sealed class Factory { public Factory(int unused = 0) : this() { } private Factory() => App.Changed(); }
        static class Holder { public static readonly Factory Instance = new Factory(); }
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.RegisterWith<Widget>(Holder.Instance); }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("static field created by a base constructor that base() binds to with an optional argument", """
        class Widget { }
        class Base { private Base() { } public Base(int value = 0) => App.Changed(); }
        sealed class Factory : Base { public static readonly Factory Instance = new Factory(); public Factory() : base() { } }
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.RegisterWith<Widget>(Factory.Instance); }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("static field created by an implicit constructor whose base takes an optional argument", """
        class Widget { }
        class Base { private Base() { } public Base(int value = 0) => App.Changed(); }
        sealed class Factory : Base { public static readonly Factory Instance = new Factory(); }
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.RegisterWith<Widget>(Factory.Instance); }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("factory whose own constructor takes an omitted params collection of the repository", """
        class Widget { }
        class Options : System.Collections.Generic.List<int> { }
        sealed class Factory : IHandler { public static readonly Factory Instance = new Factory(); public Factory(params Options options) { } public void Handle() => App.Changed(); }
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.RegisterWith<Widget>(Factory.Instance); }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("factory whose base constructor takes an omitted params collection of the repository", """
        class Widget { }
        class Options : System.Collections.Generic.List<int> { }
        class Base { public Base(params Options options) { } }
        // Creating the factory creates Options first, which is code of the repository, so the registration runs at once.
        sealed class Factory : Base, IHandler { public static readonly Factory Instance = new Factory(); public Factory() : base() { } public void Handle() => App.Changed(); }
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.RegisterWith<Widget>(Factory.Instance); }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("static field of an object with an initializer that runs code", """
        class Widget { }
        sealed class Factory { public static readonly Factory Instance = new Factory(); public readonly int Count = Compute(); static int Compute() { App.Changed(); return 1; } }
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.RegisterWith<Widget>(Factory.Instance); }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("library type closed over a type the test asks for", """
        class Widget { public int Size() { App.Changed(); return 1; } }
        static class Startup
        {
            [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.Register<ILogger<Widget>>(() => Create<Widget>());
            static ILogger<T> Create<T>() => null!;
        }
        class Tests { [Test] public void Check() => Registry.Resolve<ILogger<Widget>>(); }
        """)]
    [Arguments("registration with a framework call that runs a lambda now", """
        class Marker { }
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Run() => Registry.RegisterWhen<Marker>(System.Threading.Tasks.Task.Run(() => App.Changed()), () => new Marker()); }
        class Tests { [Test] public void Check() { } }
        """)]
    public async Task Keeps_Tests_That_Can_Run_The_Change(string scenario, string code)
    {
        await Assert.That(Outcome(Edit(code))).IsEqualTo("runs").Because(scenario);
    }

    [Test]
    [Arguments("dynamic", "class Tests { [Test] public void Check() { dynamic value = 1; value.Run(); } }")]
    [Arguments("type search", "class Tests { [Test] public void Check() => Library.Use(typeof(Tests).Assembly.GetTypes()); }")]
    [Arguments("modules passed to a generic method", "class Tests { [Test] public void Check() => Library.ScanAll(typeof(Tests).Assembly.GetModules()); }")]
    [Arguments("assembly passed as an object", "class Tests { [Test] public void Check() => Library.Use(typeof(Tests).Assembly); }")]
    [Arguments("assembly passed as an interface", "class Tests { [Test] public void Check() => Library.ScanProvider(typeof(Tests).Assembly); }")]
    [Arguments("modules forwarded by a generic method", """
        class Tests { [Test] public void Check() => Forward(typeof(Tests).Assembly.GetModules()); static void Forward<T>(T[] values) => Library.ScanAll(values); }
        """)]
    [Arguments("assembly passed to a generic library type", "class Tests { [Test] public void Check() => Scanner<System.Reflection.Assembly>.Scan(typeof(Tests).Assembly); }")]
    [Arguments("module passed to a library", "class Tests { [Test] public void Check() => Library.Scan(typeof(Tests).Module); }")]
    [Arguments("type by name", "class Tests { [Test] public void Check() => Library.Use(Type.GetType(\"Missing\")!); }")]
    [Arguments("type by computed name", "class Tests { [Test] public void Check() => Library.Use(Type.GetType(Environment.NewLine)!); }")]
    [Arguments("nested type by name", "class Tests { class Inner { } [Test] public void Check() => new Tests().GetType().GetNestedType(Environment.NewLine); }")]
    [Arguments("other process", "class Tests { [Test] public void Check() => System.Diagnostics.Process.Start(\"app\"); }")]
    [Arguments("controllers that code of its own finds", """
        class Finder : Microsoft.AspNetCore.Mvc.ApplicationParts.IApplicationFeatureProvider { }
        class Tests { [Test] public void Check() => Register(null!); static void Register(IServiceCollection services) { Library.Use(new Finder()); services.AddControllers(); } }
        """)]
    [Arguments("controllers that a convention adds", """
        class Convention : Microsoft.AspNetCore.Mvc.ApplicationModels.IApplicationModelConvention { }
        class Tests { [Test] public void Check() => Register(null!); static void Register(IServiceCollection services) { Library.Use(new Convention()); services.AddControllers(); } }
        """)]
    [Arguments("found types in a holder that expands", """
        class Node<T> { public Node<List<T>>? Next; public T Value = default!; }
        class Tests { [Test] public void Check() { foreach (var type in typeof(Tests).Assembly.GetTypes()) Library.Use(new Node<Type> { Value = type }); } }
        """)]
    [Arguments("found types in a type nested in a generic one", """
        class Outer<T> { public class Inner { public T Value = default!; } }
        class Tests { [Test] public void Check() { foreach (var type in typeof(Tests).Assembly.GetTypes()) Library.Use(new Outer<Type>.Inner { Value = type }); } }
        """)]
    [Arguments("found types handed to an operator of a library", "class Tests { [Test] public void Check() => _ = typeof(Tests).Assembly.GetTypes().Any(type => type == new Matching.Matcher()); }")]
    [Arguments("found types hidden by an operator of a library", "class Tests { [Test] public void Check() => _ = typeof(Tests).Assembly.GetTypes().Any(type => new Matching.Matcher() + type); }")]
    [Arguments("found types handed to a compound operator of a library", "class Tests { [Test] public void Check() { var matcher = new Matching.Matcher(); foreach (var type in typeof(Tests).Assembly.GetTypes()) matcher -= type; } }")]
    [Arguments("found types handed to an indexer of a library", "class Tests { [Test] public void Check() { var matcher = new Matching.Matcher(); foreach (var type in typeof(Tests).Assembly.GetTypes()) _ = matcher[type]; } }")]
    [Arguments("found types handed to a conditional indexer of a library", "class Tests { [Test] public void Check() { Matching.Matcher? matcher = new(); foreach (var type in typeof(Tests).Assembly.GetTypes()) _ = matcher?[type]; } }")]
    [Arguments("found types handed to an extension method of a library", "using Matching; class Tests { [Test] public void Check() { foreach (var type in typeof(Tests).Assembly.GetTypes()) type.CreateHandler(); } }")]
    [Arguments("found types handed to a conditional extension method of a library", "using Matching; class Tests { [Test] public void Check() { foreach (var type in typeof(Tests).Assembly.GetTypes()) type?.CreateHandler(); } }")]
    [Arguments("parts of a folder", "class Tests { [Test] public void Check() => Library.Use(new System.ComponentModel.Composition.Hosting.DirectoryCatalog()); }")]
    [Arguments("parts of an assembly file", "class Tests { [Test] public void Check() => Library.Use(new System.ComponentModel.Composition.Hosting.AssemblyCatalog(\"App.dll\")); }")]
    [Arguments("found types read as objects from an array", "class Tests { [Test] public void Check() => Library.Use(typeof(Tests).Assembly.GetTypes().GetValue(0)!); }")]
    [Arguments("found types read as objects by a method group", "class Tests { [Test] public void Check() { Func<int, object?> get = typeof(Tests).Assembly.GetTypes().GetValue; Library.Use(get(0)!); } }")]
    [Arguments("found types enumerated as objects", "class Tests { [Test] public void Check() { var found = typeof(Tests).Assembly.GetTypes().GetEnumerator(); while (found.MoveNext()) Library.Use(found.Current!); } }")]
    [Arguments("found types behind an object property", "class Tests { [Test] public void Check() => Library.Use(typeof(Tests).Assembly.GetTypes().SyncRoot); }")]
    [Arguments("found types cast by a query", "class Tests { [Test] public void Check() { foreach (var type in typeof(Tests).Assembly.GetTypes().Cast<object>()) Library.Use(type); } }")]
    [Arguments("found types copied to objects", "class Tests { [Test] public void Check() { var copy = new object[1]; typeof(Tests).Assembly.GetTypes().CopyTo(copy, 0); Library.Use(copy[0]); } }")]
    [Arguments("found types sorted by a comparer of a library", "class Tests { [Test] public void Check() { var types = typeof(Tests).Assembly.GetTypes(); Array.Sort(types, new Matching.TypeComparer()); } }")]
    [Arguments("found types sorted by a comparer of a library behind an interface", "class Tests { [Test] public void Check() { IComparer<Type> comparer = new Matching.TypeComparer(); _ = typeof(Tests).Assembly.GetTypes().Order(comparer).Count(); } }")]
    [Arguments("found types sorted by a comparer that derives from one of a library", "class Mine : Matching.TypeComparer { } class Tests { [Test] public void Check() => _ = typeof(Tests).Assembly.GetTypes().Order(new Mine()).Count(); }")]
    [Arguments("found types selected by a delegate of a library", "class Tests { [Test] public void Check() { var select = Matching.Creation.Selector(); _ = typeof(Tests).Assembly.GetTypes().Select(select).Count(); } }")]
    [Arguments("found types hidden by an operator of the code", """
        class Mine { public static bool operator +(Mine mine, object value) { Library.Use(value); return true; } }
        class Tests { [Test] public void Check() => _ = typeof(Tests).Assembly.GetTypes().Any(type => new Mine() + type); }
        """)]
    [Arguments("found types that a library creates", "class Tests { [Test] public void Check() { foreach (var type in typeof(Tests).Assembly.GetTypes()) Activator.CreateInstance(type); } }")]
    [Arguments("found types created by a method group", "class Tests { [Test] public void Check() => _ = typeof(Tests).Assembly.GetTypes().Select(Activator.CreateInstance).ToList(); }")]
    [Arguments("found types handed on by a helper", """
        class Tests { [Test] public void Check() => Each(typeof(Tests).Assembly.GetTypes()); static void Each(Type[] types) { foreach (var type in types) Library.RunAll(type); } }
        """)]
    [Arguments("found types hidden by a type parameter", """
        class Tests { [Test] public void Check() => Each(typeof(Tests).Assembly.GetTypes()); static void Each<T>(T[] values) { foreach (var value in values) Library.Use(value!); } }
        """)]
    [Arguments("found types hidden in an object", "class Tests { [Test] public void Check() { foreach (object type in typeof(Tests).Assembly.GetTypes()) Library.Use(type); } }")]
    [Arguments("modules hidden by a loop", "class Tests { [Test] public void Check() { foreach (object module in typeof(Tests).Assembly.GetModules()) Library.Use(module); } }")]
    [Arguments("found types two holders deep", """
        class Inner { public Type Type = null!; } class Outer { public Inner Inner = null!; }
        class Tests { [Test] public void Check() { foreach (var type in typeof(Tests).Assembly.GetTypes()) Library.Use(new Outer { Inner = new Inner { Type = type } }); } }
        """)]
    [Arguments("found types in holders that refer to each other", """
        class Child { public Parent Parent = null!; } class Parent { public Child Child = null!; public Type Type = null!; }
        class Tests { [Test] public void Check() { foreach (var type in typeof(Tests).Assembly.GetTypes()) { var parent = new Parent { Type = type }; Library.Use(parent); Library.Use(new Child { Parent = parent }); } } }
        """)]
    [Arguments("found types in a base class", """
        class Root { public Type Type = null!; } class Rule : Root { }
        class Tests { [Test] public void Check() { foreach (var type in typeof(Tests).Assembly.GetTypes()) Library.Use(new Rule { Type = type }); } }
        """)]
    [Arguments("found types in a primary constructor", """
        class Rule(Type type) { public object Create() => type.Name; }
        class Tests { [Test] public void Check() { foreach (var type in typeof(Tests).Assembly.GetTypes()) Library.Use(new Rule(type)); } }
        """)]
    [Arguments("types of referenced assemblies", """
        class Tests { [Test] public void Check() => Library.Use(typeof(Tests).Assembly.GetReferencedAssemblies().Select(System.Reflection.Assembly.Load).SelectMany(assembly => assembly.GetTypes()).Count()); }
        """)]
    [Arguments("found types hidden by a pattern", "class Tests { [Test] public void Check() { if (typeof(Tests).Assembly.GetTypes()[0] is object found) Library.Use(found); } }")]
    [Arguments("found types in an anonymous object", """
        class Tests { [Test] public void Check() { foreach (var pair in typeof(Tests).Assembly.GetTypes().Select(type => new { type })) Library.Use(pair); } }
        """)]
    [Arguments("found static property read", "class Tests { [Test] public void Check() => _ = typeof(Tests).Assembly.GetTypes().Select(type => type.GetProperty(\"Value\")?.GetValue(null)).ToList(); }")]
    [Arguments("found method invoked", "class Tests { [Test] public void Check() => _ = typeof(Tests).Assembly.GetTypes().Select(type => type.GetMethod(\"Run\")?.Invoke(null, null)).ToList(); }")]
    [Arguments("found method body", "class Tests { [Test] public void Check() => _ = typeof(Tests).Assembly.GetTypes().SelectMany(type => type.GetMethods()).Select(method => method.GetMethodBody()).ToList(); }")]
    [Arguments("dynamic argument of a library", "class Tests { [Test] public void Check() { object value = 1; Library.Use((dynamic)value); } }")]
    [Arguments("dynamic argument of a generic method", "class Tests { [Test] public void Check() { object value = 1; Handle((dynamic)value); } static void Handle<T>(T value) { } }")]
    [Arguments("dynamic result that goes on", "class Tests { [Test] public void Check() { object value = 1; Library.Use(Handle((dynamic)value)); } static object Handle(int value) => value; }")]
    [Arguments("dynamic receiver with a dynamic argument", "class Tests { [Test] public void Check() { dynamic value = 1; value.Run(value); } }")]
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

    // The library decides: its metadata names every member that can search an assembly (#8320).
    [Test]
    [Arguments("registers its own types", "public static void AddMine(this IServiceCollection services) { services.AddOptions(); Library.Use(typeof(Mine).Assembly.GetName()); }", "unaffected")]
    [Arguments("lists types", "public static void AddMine(this IServiceCollection services) => System.Reflection.Assembly.GetEntryAssembly()!.GetTypes();", "unknown")]
    [Arguments("reads the types of an assembly", "public static void AddMine(this IServiceCollection services) => _ = System.Reflection.Assembly.GetEntryAssembly()!.DefinedTypes;", "unknown")]
    [Arguments("looks a type up by name", "public static void AddMine(this IServiceCollection services) => Type.GetType(Environment.NewLine);", "unknown")]
    [Arguments("creates a type by name", "public static void AddMine(this IServiceCollection services) => Activator.CreateInstance(\"App\", \"Handler\");", "unknown")]
    [Arguments("hands an assembly to a library", "public static void AddMine(this IServiceCollection services) => new ModelBuilder().ApplyConfigurationsFromAssembly(System.Reflection.Assembly.GetEntryAssembly()!);", "unknown")]
    [Arguments("hands a module to a library", "public static void AddMine(this IServiceCollection services) => Library.Scan(System.Reflection.Assembly.GetEntryAssembly()!.ManifestModule);", "unknown")]
    [Arguments("adds MVC", "public static void AddMine(this IServiceCollection services) => services.AddControllers();", "unknown")]
    [Arguments("composes the parts of a folder", "public static void AddMine(this IServiceCollection services) => new System.ComponentModel.Composition.Hosting.DirectoryCatalog();", "unknown")]
    [Arguments("composes the parts of an assembly file", "public static void AddMine(this IServiceCollection services) => new System.ComponentModel.Composition.Hosting.AssemblyCatalog(\"App.dll\");", "unknown")]
    [Arguments("composes the parts of an assembly", "public static void AddMine(this IServiceCollection services) => new System.Composition.Hosting.ContainerConfiguration().WithAssembly(null!);", "unknown")]
    [Arguments("lists types through an extension class", "public static void AddMine(this IServiceCollection services) => System.Reflection.AssemblyExtensions.GetTypes(System.Reflection.Assembly.GetEntryAssembly()!);", "unknown")]
    [Arguments("lists modules through an extension class", "public static void AddMine(this IServiceCollection services) => System.Reflection.AssemblyExtensions.GetModules(System.Reflection.Assembly.GetEntryAssembly()!);", "unaffected")]
    [Arguments("lists types through reflection", "public static void AddMine(this IServiceCollection services) => typeof(System.Reflection.Assembly).GetMethod(\"GetTypes\")!.Invoke(System.Reflection.Assembly.GetEntryAssembly(), null);", "unknown")]
    [Arguments("looks a type up by name through reflection", "public static void AddMine(this IServiceCollection services) => typeof(Type).GetMethod(\"GetType\", [typeof(string)])!.Invoke(null, [\"App, Fixture\"]);", "unknown")]
    [Arguments("creates a type by name through reflection", "public static void AddMine(this IServiceCollection services) => typeof(Activator).GetMethod(\"CreateInstance\", [typeof(string), typeof(string)])!.Invoke(null, [\"Fixture\", \"App\"]);", "unknown")]
    [Arguments("lists types through a dynamic call", "public static void AddMine(this IServiceCollection services) { dynamic assembly = System.Reflection.Assembly.GetEntryAssembly()!; assembly.GetTypes(); }", "unknown")]
    [Arguments("runs another method through reflection", "public static void AddMine(this IServiceCollection services) => typeof(Mine).GetMethod(\"Run\")!.Invoke(null, null);", "unaffected")]
    [Arguments("looks a type up through a formatter", "public static void AddMine(this IServiceCollection services) => System.Runtime.Serialization.FormatterServices.GetTypeFromAssembly(System.Reflection.Assembly.GetEntryAssembly()!, \"App\");", "unknown")]
    [Arguments("creates a type it is given", "public static void AddMine(this IServiceCollection services) => Activator.CreateInstance(typeof(Mine));", "unaffected")]
    public async Task A_Library_Registration_Is_Followed_When_The_Library_Cannot_Search(string scenario, string member, string expected)
    {
        const string code = "class Tests { [Test] public void Check() => Register(null!); static void Register(IServiceCollection services) => Mine.Registration.AddMine(services); }";
        var body = "namespace Mine { public class Mine { } public static class Registration { " + member + " } }";
        await Assert.That(Outcome(Edit(code, outside: CreateLibrary("Mine", body)))).StartsWith(expected).Because(scenario);
        // Without code, nothing tells what it calls.
        await Assert.That(Outcome(Edit(code, outside: CreateLibrary("Mine", body, onlyReference: true)))).StartsWith("unknown").Because(scenario);
    }

    [Test]
    public async Task A_Library_That_Was_Replaced_At_The_Same_Path_Is_Read_Again()
    {
        const string code = "class Tests { [Test] public void Check() => Registration.AddMine(null!); }";
        var path = Path.Combine(Path.GetTempPath(), $"TUnit.Impact.Mine.{Guid.NewGuid():N}.dll");
        var library = CreateLibrary("Mine", "public static class Registration { public static void AddMine(this IServiceCollection services) { } }", path: path);
        await Assert.That(Outcome(Edit(code, outside: library))).IsEqualTo("unaffected");

        File.Delete(path);
        library = CreateLibrary("Mine", "public static class Registration { public static void AddMine(this IServiceCollection services) => System.Reflection.Assembly.GetEntryAssembly()!.GetTypes(); }", path: path);
        await Assert.That(Outcome(Edit(code, outside: library))).StartsWith("unknown");
    }

    [Test]
    public async Task A_Library_Can_Search_Through_A_Library_That_It_References()
    {
        var scanner = CreateLibrary("Scanner", "namespace Scanning { public static class Scanner { public static void Scan() => System.Reflection.Assembly.GetEntryAssembly()!.GetTypes(); } }");
        var mine = CreateLibrary("Mine", "public static class Registration { public static void AddMine(this IServiceCollection services) => Scanning.Scanner.Scan(); }", references: scanner);
        const string code = "class Tests { [Test] public void Check() => Registration.AddMine(null!); }";
        // The compilation does not reference the scanner, so its code is unknown.
        await Assert.That(Outcome(Edit(code, outside: mine))).StartsWith("unknown");
    }

    [Test]
    [Arguments("System.Scanning")]
    [Arguments("Microsoft.Scanning")]
    public async Task A_Library_Of_Another_Author_Is_Read_Although_It_Is_Named_Like_The_Framework(string name)
    {
        var scanner = CreateLibrary(name, "namespace " + name + " { public static class Scanner { public static void Scan() => System.Reflection.Assembly.GetEntryAssembly()!.GetTypes(); } }");
        var mine = CreateLibrary("Mine", "public static class Registration { public static void AddMine(this IServiceCollection services) => " + name + ".Scanner.Scan(); }", references: scanner);
        await Assert.That(Outcome(Edit("class Tests { [Test] public void Check() => Registration.AddMine(null!); }", outside: mine))).StartsWith("unknown");
    }

    // Many libraries declare their registrations in this namespace, so that applications find them.
    [Test]
    [Arguments("", "unaffected")]
    [Arguments("System.Reflection.Assembly.GetEntryAssembly()!.GetTypes();", "unknown")]
    public async Task A_Library_That_Registers_In_The_Namespace_Of_The_Framework_Is_Read(string statement, string expected)
    {
        var mine = CreateLibrary("Mine", "namespace Microsoft.Extensions.DependencyInjection { public static class MyRegistration { public static void AddMine(this IServiceCollection services) { " + statement + " } } }");
        await Assert.That(Outcome(Edit("class Tests { [Test] public void Check() => MyRegistration.AddMine(null!); }", outside: mine))).StartsWith(expected);
    }

    [Test]
    [Arguments("controller without a use", "public class PingController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => \"pong\"; }", "unaffected")]
    [Arguments("action", "public class PingController : Microsoft.AspNetCore.Mvc.ControllerBase { public void Get() => App.Changed(); }", "runs")]
    [Arguments("controller by its name", "public class PingController { public void Get() => App.Changed(); }", "runs")]
    [Arguments("controller by its base", "public class Ping : Microsoft.AspNetCore.Mvc.ControllerBase { public void Get() => App.Changed(); }", "runs")]
    [Arguments("controller by an inherited attribute", "[Microsoft.AspNetCore.Mvc.Controller] public class Root { } public class Ping : Root { public void Get() => App.Changed(); }", "runs")]
    [Arguments("action of a base class", "public abstract class Root : Microsoft.AspNetCore.Mvc.ControllerBase { public void Get() => App.Changed(); } public class Ping : Root { }", "runs")]
    [Arguments("constructor", "public class PingController { public PingController() => App.Changed(); }", "runs")]
    [Arguments("attribute of an action", "public class FilterAttribute : Attribute { public FilterAttribute() => App.Changed(); } public class PingController { [Filter] public void Get() { } }", "runs")]
    [Arguments("model of an action", "public class Order { public int Id { get => 1; set => App.Changed(); } } public class PingController { public void Post(Order order) { } }", "runs")]
    [Arguments("result of an action", "public class Order { public int Id { get { App.Changed(); return 1; } } } public class PingController { public Task<Order> Get() => null!; }", "runs")]
    [Arguments("component", "public class Page : Microsoft.AspNetCore.Components.IComponent { public Page() => App.Changed(); }", "runs")]
    [Arguments("other class", "public class Handler { public void Get() => App.Changed(); }", "unaffected")]
    public async Task Adding_Controllers_Reaches_The_Types_That_MVC_Finds(string scenario, string type, string expected)
    {
        const string tests = "class Tests { [Test] public void Check() => Register(null!); static void Register(IServiceCollection services) => services.AddControllers(); [Test] public void Other() { } }";
        var source = Edit(type + tests);
        await Assert.That(Outcome(source)).IsEqualTo(expected).Because(scenario);
        await Assert.That(Outcome(source, method: "Other")).IsEqualTo("unaffected").Because(scenario);
        // Another assembly of the test host has no index.
        await Assert.That(source.Reach!.Follow("Tests", "Check", ["Fixture", "Missing"], new HashSet<string>(), source.Touched).Unknown).IsNotNull().Because(scenario);
    }

    [Test]
    [Arguments("names", "Library.Use(typeof(Tests).Assembly.GetTypes().Select(type => type.Name).ToList());", "unaffected")]
    [Arguments("modules", "foreach (var module in typeof(Tests).Assembly.GetModules()) module.GetTypes();", "unaffected")]
    [Arguments("shape", "foreach (var type in typeof(Tests).Assembly.GetExportedTypes().Where(type => type.IsClass && typeof(Service).IsAssignableFrom(type))) Library.Use(type.FullName + $\"{type}\" + string.Join(\", \", type.GetInterfaces().Select(face => face.Name)));", "unaffected")]
    [Arguments("sorted", "var all = typeof(Tests).Assembly.GetTypes().OrderBy(type => type.Name).ToArray(); Array.Reverse(all); Library.Use(all.Length + Array.IndexOf(all, typeof(Tests)) + all[0].Name);", "unaffected")]
    [Arguments("names sorted by a comparer of a library", "Library.Use(typeof(Tests).Assembly.GetTypes().Select(type => type.Name).Order(new Matching.TextComparer()).Count() + typeof(Tests).Assembly.GetTypes().Distinct(EqualityComparer<Type>.Default).Count());", "unaffected")]
    [Arguments("grouped", "foreach (var group in typeof(Tests).Assembly.GetTypes().GroupBy(type => type.Namespace)) Library.Use(group.Key + group.Count());", "unaffected")]
    [Arguments("members", "Library.Use(typeof(Tests).Assembly.GetTypes().SelectMany(type => type.GetMethods()).Count(method => method.IsPublic));", "unaffected")]
    [Arguments("compared", "Library.Use(typeof(Tests).Assembly.GetTypes().Count(type => type != typeof(Tests) && type.BaseType == null && type.Assembly == typeof(Tests).Assembly && type.Module != null));", "unaffected")]
    [Arguments("other attribute", "Library.Use(typeof(Tests).Assembly.GetTypes().Count(type => type.GetCustomAttributes(typeof(PlainAttribute), false).Length > 0));", "runs")]
    [Arguments("attribute metadata", "Library.Use(typeof(Tests).Assembly.GetTypes().Count(type => type.IsDefined(typeof(ObsoleteAttribute), false)));", "unaffected")]
    public async Task Listing_Types_Ignores_An_Edit_That_Keeps_The_List(string scenario, string statement, string expected)
    {
        // Only reading attributes constructs the one that runs the change.
        var code = "public class PlainAttribute : Attribute { } public class LoudAttribute : Attribute { public LoudAttribute() => App.Changed(); } [Loud] public class Service { public void Run() => App.Changed(); } " +
            "class Tests { [Test] public void Check() { " + statement.Replace("typeof(Service)", "typeof(IDisposable)") + " } }";
        await Assert.That(Outcome(Edit(code))).IsEqualTo(expected).Because(scenario);
    }

    [Test]
    [Arguments("statement", "", "Other();", "unaffected")]
    [Arguments("same lambda", "Library.Use(new Func<int>(() => 1));", "Library.Use(new Func<int>(() => 1)); Other();", "unaffected")]
    [Arguments("added lambda", "", "Library.Use(new Func<int>(() => 1));", "unknown")]
    [Arguments("removed lambda", "Library.Use(new Func<int>(() => 1));", "", "unknown")]
    [Arguments("lambda that captures", "var a = 1; Library.Use(new Func<int>(() => a));", "var a = 2; Library.Use(new Func<int>(() => a));", "unknown")]
    [Arguments("same switch", "switch (Environment.NewLine) { case \"a\": break; }", "switch (Environment.NewLine) { case \"a\": Other(); break; }", "unaffected")]
    [Arguments("added case", "switch (Environment.NewLine) { case \"a\": break; }", "switch (Environment.NewLine) { case \"a\": case \"b\": break; }", "unknown")]
    [Arguments("removed default arm", "_ = Environment.NewLine switch { \"a\" => 1, _ => 0 };", "_ = Environment.NewLine switch { \"a\" => 1 };", "unknown")]
    [Arguments("added alternative", "_ = Environment.NewLine is \"a\";", "_ = Environment.NewLine is \"a\" or \"b\";", "unknown")]
    [Arguments("lambda that becomes a delegate", "System.Linq.Expressions.Expression<Func<int>> f = () => 1;", "Func<int> f = () => 1;", "unknown")]
    [Arguments("lambda that becomes a delegate by a cast", "Library.Use((System.Linq.Expressions.Expression<Func<int>>)(() => 1));", "Library.Use((Func<int>)(() => 1));", "unknown")]
    [Arguments("lambda that becomes a delegate by its variable", "System.Linq.Expressions.Expression<Func<int>> f; f = () => 1;", "Func<int> f; f = () => 1;", "unknown")]
    [Arguments("collection that becomes a span", "int[] a = [1, 2, 3];", "ReadOnlySpan<int> a = [1, 2, 3];", "unknown")]
    [Arguments("lambda for another receiver", "Tree sink = new(); sink.Accept(() => 1);", "Plain sink = new(); sink.Accept(() => 1);", "unknown")]
    [Arguments("lambda for another inferred receiver", "var source = new Tree(); var sink = source; sink.Accept(() => 1);", "var source = new Plain(); var sink = source; sink.Accept(() => 1);", "unknown")]
    [Arguments("lambda for another loop variable", "foreach (var sink in Trees) sink.Accept(() => 1);", "foreach (var sink in Plains) sink.Accept(() => 1);", "unknown")]
    [Arguments("lambda next to another local", "var a = 1; Library.Use(new Func<int>(() => 1));", "var a = 2; Library.Use(new Func<int>(() => 1));", "unaffected")]
    [Arguments("lambda in a condition", "if (new List<int>().Any(a => a > 1)) { }", "if (new List<int>().Any(a => a > 1)) { Other(); }", "unaffected")]
    [Arguments("added local function", "", "void Local() { } Local();", "unknown")]
    [Arguments("added anonymous type", "", "Library.Use(new { A = 1 });", "unknown")]
    [Arguments("added query", "", "Library.Use(from a in new List<int>() select a + 1);", "unknown")]
    [Arguments("added array data", "", "Library.Use(new[] { 1, 2, 3 });", "unknown")]
    [Arguments("added lowercase method group", "", "Action action = helper;", "unknown")]
    [Arguments("removed lowercase method group", "Library.Use(new Action(helper));", "", "unknown")]
    [Arguments("added method group behind a cast", "", "Library.Use((Action)helper);", "unknown")]
    [Arguments("added method group in a conditional", "", "Action action = Environment.NewLine == null ? helper : Other;", "unknown")]
    [Arguments("added local", "", "var value = 1; Library.Use(value);", "unaffected")]
    [Arguments("added read of a field", "", "Library.Use(count);", "unaffected")]
    [Arguments("method group that shares its name with a local elsewhere", "{ var helper = 1; Library.Use(helper); }", "{ var helper = 1; Library.Use(helper); } { Action action = helper; }", "unknown")]
    [Arguments("operation on a dynamic parameter", "", "loose.Run();", "unknown")]
    [Arguments("operation on a dynamic field", "", "Loose.Value.Run();", "unknown")]
    [Arguments("added method group", "", "Library.Use(new List<int>().Select(Convert.ToString));", "unknown")]
    public async Task Listing_Types_Sees_The_Types_That_The_Compiler_Writes(string scenario, string before, string body, string expected)
    {
        const string code = "class Marker { } class Tests { [Test] public void Check() => Library.Use(typeof(Marker).Assembly.GetTypes().Length); [Test] public void Members() => " +
            "Library.Use(typeof(Marker).Assembly.GetTypes().Sum(type => type.GetFields().Length)); }";
        // Only the files that need it name dynamic, because an edit in such a file counts.
        var app = "public static class App { static readonly int count = 1; public static void Changed(" + (body.Contains("loose") ? "dynamic loose" : "") + ") { } public static void Other() { } static void helper() { }" +
            (body.Contains("Loose") ? " static class Loose { public static dynamic Value = 1; }" : "") + " }";
        var source = Edit(code, body: body, before: before, app: app);
        await Assert.That(Outcome(source)).StartsWith(expected).Because(scenario);
        // The type of a lambda has members, which an edit around it can change.
        await Assert.That(Outcome(source, method: "Members")).StartsWith(scenario is "same lambda" or "same switch" or "lambda in a condition" or "lambda next to another local" ? "unknown" : expected).Because(scenario);
    }

    // The compiler keeps each static method group in a field of a type that other method groups share.
    [Test]
    [Arguments("other class", "Action a = One.Run;", "Action a = One.Run; Action b = Two.Run;", "unknown")]
    [Arguments("other type argument", "Action a = Generic<int>;", "Action a = Generic<int>; Action b = Generic<string>;", "unknown")]
    [Arguments("other overload", "Action<int> a = Take;", "Action<int> a = Take; Action<string> b = Take;", "unknown")]
    [Arguments("other delegate type", "Action<int> a = Take;", "Action<string> a = Take;", "unknown")]
    [Arguments("other delegate type of the variable", "Action<int> a; a = Take;", "Action<string> a; a = Take;", "unknown")]
    [Arguments("removed", "Action a = One.Run; Action b = Two.Run;", "Action a = One.Run;", "unknown")]
    [Arguments("yielded", "yield return new One().Run;", "yield return Two.Run;", "unknown")]
    [Arguments("called through a cast", "((Action)new One().Run)();", "((Action)Two.Run)();", "unknown")]
    [Arguments("called through a member of a cast", "((Action)new One().Run).Invoke();", "((Action)Two.Run).Invoke();", "unknown")]
    [Arguments("not null", "Action a = new One().Run!;", "Action a = Two.Run!;", "unknown")]
    [Arguments("number behind a cast", "_ = (long)One.Value + 1;", "_ = (long)One.Value + 2;", "unaffected")]
    [Arguments("added operand", "Action a = null!;", "Action a = null!; a = a + One.Run;", "unknown")]
    [Arguments("removed operand", "Action a = null!; a = a - One.Run;", "Action a = null!;", "unknown")]
    [Arguments("added first operand without a class", "Action a = null!;", "Action a = null!; a = Other + a;", "unknown")]
    [Arguments("added operand in a longer chain", "Action a = null!; a = a + One.Run;", "Action a = null!; a = a + One.Run + Two.Run;", "unknown")]
    [Arguments("added operand of a comparison", "Action a = null!;", "Action a = null!; _ = a == One.Run;", "unknown")]
    [Arguments("added operand of an operator of a type", "", "_ = new Pipe() | One.Run;", "unknown")]
    [Arguments("value next to a number", "_ = One.Value + 1;", "_ = One.Value + 2;", "unaffected")]
    [Arguments("value compared with null", "", "_ = Environment.NewLine == null;", "unaffected")]
    [Arguments("values in a condition", "", "_ = One.Flag && Two.Flag;", "unaffected")]
    [Arguments("value tested for a type", "", "_ = Environment.NewLine is string;", "unaffected")]
    [Arguments("static instead of instance", "Action a = new One().Run;", "Action a = Two.Run;", "unknown")]
    [Arguments("unchanged", "Action a = One.Run;", "Action a = One.Run; Other();", "unaffected")]
    [Arguments("unchanged name of a value", "Library.Use(One.Value);", "Library.Use(One.Value); Other();", "unaffected")]
    public async Task Listing_Members_Sees_The_Method_Groups_That_The_Compiler_Keeps(string scenario, string before, string body, string expected)
    {
        const string code = "class Marker { } class Tests { [Test] public void Check() => Library.Use(typeof(Marker).Assembly.GetTypes().Length); [Test] public void Members() => " +
            "Library.Use(typeof(Marker).Assembly.GetTypes().Sum(type => type.GetFields().Length)); }";
        var source = Edit(code, body: body, before: before);
        // An instance method needs no such type, and the name does not tell which kind it is.
        await Assert.That(Outcome(source)).StartsWith(expected).Because(scenario);
        await Assert.That(Outcome(source, method: "Members")).StartsWith(expected).Because(scenario);

        // The type for a method group that uses a type parameter belongs to the method.
        source = Edit(code, body: body, before: before, app: App.Replace("Changed()", "Changed<T>()"));
        await Assert.That(Outcome(source)).StartsWith(expected).Because(scenario + " in a generic method");
    }

    [Test]
    [Arguments("other method", "class Handler { public int Handle(Order order) => 1; public void Other() => App.Changed(); }", "int id = new Handler().Handle((dynamic)value);", "unaffected")]
    [Arguments("overload", "class Handler { public int Handle(Order order) => 1; public int Handle(string text) { App.Changed(); return 1; } }", "int id = new Handler().Handle((dynamic)value);", "runs")]
    [Arguments("overload of a base type", "class Root { public void Handle(string text) => App.Changed(); } class Handler : Root { public void Handle(Order order) { } }", "new Handler().Handle((dynamic)value);", "runs")]
    [Arguments("static method", "static class Handler { public static void Handle(Order order) => App.Changed(); }", "Handler.Handle((dynamic)value);", "runs")]
    [Arguments("implementation", "interface IHandler2 { void Handle(Order order); } class Handler : IHandler2 { public void Handle(Order order) => App.Changed(); }", "IHandler2 handler = new Handler(); handler.Handle((dynamic)value);", "runs")]
    [Arguments("awaited", "class Handler { public Task Handle(Order order) => Task.CompletedTask; }", "Run().Wait(); async Task Run() => await new Handler().Handle((dynamic)value);", "unaffected")]
    [Arguments("conversion of the parameter", "class Text { public static implicit operator Text(Order order) { App.Changed(); return new(); } } class Handler { public void Handle(Text text) { } }", "new Handler().Handle((dynamic)value);", "runs")]
    [Arguments("conversion of each parameter in an array", "class Text { public static implicit operator Text(Order order) { App.Changed(); return new(); } } class Handler { public void Handle(params Text[] texts) { } }", "new Handler().Handle((dynamic)value, (dynamic)value);", "runs")]
    [Arguments("conversion of the value", "class Paid : Order { public static implicit operator int(Paid order) { App.Changed(); return 1; } } class Handler { public void Handle(int id) { } }", "value = new Paid(); new Handler().Handle((dynamic)value);", "runs")]
    [Arguments("value that the method hands to a library", "class Loud : Order { public int Id { get { App.Changed(); return 1; } } } class Handler { public void Handle(object order) => Library.Use(order); }", "var loud = new Loud(); new Handler().Handle((dynamic)loud);", "runs")]
    [Arguments("indexer of the result", "class Handler { public int[] Handle(Order order) => [1]; }", "_ = new Handler().Handle((dynamic)value)[0];", "unknown")]
    public async Task A_Dynamic_Argument_Reaches_The_Methods_Of_That_Name(string scenario, string types, string statements, string expected)
    {
        var code = "class Order { } " + types + " class Tests { [Test] public void Check() { object value = new Order(); " + statements + " } }";
        await Assert.That(Outcome(Edit(code))).StartsWith(expected).Because(scenario);
    }

    [Test]
    [Arguments("no call", "class Tests { [Test] public void Check() => App.Other(); }")]
    [Arguments("external call", "class Tests { [Test] public async Task Check() { await Task.Yield(); Library.Use(1); } }")]
    [Arguments("platform type by name", "class Tests { [Test] public void Check() => Library.Use(Type.GetType(\"Any.Name, System.Net.Http\")!); }")]
    [Arguments("name of a run-time type", """
        class Service { public void Run() => App.Changed(); }
        class Tests { [Test] public void Check() { var service = new Service(); Library.Use(service.GetType().Name + (service.GetType() == typeof(int)) + $"{service.GetType()}"); } }
        """)]
    [Arguments("reflection on a known type", "class Tests { [Test] public void Check() => typeof(Tests).GetProperties(); }")]
    [Arguments("library registration", "class Tests { [Test] public void Check() => Register(null!); static void Register(IServiceCollection services) => services.AddLibrary(); }")]
    [Arguments("generic holder that expands", """
        class Node<T> { public Node<List<T>>? Next; public Node<T[]>? Other; }
        class Tests { [Test] public void Check() => Library.Use(new Node<int>()); }
        """)]
    [Arguments("framework registration", "class Tests { [Test] public void Check() => Register(null!); static void Register(IServiceCollection services) => services.AddOptions(); }")]
    [Arguments("other implementation", """
        interface IPrice { void Read(); }
        class Price : IPrice { public void Read() { } }
        class Discount : IPrice { public void Read() => App.Changed(); }
        class Tests { [Test] public void Check() { IPrice price = new Price(); price.Read(); } }
        """)]
    [Arguments("hook of another class", "class Others { [Before(HookType.Test)] public void Setup() => App.Changed(); } class Tests { [Test] public void Check() { } }")]
    [Arguments("other test in the class", "class Tests { [Test] public void Check() { } [Test] public void Another() => App.Changed(); }")]
    [Arguments("other test in the class, with a hook that looks up the members of what it gets", """
        class Hooks { [Before(HookType.TestSession)] public static void Log(object context) => Library.Use(context.GetType().GetMembers().Length); }
        class Tests { [Test] public void Check() { } [Test] public void Another() => App.Changed(); }
        """)]
    [Arguments("factory that a module initializer registers for an unused type", """
        interface IClock { int Hour(); }
        static class ClockFactory { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.Register<IClock>(Create); static IClock Create() { App.Changed(); return null!; } }
        class Tests { [Test] public void Check() => Registry.Resolve<string>(); }
        """)]
    [Arguments("lambda that a module initializer registers for an unused type", """
        interface IClock { int Hour(); }
        static class ClockFactory { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.Register<IClock>(() => { App.Changed(); return null!; }); }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("factory that a module initializer registers under the names of unused types", """
        interface IClock { int Hour(); }
        static class ClockFactory
        {
            [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.RegisterNamed(string.Join("|", new[] { typeof(IClock).FullName }), Create);
            static object Create() { App.Changed(); return null!; }
        }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("factory that a static field holds, registered for an unused type", """
        class Widget { }
        sealed class Factory : IHandler { public static readonly Factory Instance = new(); Factory() { } public void Handle() => App.Changed(); }
        static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.RegisterWith<Widget>(Factory.Instance); }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("MessagePack 4 registration of a type the test does not use", """
        namespace Lib { public sealed class Summary { } public sealed class SummaryFormatter : IHandler { public void Handle() => App.Changed(); } }
        namespace MessagePack.Generated
        {
            internal sealed class GeneratedMessagePackFormatterFactory : MessagePack.MessagePackFormatterFactory
            {
                public static readonly GeneratedMessagePackFormatterFactory Instance = new GeneratedMessagePackFormatterFactory();
                GeneratedMessagePackFormatterFactory() { }
                public override object CreateFormatter(System.Type type) => type == typeof(global::Lib.Summary) ? new global::Lib.SummaryFormatter() : null!;
            }
            internal static class GeneratedMessagePackRegistration
            {
                [System.Runtime.CompilerServices.ModuleInitializer]
                internal static void Register()
                {
                    MessagePack.SourceGeneratedFormatterFactory.Instance.Register<global::Lib.Summary>(GeneratedMessagePackFormatterFactory.Instance);
                }
            }
        }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("library type closed over an unused type", """
        class Widget { public int Size() { App.Changed(); return 1; } }
        static class Startup
        {
            [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.Register<ILogger<Widget>>(() => Create<Widget>());
            static ILogger<T> Create<T>() => null!;
        }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("factory registered on a registry that a library holds", """
        interface IClock { int Hour(); }
        static class ClockFactory { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registrations.Shared.Register<IClock>(Create); static IClock Create() { App.Changed(); return null!; } }
        class Tests { [Test] public void Check() { } }
        """)]
    [Arguments("session hook that checks an attribute of the test class", """
        class Hooks { [Before(HookType.TestSession)] public static void Log(object context) => Library.Use(context.GetType().IsDefined(typeof(System.ObsoleteAttribute), false)); }
        class Tests { [Test] public void Check() { } [Test] public void Another() => App.Changed(); }
        """)]
    [Arguments("session hook that matches the methods of the test class with patterns", """
        class Hooks { [Before(HookType.TestSession)] public static void Log(object context) { if (context.GetType().GetMethod("Check") is { IsStatic: false, Name: var name } method && method is System.Reflection.MethodInfo found) Library.Use(found.Name + name); } }
        class Tests { [Test] public void Check() { } [Test] public void Another() => App.Changed(); }
        """)]
    [Arguments("session hook that counts the methods of the test class in a local", """
        class Hooks { [Before(HookType.TestSession)] public static void Log(object context) { var methods = context.GetType().GetMethods(); Library.Use(methods.Length); } }
        class Tests { [Test] public void Check() { } [Test] public void Another() => App.Changed(); }
        """)]
    [Arguments("session hook that writes the methods of the test class into its log", """
        class Hooks
        {
            [Before(HookType.TestSession)] public static void Log(object context)
            {
                foreach (var method in context.GetType().GetMethods())
                {
                    var name = method.Name;
                    if (method != null && method.IsDefined(typeof(System.ObsoleteAttribute), false)) Library.Use($"{method} {name}");
                }
            }
        }
        class Tests { [Test] public void Check() { } [Test] public void Another() => App.Changed(); }
        """)]
    public async Task Drops_Tests_That_Cannot_Run_The_Change(string scenario, string code)
    {
        await Assert.That(Outcome(Edit(code))).IsEqualTo("unaffected").Because(scenario);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Code_Of_A_Project_Outside_The_Repository_Counts_As_A_Library(bool outsideRepository)
    {
        // A project reference keeps source locations, but Impact does not index a project outside the repository.
        var outside = CSharpCompilation.Create("Outside", [CSharpSyntaxTree.ParseText("""
            namespace External
            {
                public interface IHandler { void Handle(); }
                public static class Runner { public static void Run(IHandler handler) => handler.Handle(); }
            }
            """, path: "/outside/Runner.cs")], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var source = Edit("""
            class Handler : External.IHandler { public void Handle() => App.Changed(); }
            class Tests { [Test] public void Check() => External.Runner.Run(new Handler()); }
            """, outside: outside.ToMetadataReference(), external: outsideRepository ? new HashSet<string> { "Outside" } : null);
        if (!outsideRepository)
        {
            // Inside the repository the project is indexed, and Runner.Run dispatches to the created Handler.
            source.Reach!.Merge("Outside", Reachability.Index(outside.GetSemanticModel(outside.SyntaxTrees[0])));
        }

        // Outside it, Handle is a callback that the library can call on any created Handler.
        await Assert.That(Outcome(source)).IsEqualTo("runs");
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
    public async Task Removing_A_Method_Keeps_Tests_That_Find_It_By_Reflection()
    {
        const string removed = "public void Run() { }";
        const string code = "class Service { public void Stop() { } " + removed + " } class Tests { " +
            "[Test] public void Check() => typeof(Service).GetMethod(\"Run\")!.Invoke(new Service(), null); " +
            "[Test] public void Lookup() { var service = new Service(); service.GetType().GetMethod(\"Run\"); } " +
            "[Test] public void Other() => new Service().Stop(); }";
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
        await Assert.That(Outcome(source, method: "Lookup")).IsEqualTo("runs");
        await Assert.That(Outcome(source, method: "Other")).IsEqualTo("unaffected");
    }

    [Test]
    [Arguments("removed write", "Global.Value = 1;", "", false)]
    [Arguments("another member keeps the name", "Global.Value = 1; var x = other.Value;", "var x = other.Value;", false)]
    [Arguments("unrelated removal", "var x = other.Value; x++;", "var x = other.Value;", true)]
    public async Task A_Removed_Static_Reference_Keeps_Semantic_Selection(string scenario, string before, string after, bool follows)
    {
        const string code = "static class Global { public static int Value; } class Other { public int Value => 1; } " +
            "class Writer { public void Update(Other other) { BODY } } class Tests { [Test] public void Check() { } }";
        var source = new SourceImpact { Reach = new() };
        await Assert.That(source.Compare(code.Replace("BODY", before), code.Replace("BODY", after))).IsTrue();
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(Usings + code.Replace("BODY", after))], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var model = compilation.GetSemanticModel(compilation.SyntaxTrees[0]);
        source.Index(model);
        source.Reach.Merge("Fixture", Reachability.Index(model));
        await Assert.That(source.CanFollowTests).IsEqualTo(follows).Because(scenario);
    }

    [Test]
    [Arguments("only registrations", "", "", "", "", "Startup::Register")]
    [Arguments("a registration among other code", "App.Other();", "", "", "Startup::Register", "Startup::Register")]
    [Arguments("an overload with other code", "", "internal static int Register(int value) => value + 1;", "", "Startup::Register", "Startup::Register")]
    [Arguments("a dropped registration", "", "", "this", "Startup::Register", "Startup::Register")]
    [Arguments("generated output that could not be compared", "", "", "any", "Startup::Register", "Startup::Register")]
    public async Task A_Changed_Module_Initializer_Counts_Where_Its_Code_Can_Run(string scenario, string more, string overload, string dropped, string unused, string used)
    {
        var code = Usings + App + """
            class Widget { } class Gadget { }
            static class Startup
            {
                OVERLOAD
                [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register()
                {
                    Registry.Register<Widget>(() => new Widget());
                    Registry.Register<Gadget>(() => new Gadget());
                    MORE
                }
            }
            class Tests { [Test] public void Check() { } [Test] public void UsesWidget() => Registry.Resolve<Widget>(); }
            """.Replace("MORE", more).Replace("OVERLOAD", overload);
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(code)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var reach = new Reachability();
        reach.Merge("Fixture", Reachability.Index(compilation.GetSemanticModel(compilation.SyntaxTrees[0])));
        // A changed body, or a file that a generator wrote differently, which touches the type and every member it declares.
        var edited = new Reachability.Touched();
        var generated = new Reachability.Touched();
        generated.Types.Add("Startup");
        generated.Members.Add("Startup::Register");
        if (dropped == "this")
        {
            // Code that resolves a type whose registration the edit dropped finds none now, but the initializer no longer names it.
            edited.Dropped.Add("Startup::Register");
            generated.Dropped.Add("Startup::Register");
        }
        else if (dropped == "any")
        {
            edited.MayHaveDropped = true;
            generated.MayHaveDropped = true;
        }

        foreach (var (changed, touched) in new[] { (new HashSet<string> { "Startup::Register" }, edited), (new HashSet<string>(), generated) })
        {
            await Assert.That(reach.Follow("Tests", "Check", ["Fixture"], changed, touched).Hit ?? "").IsEqualTo(unused).Because(scenario);
            await Assert.That(reach.Follow("Tests", "UsesWidget", ["Fixture"], changed, touched).Hit).IsEqualTo(used).Because(scenario);
        }
    }

    [Test]
    [Arguments("a dropped non-registration statement", "{ Registry.Register<Widget>(F); Setup(); }", "{ Registry.Register<Widget>(F); }", true)]
    [Arguments("a dropped registration", "{ Registry.Register<Widget>(F); Registry.Register<Gadget>(F); }", "{ Registry.Register<Widget>(F); }", false)]
    [Arguments("a dropped duplicate", "{ Registry.Register<Widget>(F); Registry.Register<Widget>(F); }", "{ Registry.Register<Widget>(F); }", true)]
    [Arguments("an added registration", "{ Registry.Register<Widget>(F); }", "{ Registry.Register<Widget>(F); Registry.Register<Gadget>(F); }", false)]
    [Arguments("reordered registrations", "{ Registry.Register<Widget>(F); Registry.Register<Gadget>(F); }", "{ Registry.Register<Gadget>(F);\n Registry.Register<Widget>(F); }", false)]
    [Arguments("an expression body that became a block", "=> Registry.Register<Widget>(F);", "{ Registry.Register<Widget>(F); Registry.Register<Gadget>(F); }", false)]
    [Arguments("a block that dropped what became an expression body", "{ Registry.Register<Widget>(F); Registry.Register<Gadget>(F); }", "=> Registry.Register<Widget>(F);", false)]
    [Arguments("tokens that only join to the same text", "{ Registry.Register<Widget>(x => x is int); }", "{ Registry.Register<Widget>(x => xisint); }", false)]
    public async Task An_Edit_That_Drops_A_Statement_Is_Recorded(string scenario, string before, string after, bool dropped)
    {
        const string code = "static class Startup { internal static void Register() BODY static object F() => null!; static void Setup() { } }";
        var source = new SourceImpact { Reach = new() };
        await Assert.That(source.Compare(code.Replace("BODY", before), code.Replace("BODY", after))).IsTrue();
        await Assert.That(source.Touched.Dropped.Contains("Startup::Register")).IsEqualTo(dropped).Because(scenario);
        if (scenario == "a dropped registration" || scenario == "a block that dropped what became an expression body")
        {
            await Assert.That(source.Touched.DroppedTypes["Startup::Register"]).Contains("Gadget").Because(scenario);
        }
        else if (scenario == "tokens that only join to the same text")
        {
            await Assert.That(source.Touched.DroppedTypes["Startup::Register"]).Contains("Widget").Because(scenario);
        }
        // The output of a generator is compared the same way.
        var generated = new SourceImpact();
        generated.RecordDropped(CSharpSyntaxTree.ParseText(code.Replace("BODY", before)).GetRoot(), CSharpSyntaxTree.ParseText(code.Replace("BODY", after)).GetRoot());
        await Assert.That(generated.Touched.Dropped.Contains("Startup::Register")).IsEqualTo(dropped).Because(scenario);
        await Assert.That(generated.Touched.MayHaveDropped).IsFalse().Because(scenario);
    }

    [Test]
    [Arguments("a registration of an alias", "Registry.Register<Old>(F);", "Lib.Widget")]
    [Arguments("a registration of an alias in a type argument", "Registry.Register<List<Old>>(F);", "Lib.Widget")]
    [Arguments("a registration of nested type arguments", "Registry.Register<List<List<List<Gadget>>>>(F);", "Gadget")]
    [Arguments("a branch that compares the type parameter", "if (type == typeof(Gadget)) return new Gadget();", "Gadget")]
    [Arguments("a branch that compares a call", "if (Mark() == typeof(Gadget)) return new Gadget();", null)]
    [Arguments("a branch that compares a field", "if (Current == typeof(Gadget)) return new Gadget();", null)]
    [Arguments("a registration of a method group", "Registry.Register<Gadget>(F);", "Gadget")]
    [Arguments("a registration of a lambda and constants", "Registry.Register<Gadget>(() => new Gadget(), \"name\", 1);", "Gadget")]
    [Arguments("a registration whose argument creates an object", "Registry.Register<Gadget>(new Gadget());", null)]
    [Arguments("a registration whose argument calls a method", "Registry.RegisterWhen<Gadget>(Mark(), F);", null)]
    [Arguments("a registration on a computed receiver", "Registries.Get().Register<Gadget>(F);", null)]
    public async Task A_Dropped_Statement_Records_The_Type_It_Named_Or_Counts_As_Ordinary(string scenario, string droppedStatement, string? expected)
    {
        // A dropped registration or dispatch branch only affects code that uses its type, when the statement names that type
        // and runs nothing before it matches. Otherwise the edit dropped ordinary code (#8203).
        const string code = """
            using Old = Lib.Widget;
            namespace Lib
            {
                class Widget { } class Gadget { }
                static class Startup
                {
                    internal static object Make(System.Type type, System.Type other) { if (type == typeof(Widget)) return new Widget(); BODY return null!; }
                    static object F() => null!;
                    static System.Type Mark() => typeof(Widget);
                    static System.Type Current = typeof(Widget);
                }
            }
            """;
        var source = new SourceImpact { Reach = new() };
        await Assert.That(source.Compare(code.Replace("BODY", droppedStatement), code.Replace("BODY", ""))).IsTrue();
        if (expected == null)
        {
            await Assert.That(source.Touched.Dropped).Contains("Lib.Startup::Make").Because(scenario);
            await Assert.That(source.Touched.DroppedTypes.ContainsKey("Lib.Startup::Make")).IsFalse().Because(scenario);
        }
        else
        {
            await Assert.That(source.Touched.Dropped.Contains("Lib.Startup::Make")).IsFalse().Because(scenario);
            await Assert.That(source.Touched.DroppedTypes["Lib.Startup::Make"]).Contains(expected).Because(scenario);
        }

        if (scenario == "a registration of nested type arguments")
        {
            await Assert.That(source.Touched.DroppedTypes["Lib.Startup::Make"])
                .IsEquivalentTo(["List<List<List<Gadget>>>", "List<List<Gadget>>", "List<Gadget>", "Gadget"]).Because(scenario);
        }
    }

    [Test]
    [Arguments("a closed generic", "Box<int>", "UsesBox")]
    [Arguments("a closed generic over a tuple", "Box<(int, string)>", "UsesBox")]
    [Arguments("a closed generic over a multi-dimensional array", "Box<int[,]>", "UsesBox")]
    [Arguments("another closed generic of the same declaration", "Lib.Box<string>", "UsesBox")]
    [Arguments("a name qualified from an enclosing namespace", "Models.Widget", "UsesWidget")]
    [Arguments("a name with every namespace", "Lib.Models.Widget", "UsesWidget")]
    public async Task A_Dropped_Registration_Reaches_Tests_That_Use_Its_Type_However_It_Was_Named(string scenario, string dropped, string user)
    {
        // A global Box<T> shares the spelling of Lib.Box<T>, which the registration inside namespace Lib named.
        var code = Usings + App + """
            public class Box<T> { }
            namespace Lib
            {
                public class Box<T> { }
                namespace Models { public class Widget { } }
                static class Startup
                {
                    // The Box registration is the one that was dropped: only the drop can reach tests that use Box.
                    [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register()
                    {
                        Registry.Register<Models.Widget>(() => new Models.Widget());
                    }
                }
                class Tests
                {
                    [Test] public void Check() { }
                    [Test] public void UsesBox() => Registry.Resolve<Box<int>>();
                    [Test] public void UsesWidget() => Registry.Resolve<Models.Widget>();
                }
            }
            """;
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(code)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        await Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var reach = new Reachability();
        reach.Merge("Fixture", Reachability.Index(compilation.GetSemanticModel(compilation.SyntaxTrees[0])));
        var touched = new Reachability.Touched();
        touched.DroppedTypes["Lib.Startup::Register"] = [dropped];
        HashSet<string> changed = ["Lib.Startup::Register"];
        var reached = reach.Follow("Lib.Tests", user, ["Fixture"], changed, touched);
        await Assert.That(reached.Hit).IsEqualTo("Lib.Startup::Register").Because(scenario);
        var unrelated = reach.Follow("Lib.Tests", "Check", ["Fixture"], changed, touched);
        await Assert.That(unrelated.Hit).IsNull().Because(scenario);
        await Assert.That(unrelated.Unknown).IsNull().Because(scenario);
    }

    [Test]
    [Arguments("an added registration", "{ Registry.Register<Widget>(F); }", "{ Registry.Register<Gadget>(F); Registry.Register<Widget>(F); }", "Registry.Register<Widget>")]
    [Arguments("an expression body that became a block", "=> Registry.Register<Widget>(F);", "{ Registry.Register<Widget>(F); Registry.Register<Gadget>(F); }", "Registry.Register<Widget>")]
    [Arguments("a duplicate that was added", "{ Registry.Register<Widget>(F); }", "{ Registry.Register<Widget>(F); Registry.Register<Widget>(F); }", "Registry.Register<Widget>")]
    [Arguments("reordered registrations", "{ Registry.Register<Widget>(F); Registry.Register<Gadget>(F); }", "{ Registry.Register<Gadget>(F); Registry.Register<Widget>(F); }", null)]
    [Arguments("a dropped registration", "{ Registry.Register<Widget>(F); Registry.Register<Gadget>(F); }", "{ Registry.Register<Widget>(F); }", "Registry.Register<Widget>")]
    [Arguments("a renamed registration", "{ Registry.Register<Widget>(F); Registry.Register<Gadget>(F); }", "{ Registry.Register<Widget>(F); Registry.Register<Other>(F); }", "Registry.Register<Widget>")]
    [Arguments("a dropped non-registration statement", "{ Registry.Register<Widget>(F); Setup(); }", "{ Registry.Register<Widget>(F); }", null)]
    public async Task An_Edit_That_Only_Adds_Statements_Keeps_The_Others(string scenario, string before, string after, string? kept)
    {
        const string code = "static class Startup { internal static void Register() BODY static object F() => null!; static void Setup() { } }";
        var current = code.Replace("BODY", after);
        // The key that Reachability gives the registration: the initializer and where the call starts.
        string[] expected = kept == null ? [] : ["Startup::Register#" + current.IndexOf(kept, StringComparison.Ordinal)];
        var source = new SourceImpact { Reach = new() };
        await Assert.That(source.Compare(code.Replace("BODY", before), current)).IsTrue();
        await Assert.That(source.Touched.Kept.GetValueOrDefault("Startup::Register") ?? []).IsEquivalentTo(expected).Because(scenario);
        // The output of a generator is compared the same way.
        var generated = new SourceImpact();
        generated.RecordDropped(CSharpSyntaxTree.ParseText(code.Replace("BODY", before)).GetRoot(), CSharpSyntaxTree.ParseText(current).GetRoot());
        await Assert.That(generated.Touched.Kept.GetValueOrDefault("Startup::Register") ?? []).IsEquivalentTo(expected).Because(scenario);
    }

    [Test]
    [Arguments("removed message type", "Writes", false)]
    [Arguments("removed message type", "Check", false)]
    [Arguments("renamed message type", "Writes", false)]
    [Arguments("renamed message type", "WritesRenamed", true)]
    public async Task Removing_Or_Renaming_A_MessagePack_Type_Does_Not_Keep_Other_Message_Types(string edit, string test, bool hit)
    {
        // Issue #8190: deleting or renaming an unrelated [MessagePackObject] type removes its registration and factory branch,
        // and must not keep tests that serialize other registered message types.
        const string path = "obj/MessagePack.SourceGenerator/MessagePack.SourceGenerator.Generators.MessagePackGenerator/GeneratedMessagePackFormatterFactory.g.cs";
        const string beforeLib = "namespace Lib { public sealed class Summary { } public sealed class SummaryFormatter { } public sealed class Other { } public sealed class OtherFormatter { } }";
        var afterLib = edit == "removed message type"
            ? "namespace Lib { public sealed class Summary { } public sealed class SummaryFormatter { } }"
            : "namespace Lib { public sealed class Summary { } public sealed class SummaryFormatter { } public sealed class Renamed { } public sealed class RenamedFormatter { } }";
        var source = new SourceImpact { Reach = new() };
        source.Read("Lib.cs", beforeLib, afterLib, true);
        var options = CSharpParseOptions.Default.WithPreprocessorSymbols("NET9_0_OR_GREATER");
        var old = CSharpSyntaxTree.ParseText(Generated(("Summary", "Summary"), ("Other", "Other")), options, path);
        var tree = CSharpSyntaxTree.ParseText(edit == "removed message type"
            ? Generated(("Summary", "Summary"))
            : Generated(("Summary", "Summary"), ("Renamed", "Renamed")), options, path);
        var testSources = new List<SyntaxTree>
        {
            CSharpSyntaxTree.ParseText(Usings + App + afterLib, options, "Lib.cs"),
            CSharpSyntaxTree.ParseText(Usings + "class Tests { [Test] public void Check() { } [Test] public void Writes() => MessagePack.MessagePackSerializer.Serialize(new Lib.Summary()); }", options, "Tests.cs"),
            tree
        };
        if (edit == "renamed message type")
        {
            testSources.Add(CSharpSyntaxTree.ParseText(Usings + "class RenamedTests { [Test] public void WritesRenamed() => MessagePack.MessagePackSerializer.Serialize(new Lib.Renamed()); }", options, "RenamedTests.cs"));
        }

        var compilation = CSharpCompilation.Create("Fixture", testSources, References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        await Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = new HashSet<string> { path };
        var (index, _) = WorkspaceAnalysis.Refresh(compilation, null, WorkspaceAnalysis.HashFiles(compilation, default), default, reachable: true, generated: generated);
        foreach (var (file, part) in index.Files)
        {
            source.MergeFile("Fixture", part.Index, part.Reach ?? [], null, file == path ? path : null, compilation);
        }

        source.ResolveRebinds(new Dictionary<string, HashSet<string>>
        {
            [path] = old.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.SimpleNameSyntax>().Select(name => name.Identifier.ValueText).ToHashSet(StringComparer.Ordinal)
        });
        source.RecordDropped(old.GetRoot(), tree.GetRoot());
        source.RecordInitialization(old.GetRoot(), tree.GetRoot());
        source.CompareGenerated(path, old, tree);
        WorkspaceAnalysis.ResolveChanges(source, compilation, generated, default);
        var reached = source.Reach.Follow(test == "WritesRenamed" ? "RenamedTests" : "Tests", test, ["Fixture"], source.Changed, source.Touched);
        await Assert.That(reached.Hit is not null).IsEqualTo(hit).Because($"{edit} / {test}: {reached.Hit}");
        if (!hit)
        {
            // An unknown reach keeps the test in an affected project, so a skipped test must be known not to reach the change.
            await Assert.That(reached.Unknown).IsNull().Because($"{edit} / {test}");
        }

        static string Generated(params (string Type, string Formatter)[] types) => """
            // <auto-generated/>
            #nullable enable annotations
            namespace MessagePack.Generated
            {
                internal sealed class GeneratedMessagePackFormatterFactory : MessagePack.MessagePackFormatterFactory
                {
                    public static readonly GeneratedMessagePackFormatterFactory Instance = new GeneratedMessagePackFormatterFactory();
                    GeneratedMessagePackFormatterFactory() { }
                    public override object? CreateFormatter(global::System.Type type)
                    {
            BRANCHES
                        return null;
                    }
                }
                internal static class GeneratedMessagePackRegistration
                {
                    [global::System.Runtime.CompilerServices.ModuleInitializer]
                    internal static void Register()
                    {
            REGISTRATIONS
                    }
                }
            }
            """.Replace("BRANCHES", string.Join("\n", types.Select(type => $"            if (type == typeof(global::Lib.{type.Type})) return new global::Lib.{type.Formatter}Formatter();")))
            .Replace("REGISTRATIONS", string.Join("\n", types.Select(type =>
                $"            MessagePack.SourceGeneratedFormatterFactory.Instance.Register<global::Lib.{type.Type}>(GeneratedMessagePackFormatterFactory.Instance);")));
    }

    [Test]
    public async Task Only_The_Registrations_That_An_Edit_Added_Count_As_Changed()
    {
        // MessagePack 4 adds a registration for each new message type. A test that uses another registered type is unaffected.
        var code = Usings + App + """
            class Widget { } class Gadget { }
            static class Startup
            {
                [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register()
                {
                    Registry.Register<Widget>(() => new Widget());
                    Registry.Register<Gadget>(() => new Gadget());
                }
            }
            class Tests { [Test] public void Check() { } [Test] public void UsesWidget() => Registry.Resolve<Widget>(); [Test] public void UsesGadget() => Registry.Resolve<Gadget>(); }
            """;
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(code)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var reach = new Reachability();
        reach.Merge("Fixture", Reachability.Index(compilation.GetSemanticModel(compilation.SyntaxTrees[0])));
        // As a changed generated file does, the edit touches the type that declares the initializer.
        var touched = new Reachability.Touched();
        touched.Types.Add("Startup");
        touched.Members.Add("Startup::Register");
        touched.Kept.Add("Startup::Register", ["Startup::Register#" + code.IndexOf("Registry.Register<Widget>", StringComparison.Ordinal)]);
        await Assert.That(reach.Follow("Tests", "Check", ["Fixture"], new HashSet<string>(), touched).Hit).IsNull();
        await Assert.That(reach.Follow("Tests", "UsesWidget", ["Fixture"], new HashSet<string>(), touched).Hit).IsNull();
        await Assert.That(reach.Follow("Tests", "UsesGadget", ["Fixture"], new HashSet<string>(), touched).Hit).IsEqualTo("Startup::Register");
        // Without a comparison, every registration counts as changed.
        touched.Kept.Clear();
        await Assert.That(reach.Follow("Tests", "UsesWidget", ["Fixture"], new HashSet<string>(), touched).Hit).IsEqualTo("Startup::Register");
    }

    [Test]
    [Arguments("using Factory = Lib.FactoryA;", "using Factory = Lib.FactoryB;", false)]
    [Arguments("namespace Gen { using Factory = Lib.FactoryA;", "namespace Gen { using Factory = Lib.FactoryB;", false)]
    [Arguments("namespace Gen { using Factory = Lib.FactoryA;", "namespace Gen { using Factory = Lib.FactoryA;", true)]
    public async Task Generated_Output_Whose_Usings_Changed_Keeps_No_Registration(string before, string after, bool kept)
    {
        // Factory.Create reads the same, but names another factory when the alias changed.
        const string code = "HEAD static class Startup { internal static void Register() { Registry.Register<Widget>(Factory.Create); BODY } }";
        string Version(string head, string body) => code.Replace("HEAD", head).Replace("BODY", body) + (head.StartsWith("namespace") ? " }" : "");
        var source = new SourceImpact();
        source.RecordDropped(CSharpSyntaxTree.ParseText(Version(before, "")).GetRoot(),
            CSharpSyntaxTree.ParseText(Version(after, "Registry.Register<Gadget>(Factory.Create);")).GetRoot());
        var key = before.StartsWith("namespace") ? "Gen.Startup::Register" : "Startup::Register";
        await Assert.That(source.Touched.Kept[key].Count != 0).IsEqualTo(kept);
    }

    [Test]
    [Arguments("class Startup : FactoryA", "class Startup : FactoryB", false)]
    [Arguments("class Outer : FactoryA { static class Startup", "class Outer : FactoryB { static class Startup", false)]
    [Arguments("class Startup : FactoryA", "class Startup : FactoryA", true)]
    public async Task An_Initializer_Whose_Type_Has_Another_Base_Keeps_No_Registration(string before, string after, bool kept)
    {
        // Create reads the same, but binds to the method that the new base declares.
        string Version(string head, string body) => head + " { internal static void Register() { Registry.Register<Widget>(Create); " + body + " } }" + (head.StartsWith("class Outer") ? " }" : "");
        var source = new SourceImpact();
        source.Read("Code.cs", Version(before, ""), Version(after, "Registry.Register<Gadget>(Create);"), true);
        var key = before.StartsWith("class Outer") ? "Outer.Startup::Register" : "Startup::Register";
        await Assert.That(source.Touched.Kept[key].Count != 0).IsEqualTo(kept);
    }

    [Test]
    [Arguments("[System.Runtime.CompilerServices.ModuleInitializer]", true)]
    [Arguments("[System.Runtime.CompilerServices.ModuleInitializerAttribute]", true)]
    [Arguments("[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]", false)]
    [Arguments("", false)]
    public async Task A_Generated_Initializer_That_Was_Renamed_May_Have_Dropped_Anything(string attribute, bool mayHaveDropped)
    {
        // Only a renamed or removed [ModuleInitializer] can have dropped startup registrations that another
        // initializer cannot match. Removing a helper method (like MessagePack's ThrowNullValueForNonNullableMember
        // when a renamed type's old name is reused for a slimmer type) must not poison unrelated initializers (#8206).
        var source = new SourceImpact();
        source.RecordDropped(
            CSharpSyntaxTree.ParseText($"static class Startup {{ {attribute} internal static void Initialize() {{ Registry.Register<Widget>(F); Registry.Register<Gadget>(F); }} }}").GetRoot(),
            CSharpSyntaxTree.ParseText($"static class Startup {{ {attribute} internal static void Register() {{ Registry.Register<Widget>(F); }} }}").GetRoot());
        await Assert.That(source.Touched.MayHaveDropped).IsEqualTo(mayHaveDropped);
        // The removed method's own key is still marked dropped so another overload or partial declaration with that key cannot narrow.
        await Assert.That(source.Touched.Dropped).Contains("Startup::Initialize");
    }

    [Test]
    public async Task A_Removed_Overload_Of_A_Generated_Dispatcher_Marks_Its_Key_Dropped_Without_Poisoning_Other_Initializers()
    {
        var source = new SourceImpact();
        source.RecordDropped(
            CSharpSyntaxTree.ParseText("""
                static class Factory
                {
                    public static object? Create(System.Type type) { if (type == typeof(Widget)) return new Widget(); return null; }
                    public static object? Create(System.Type type, int extra) { if (type == typeof(Gadget)) return new Gadget(); return null; }
                }
                """).GetRoot(),
            CSharpSyntaxTree.ParseText("""
                static class Factory
                {
                    public static object? Create(System.Type type) { if (type == typeof(Widget)) return new Widget(); return null; }
                }
                """).GetRoot());
        await Assert.That(source.Touched.MayHaveDropped).IsFalse();
        await Assert.That(source.Touched.Dropped).Contains("Factory::Create");
        await Assert.That(source.Touched.Kept["Factory::Create"]).IsEmpty();
    }

    [Test]
    public async Task An_Ambiguous_Generated_Key_That_Dropped_A_Branch_Stays_Dropped()
    {
        // Two explicit implementations share the key Factory::Create and the same parameters, so the comparison cannot tell
        // which one dropped the Gadget branch. The drop must survive as a signal on the key instead of being discarded.
        const string code = """
            class Factory : I1, I2
            {
                object? I1.Create(System.Type type) { if (type == typeof(Widget)) return new Widget(); return null; }
                object? I2.Create(System.Type type) { BODY }
            }
            """;
        var source = new SourceImpact();
        source.RecordDropped(
            CSharpSyntaxTree.ParseText(code.Replace("BODY", "if (type == typeof(Gadget)) return new Gadget(); return null;")).GetRoot(),
            CSharpSyntaxTree.ParseText(code.Replace("BODY", "return null;")).GetRoot());
        await Assert.That(source.Touched.Dropped).Contains("Factory::Create");
        await Assert.That(source.Touched.DroppedTypes.ContainsKey("Factory::Create")).IsFalse();
        await Assert.That(source.Touched.Kept["Factory::Create"]).IsEmpty();
    }

    [Test]
    public async Task Declared_Members_Of_Top_Level_Statements_Include_The_Entry_Point()
    {
        var tree = CSharpSyntaxTree.ParseText("System.Console.WriteLine(1); static class Helper { public static void Run() { } }");
        var compilation = CSharpCompilation.Create("App", [tree], References, new CSharpCompilationOptions(OutputKind.ConsoleApplication));
        var members = Reachability.DeclaredMembers(compilation.GetSemanticModel(tree), CancellationToken.None).ToArray();
        await Assert.That(members).Contains(SourceImpact.TopLevelEntryPoint);
        await Assert.That(members).Contains("Helper::Run");
    }

    [Test]
    public async Task Only_The_Executing_Test_Host_Starts_From_Its_Own_Entry_Point()
    {
        // Test host A has top-level statements. Test host B references A and has an explicit Main, so it never runs A's entry point.
        var platform = CSharpCompilation.Create("Microsoft.Testing.Platform", [CSharpSyntaxTree.ParseText("namespace Microsoft.Testing.Platform { public class Host { } }")],
            References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)).ToMetadataReference();
        var a = CSharpCompilation.Create("A", [CSharpSyntaxTree.ParseText(Usings + App + """
            Environment.SetEnvironmentVariable("MODE", "new");
            namespace A { public class ATests { [Test] public void Check() { } } }
            """)], [.. References, platform], new CSharpCompilationOptions(OutputKind.ConsoleApplication));
        var b = CSharpCompilation.Create("B", [CSharpSyntaxTree.ParseText(Usings + """
            namespace B
            {
                static class Entry { static void Main() { } }
                public class BTests { [Test] public void Check() => _ = new A.ATests(); }
            }
            """)], [.. References, platform, a.ToMetadataReference()], new CSharpCompilationOptions(OutputKind.ConsoleApplication));
        var reach = new Reachability();
        reach.Merge("A", Reachability.Index(a.GetSemanticModel(a.SyntaxTrees[0])));
        reach.Merge("B", Reachability.Index(b.GetSemanticModel(b.SyntaxTrees[0])));
        var touched = new Reachability.Touched();
        touched.Members.Add(Reachability.EntryPointKey("A"));
        await Assert.That(reach.Follow("A.ATests", "Check", ["A"], new HashSet<string>(), touched, hosts: ["A"]).Hit).IsEqualTo(Reachability.EntryPointKey("A"));
        await Assert.That(reach.Follow("B.BTests", "Check", ["B", "A"], new HashSet<string>(), touched, hosts: ["B"]).Hit).IsNull();
    }

    [Test]
    [Arguments("in the same file", "Registry.Register<Widget>(Create);", "", "UsesWidget")]
    [Arguments("in another part of the partial type", "", "Registry.Register<Widget>(Create);", "UsesWidget")]
    [Arguments("qualified by the type", "Registry.Register<Widget>(Startup.Create);", "", "UsesWidget")]
    [Arguments("of another type with the same name", "Registry.Register<Gadget>(Other.Create);", "", "")]
    public async Task Removing_A_Generated_Helper_Rebinds_Code_That_Still_Names_It(string scenario, string here, string elsewhere, string expected)
    {
        // With Startup.Create removed, Create names Base.Create, another factory, though the code reads the same.
        const string generated = """
            partial class Startup : Base
            {
                [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() { REGISTER }
                HELPER
            }
            """;
        var before = Usings + generated.Replace("REGISTER", here).Replace("HELPER", "internal static new Widget Create() => new Widget();");
        var after = Usings + generated.Replace("REGISTER", here).Replace("HELPER", "");
        var other = Usings + """
            partial class Startup
            {
                [System.Runtime.CompilerServices.ModuleInitializer] internal static void RegisterMore() { REGISTER }
            }
            """.Replace("REGISTER", elsewhere);
        var source = new SourceImpact();
        source.RecordDropped(CSharpSyntaxTree.ParseText(before).GetRoot(), CSharpSyntaxTree.ParseText(after).GetRoot());
        await Assert.That(source.Touched.MayHaveDropped).IsFalse();

        var code = Usings + App + """
            class Widget { } class Gadget { }
            class Base { internal static Widget Create() { App.Changed(); return new Widget(); } }
            static class Other { internal static Gadget Create() => new Gadget(); }
            class Tests { [Test] public void UsesWidget() => Registry.Resolve<Widget>(); [Test] public void UsesGadget() => Registry.Resolve<Gadget>(); }
            """;
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(code), CSharpSyntaxTree.ParseText(after), CSharpSyntaxTree.ParseText(other)],
            References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        await Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        source.ResolveRemovedGenerated(compilation);
        var reach = new Reachability();
        foreach (var tree in compilation.SyntaxTrees)
        {
            reach.Merge("Fixture", Reachability.Index(compilation.GetSemanticModel(tree)));
        }

        var kept = new[] { "UsesWidget", "UsesGadget" }.Where(test => reach.Follow("Tests", test, ["Fixture"], source.Changed, source.Touched).Hit != null);
        await Assert.That(string.Join(",", kept)).IsEqualTo(expected).Because(scenario);
    }

    [Test]
    [Arguments("using static", "using static Factories;", true)]
    [Arguments("global using static", "", true)]
    [Arguments("no import", "", false)]
    public async Task Removing_A_Generated_Helper_Rebinds_Calls_Through_A_Static_Import(string scenario, string directive, bool rebound)
    {
        // Startup imports the generated Factories and a Fallback; with Factories.Create removed, Create() picks Fallback.Create.
        var generated = """
            static partial class Factories
            {
                HELPER
            }
            """;
        var before = Usings + generated.Replace("HELPER", "internal static Widget Create() => new Widget();");
        var after = Usings + generated.Replace("HELPER", "internal static void Other() { }");
        var startup = Usings + directive + """

            using static Fallback;
            static class Startup
            {
                [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.Register<Widget>(() => Create());
            }
            """;
        var source = new SourceImpact();
        source.RecordDropped(CSharpSyntaxTree.ParseText(before).GetRoot(), CSharpSyntaxTree.ParseText(after).GetRoot());

        // A global using comes before the other directives of its file.
        var code = (scenario == "global using static" ? "global using static Factories;\n" : "") + Usings + App + """
            class Widget { }
            static class Fallback { internal static Widget Create(int value = 0) { App.Changed(); return new Widget(); } }
            class Tests { [Test] public void UsesWidget() => Registry.Resolve<Widget>(); }
            """;

        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(code), CSharpSyntaxTree.ParseText(after), CSharpSyntaxTree.ParseText(startup)],
            References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        await Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty().Because(scenario);
        source.ResolveRemovedGenerated(compilation);
        await Assert.That(source.Touched.Members.Contains("Startup::Register")).IsEqualTo(rebound).Because(scenario);
    }

    [Test]
    [Arguments("a removed extension method", "", "internal static Widget Create(this string value) => new Widget();", "", true)]
    [Arguments("a removed method that was not an extension", "", "internal static Widget Create(string value) => new Widget();", "", false)]
    [Arguments("a removed extension of an imported namespace", "Gen", "internal static Widget Create(this string value) => new Widget();", "using Gen;", true)]
    [Arguments("a removed extension of a namespace not in scope", "Gen", "internal static Widget Create(this string value) => new Widget();", "", false)]
    [Arguments("a removed extension of a namespace imported relatively", "Outer.Gen", "internal static Widget Create(this string value) => new Widget();", "namespace Outer { using Gen; }", true)]
    public async Task Removing_A_Generated_Extension_Method_Rebinds_Extension_Calls_Of_Its_Name(string scenario, string space, string helper, string directive, bool rebound)
    {
        // With GeneratedFactories.Create removed, "".Create() picks FallbackFactories.Create(this object), though it reads the same.
        var generated = "static class GeneratedFactories { HELPER internal static void Other() { } }";
        if (space.Length > 0)
        {
            generated = $"namespace {space} {{ {generated} }}";
        }

        var before = Usings + generated.Replace("HELPER", helper);
        var after = Usings + generated.Replace("HELPER", "");
        var source = new SourceImpact();
        source.RecordDropped(CSharpSyntaxTree.ParseText(before).GetRoot(), CSharpSyntaxTree.ParseText(after).GetRoot());

        const string declarations = """
            class Widget { }
            static class FallbackFactories { internal static Widget Create(this object value) { App.Changed(); return new Widget(); } }
            static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.Register<Widget>(() => "".Create()); }
            """;
        // A directive in a namespace block names its namespace relative to that block.
        var code = directive.StartsWith("namespace ", StringComparison.Ordinal)
            ? Usings + App + directive.Replace("}", declarations + "}")
            : directive + "\n" + Usings + App + declarations;
        var registerKey = directive.StartsWith("namespace ", StringComparison.Ordinal) ? "Outer.Startup::Register" : "Startup::Register";
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(code), CSharpSyntaxTree.ParseText(after)], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        await Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty().Because(scenario);
        source.ResolveRemovedGenerated(compilation);
        await Assert.That(source.Touched.Members.Contains(registerKey)).IsEqualTo(rebound).Because(scenario);
    }

    [Test]
    [Arguments("Deconstruct", "internal static void Deconstruct(this string value, out int a, out int b) { a = 0; b = 0; }", true)]
    [Arguments("GetEnumerator", "internal static System.Collections.Generic.IEnumerator<int> GetEnumerator(this string value) { yield break; }", true)]
    [Arguments("GetAwaiter", "internal static System.Runtime.CompilerServices.TaskAwaiter GetAwaiter(this string value) => default;", true)]
    [Arguments("a named helper", "internal static void Helper(this string value) { }", false)]
    public async Task Removing_A_Generated_Method_That_CSharp_Calls_Implicitly_May_Have_Changed_Anything(string scenario, string helper, bool mayHaveDropped)
    {
        // var (a, b) = "", foreach and await call these without naming them, so no name tells where code binds to another one now.
        const string generated = "static class Extensions { HELPER internal static void Other() { } }";
        var source = new SourceImpact();
        source.RecordDropped(CSharpSyntaxTree.ParseText(generated.Replace("HELPER", helper)).GetRoot(), CSharpSyntaxTree.ParseText(generated.Replace("HELPER", "")).GetRoot());
        await Assert.That(source.Touched.MayHaveDropped).IsEqualTo(mayHaveDropped).Because(scenario);
    }

    [Test]
    public async Task A_Local_That_Hides_A_Removed_Generated_Method_Is_Not_Rebound()
    {
        // The local Create hides Factories.Create, which the file imports, so it never named the removed method.
        const string generated = "static class Factories { HELPER internal static void Other() { } }";
        var before = Usings + generated.Replace("HELPER", "internal static Widget Create() => new Widget();");
        var after = Usings + generated.Replace("HELPER", "");
        var source = new SourceImpact();
        source.RecordDropped(CSharpSyntaxTree.ParseText(before).GetRoot(), CSharpSyntaxTree.ParseText(after).GetRoot());

        var code = "using static Factories;\n" + Usings + """
            class Widget { }
            static class Startup
            {
                [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() { Func<Widget> Create = () => new Widget(); Registry.Register<Widget>(() => Create()); }
                internal static void Run(Func<Widget> Create) => Create();
            }
            """;
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(code), CSharpSyntaxTree.ParseText(after)], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        await Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        source.ResolveRemovedGenerated(compilation);
        await Assert.That(source.Touched.Members).IsEmpty();
    }

    [Test]
    public async Task Removing_A_Generated_Helper_Rebinds_A_Call_To_An_Inherited_Delegate_Property()
    {
        // With Startup.Create() removed, Create() invokes the Func that Base.Create returns, though it reads the same.
        const string generated = """
            class Startup : Base
            {
                [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.Register<Widget>(() => Create());
                HELPER
            }
            """;
        var before = Usings + generated.Replace("HELPER", "internal static new Widget Create() => new Widget();");
        var after = Usings + generated.Replace("HELPER", "");
        var source = new SourceImpact();
        source.RecordDropped(CSharpSyntaxTree.ParseText(before).GetRoot(), CSharpSyntaxTree.ParseText(after).GetRoot());

        var code = Usings + App + """
            class Widget { }
            class Base { internal static Func<Widget> Create => () => { App.Changed(); return new Widget(); }; }
            """;
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(code), CSharpSyntaxTree.ParseText(after)], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        await Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        source.ResolveRemovedGenerated(compilation);
        await Assert.That(source.Touched.Members).Contains("Startup::Register");
    }

    [Test]
    [Arguments("a constructor that no longer runs code", "Factory() { App.Other(); }", "Factory() { }", true)]
    [Arguments("a changed static initializer", "static readonly int Count = 1;", "static readonly int Count = 2;", true)]
    [Arguments("a changed method", "public void Handle() => App.Other();", "public void Handle() { }", false)]
    [Arguments("a comment in the constructor", "Factory() { }", "Factory() { /* none */ }", false)]
    [Arguments("a changed constant", "const int Count = 1;", "const int Count = 2;", false)]
    public async Task An_Edit_Of_How_A_Type_Is_Created_Is_Recorded(string scenario, string before, string after, bool initialized)
    {
        const string code = "namespace Lib; sealed class Factory { public static readonly Factory Instance = new Factory(); MEMBER }";
        var source = new SourceImpact();
        source.Read("Factory.cs", code.Replace("MEMBER", before), code.Replace("MEMBER", after), true);
        await Assert.That(source.Touched.Initialized.Contains("Lib.Factory")).IsEqualTo(initialized).Because(scenario);
    }

    [Test]
    [Arguments("a deleted file with a part of the type", "partial class Factory { public Factory() { System.Console.WriteLine(); } }", null)]
    [Arguments("a part of the type removed from a file", "partial class Factory { public Factory() { System.Console.WriteLine(); } } class Other { }", "class Other { }")]
    [Arguments("an added file with a constructor that new Factory() binds to now", null, "partial class Factory { public Factory() { } }")]
    [Arguments("a part of the type added to a file", "class Other { }", "partial class Factory { public Factory() { } } class Other { }")]
    public async Task Initialization_That_Only_One_Version_Has_Is_Recorded(string scenario, string? before, string? after)
    {
        // The rest of Factory lives on in another file, so creating it runs another constructor now.
        var source = new SourceImpact();
        source.Read("Part.cs", before, after, true);
        await Assert.That(source.Touched.Initialized).Contains("Factory").Because(scenario);
    }

    [Test]
    [Arguments(false, "")]
    [Arguments(true, "Startup::Register")]
    public async Task A_Registered_Factory_Whose_Creation_Changed_Counts_For_Every_Test(bool initialized, string hit)
    {
        // The edit may have removed code from the constructor that ran as the module initializer read Factory.Instance.
        var code = Usings + App + """
            class Widget { }
            sealed class Factory : IHandler { public static readonly Factory Instance = new Factory(); Factory() { } public void Handle() => App.Changed(); }
            static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.RegisterWith<Widget>(Factory.Instance); }
            class Tests { [Test] public void Check() { } }
            """;
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(code)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var reach = new Reachability();
        reach.Merge("Fixture", Reachability.Index(compilation.GetSemanticModel(compilation.SyntaxTrees[0])));
        var touched = new Reachability.Touched();
        if (initialized)
        {
            touched.Initialized.Add("Factory");
        }

        await Assert.That(reach.Follow("Tests", "Check", ["Fixture"], new HashSet<string> { "Factory::.ctor" }, touched).Hit ?? "").IsEqualTo(hit);
    }

    [Test]
    [Arguments(false, null)]
    [Arguments(true, "Startup")]
    public async Task A_Registration_Whose_Names_Can_Bind_Elsewhere_Counts_For_Every_Test(bool rebound, string? hit)
    {
        // A changed alias can make Register<Target> name another type, so the type it registered before is gone.
        var code = Usings + App + """
            class Widget { } class Gadget { }
            static class Startup { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => Registry.Register<Widget>(() => new Widget()); }
            class Tests { [Test] public void Check() { } }
            """;
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(code)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var reach = new Reachability();
        reach.Merge("Fixture", Reachability.Index(compilation.GetSemanticModel(compilation.SyntaxTrees[0])));
        var touched = new Reachability.Touched();
        touched.Types.Add("Startup");
        if (rebound)
        {
            touched.Rebound.Add("Startup");
        }

        await Assert.That(reach.Follow("Tests", "Check", ["Fixture"], new HashSet<string>(), touched).Hit).IsEqualTo(hit);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_Registration_Of_Only_Library_Types_Leaves_The_Initializer_Registration_Only(bool harvested)
    {
        // MessagePack 4 also registers the collections that a message type uses, which hold no type of the repository.
        var code = Usings + App + """
            namespace Lib { public sealed class Summary { public List<Guid> Ids { get; set; } = []; } }
            namespace MessagePack.Generated
            {
                internal sealed class GeneratedMessagePackFormatterFactory : MessagePack.MessagePackFormatterFactory
                {
                    public static readonly GeneratedMessagePackFormatterFactory Instance = new GeneratedMessagePackFormatterFactory();
                    GeneratedMessagePackFormatterFactory() { }
                }
                internal static class GeneratedMessagePackRegistration
                {
                    [System.Runtime.CompilerServices.ModuleInitializer]
                    internal static void Register()
                    {
                        MessagePack.SourceGeneratedFormatterFactory.Instance.Register<global::Lib.Summary>(GeneratedMessagePackFormatterFactory.Instance);
                        HARVESTED
                    }
                }
            }
            class Tests { [Test] public void Check() { } [Test] public void Writes() => MessagePack.MessagePackSerializer.Serialize(new Lib.Summary()); }
            """.Replace("HARVESTED", harvested
                ? "MessagePack.SourceGeneratedFormatterFactory.Instance.RegisterHarvested<global::System.Collections.Generic.List<global::System.Guid>>(GeneratedMessagePackFormatterFactory.Instance);"
                : "");
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(code)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var part = Reachability.Index(compilation.GetSemanticModel(compilation.SyntaxTrees[0]));
        var initializer = part.Members["MessagePack.Generated.GeneratedMessagePackRegistration::Register"];
        await Assert.That(initializer.OnlyRegisters).IsTrue();
        await Assert.That(initializer.Ordinary).IsFalse();
        // It hands the library the factory that the registration of Summary hands it too, so it counts for Summary.
        await Assert.That(initializer.Registers["Lib.Summary"]).Count().IsEqualTo(harvested ? 2 : 1);
        var reach = new Reachability();
        reach.Merge("Fixture", part);
        // A changed message type, such as a renamed key, only matters to the tests that use it.
        var touched = new Reachability.Touched();
        touched.Types.Add("Lib.Summary");
        await Assert.That(reach.Follow("Tests", "Check", ["Fixture"], new HashSet<string>(), touched).Hit).IsNull();
        await Assert.That(reach.Follow("Tests", "Writes", ["Fixture"], new HashSet<string>(), touched).Hit).IsNotNull();
    }

    [Test]
    [Arguments("an added message type", "Check", false)]
    [Arguments("an added message type", "Writes", false)]
    [Arguments("an added message type", "WritesUnused", true)]
    [Arguments("a changed branch", "Writes", true)]
    [Arguments("an added branch before the others", "Writes", false)]
    [Arguments("a dropped branch", "Writes", true)]
    public async Task An_Added_Message_Type_Only_Changes_The_Branch_Of_The_Factory_For_It(string edit, string test, bool hit)
    {
        // MessagePack 4.1.1 writes the factory and the initializer to one file, and an added message type adds a branch to the factory
        // as well as a registration. Tests that serialize other types run neither (#8168).
        const string path = "obj/MessagePack.SourceGenerator/MessagePack.SourceGenerator.Generators.MessagePackGenerator/GeneratedMessagePackFormatterFactory.g.cs";
        const string library = "namespace Lib { public sealed class Summary { } public sealed class SummaryFormatter { } public sealed class OtherFormatter { } }";
        var current = library.Replace("public sealed class OtherFormatter { }", "public sealed class OtherFormatter { } public sealed class Unused { } public sealed class UnusedFormatter { }");
        var source = new SourceImpact { Reach = new() };
        source.Read("Lib.cs", library, current, true);
        var options = CSharpParseOptions.Default.WithPreprocessorSymbols("NET9_0_OR_GREATER");
        var old = CSharpSyntaxTree.ParseText(Generated(("Summary", "Summary")), options, path);
        var tree = CSharpSyntaxTree.ParseText(edit switch
        {
            "a changed branch" => Generated(("Summary", "Other"), ("Unused", "Unused")),
            "an added branch before the others" => Generated(("Unused", "Unused"), ("Summary", "Summary")),
            "a dropped branch" => Generated(("Unused", "Unused")),
            _ => Generated(("Summary", "Summary"), ("Unused", "Unused"))
        }, options, path);
        var compilation = CSharpCompilation.Create("Fixture",
            [
                CSharpSyntaxTree.ParseText(Usings + App + current, options, "Lib.cs"),
                CSharpSyntaxTree.ParseText(Usings + "class Tests { [Test] public void Check() { } [Test] public void Writes() => MessagePack.MessagePackSerializer.Serialize(new Lib.Summary()); }", options, "Tests.cs"),
                CSharpSyntaxTree.ParseText(Usings + "class UnusedTests { [Test] public void WritesUnused() => MessagePack.MessagePackSerializer.Serialize(new Lib.Unused()); }", options, "UnusedTests.cs"),
                tree
            ], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var errors = compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        await Assert.That(errors).IsEmpty();
        var generated = new HashSet<string> { path };
        var (index, _) = WorkspaceAnalysis.Refresh(compilation, null, WorkspaceAnalysis.HashFiles(compilation, default), default, reachable: true, generated: generated);
        foreach (var (file, part) in index.Files)
        {
            source.MergeFile("Fixture", part.Index, part.Reach ?? [], null, file == path ? path : null, compilation);
        }

        source.ResolveRebinds(new Dictionary<string, HashSet<string>>
        {
            [path] = old.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.SimpleNameSyntax>().Select(name => name.Identifier.ValueText).ToHashSet(StringComparer.Ordinal)
        });
        // What WorkspaceAnalysis.ChangedGeneratedAsync records for output that differs from that of the merge base.
        source.RecordDropped(old.GetRoot(), tree.GetRoot());
        source.RecordInitialization(old.GetRoot(), tree.GetRoot());
        source.CompareGenerated(path, old, tree);
        WorkspaceAnalysis.ResolveChanges(source, compilation, generated, default);
        var reached = source.Reach.Follow(test == "WritesUnused" ? "UnusedTests" : "Tests", test, ["Fixture"], source.Changed, source.Touched);
        await Assert.That(reached.Hit is not null).IsEqualTo(hit).Because($"{edit}: {reached.Hit}");

        static string Generated(params (string Type, string Formatter)[] types) => """
            // <auto-generated/>
            #nullable enable annotations
            namespace MessagePack.Generated
            {
                internal sealed class GeneratedMessagePackFormatterFactory : MessagePack.MessagePackFormatterFactory
                {
                    public static readonly GeneratedMessagePackFormatterFactory Instance = new GeneratedMessagePackFormatterFactory();
                    GeneratedMessagePackFormatterFactory() { }
                    #if NET9_0_OR_GREATER
                    public override object? CreateFormatter(global::System.Type type)
                    #else
                    public object? CreateFormatter(global::System.Type type)
                    #endif
                    {
            BRANCHES
                        return null;
                    }
                    public object? CreateFormatter(global::System.Type writeBufferType, global::System.Type valueType)
                    {
                        #if NET9_0_OR_GREATER
                        return null;
                        #else
                        return CreateFormatter(valueType);
                        #endif
                    }
                }
                internal static class GeneratedMessagePackRegistration
                {
                    [global::System.Runtime.CompilerServices.ModuleInitializer]
                    internal static void Register()
                    {
            REGISTRATIONS
                    }
                }
            }
            """.Replace("BRANCHES", string.Join("\n", types.Select(type => $"            if (type == typeof(global::Lib.{type.Type})) return new global::Lib.{type.Formatter}Formatter();")))
            .Replace("REGISTRATIONS", string.Join("\n", types.Select(type =>
                $"            MessagePack.SourceGeneratedFormatterFactory.Instance.Register<global::Lib.{type.Type}>(GeneratedMessagePackFormatterFactory.Instance);")));
    }

    [Test]
    [Arguments("Check", false)]
    [Arguments("Writes", true)]
    [Arguments("WritesUnused", true)]
    public async Task An_Added_Message_Type_That_Changes_The_Bucket_Count_Only_Keeps_Tests_That_Ask_The_Factory(string test, bool hit)
    {
        // MessagePack 4.1.1 spreads the branches of the factory over bucket methods. One more message type can add a bucket, which
        // changes the constant and moves other types to another bucket (#8214). Only code that asks the factory for a type runs that.
        const string path = "obj/MessagePack.SourceGenerator/MessagePack.SourceGenerator.Generators.MessagePackGenerator/GeneratedMessagePackFormatterFactory.g.cs";
        const string library = "namespace Lib { public sealed class Summary { } public sealed class SummaryFormatter { } public sealed class Other { } public sealed class OtherFormatter { } }";
        var current = library.Replace("public sealed class OtherFormatter { }", "public sealed class OtherFormatter { } public sealed class Unused { } public sealed class UnusedFormatter { }");
        var source = new SourceImpact { Reach = new() };
        source.Read("Lib.cs", library, current, true);
        var options = CSharpParseOptions.Default.WithPreprocessorSymbols("NET9_0_OR_GREATER");
        var old = CSharpSyntaxTree.ParseText(Generated(["Other", "Summary"]), options, path);
        // Summary moves to the new bucket.
        var tree = CSharpSyntaxTree.ParseText(Generated(["Other", "Unused"], ["Summary"]), options, path);
        var compilation = CSharpCompilation.Create("Fixture",
            [
                CSharpSyntaxTree.ParseText(Usings + App + current, options, "Lib.cs"),
                CSharpSyntaxTree.ParseText(Usings + "class Tests { [Test] public void Check() { } [Test] public void Writes() => MessagePack.MessagePackSerializer.Serialize(new Lib.Summary()); }", options, "Tests.cs"),
                CSharpSyntaxTree.ParseText(Usings + "class UnusedTests { [Test] public void WritesUnused() => MessagePack.MessagePackSerializer.Serialize(new Lib.Unused()); }", options, "UnusedTests.cs"),
                tree
            ], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        await Assert.That(compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = new HashSet<string> { path };
        var (index, _) = WorkspaceAnalysis.Refresh(compilation, null, WorkspaceAnalysis.HashFiles(compilation, default), default, reachable: true, generated: generated);
        foreach (var (file, part) in index.Files)
        {
            source.MergeFile("Fixture", part.Index, part.Reach ?? [], null, file == path ? path : null, compilation);
        }

        source.ResolveRebinds(new Dictionary<string, HashSet<string>>
        {
            [path] = old.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.SimpleNameSyntax>().Select(name => name.Identifier.ValueText).ToHashSet(StringComparer.Ordinal)
        });
        source.RecordDropped(old.GetRoot(), tree.GetRoot());
        source.RecordInitialization(old.GetRoot(), tree.GetRoot());
        source.CompareGenerated(path, old, tree);
        WorkspaceAnalysis.ResolveChanges(source, compilation, generated, default);
        var reached = source.Reach.Follow(test == "WritesUnused" ? "UnusedTests" : "Tests", test, ["Fixture"], source.Changed, source.Touched);
        await Assert.That(reached.Hit is not null).IsEqualTo(hit).Because($"{test}: {reached.Hit}");
        if (!hit)
        {
            await Assert.That(reached.Unknown).IsNull().Because(test);
        }

        static string Generated(params string[][] buckets) => """
            // <auto-generated/>
            #nullable enable annotations
            namespace MessagePack.Generated
            {
                internal sealed class GeneratedMessagePackFormatterFactory : MessagePack.MessagePackFormatterFactory
                {
                    public static readonly GeneratedMessagePackFormatterFactory Instance = new GeneratedMessagePackFormatterFactory();
                    GeneratedMessagePackFormatterFactory() { }
                    public override object? CreateFormatter(global::System.Type type)
                    {
                        var bucket = (int)(MessagePackTypeHash(type) % (uint)MessagePackBucketCount);
                        var formatter = MessagePackCreateFormatterInBucket(bucket, type);
                        if (formatter != null) return formatter;
                        for (int i = 0; i < MessagePackBucketCount; i++)
                        {
                            if (i == bucket) continue;
                            formatter = MessagePackCreateFormatterInBucket(i, type);
                            if (formatter != null) return formatter;
                        }
                        return null;
                    }
                    const int MessagePackBucketCount = COUNT;
                    static object? MessagePackCreateFormatterInBucket(int bucket, global::System.Type type)
                    {
                        switch (bucket)
                        {
            CASES
                        }
                        return null;
                    }
            BUCKETS
                    static uint MessagePackTypeHash(global::System.Type type) => (uint)type.Name.Length;
                }
                internal static class GeneratedMessagePackRegistration
                {
                    [global::System.Runtime.CompilerServices.ModuleInitializer]
                    internal static void Register()
                    {
            REGISTRATIONS
                    }
                }
            }
            """.Replace("COUNT", buckets.Length.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Replace("CASES", string.Join("\n", buckets.Select((_, i) => $"                case {i}: return MessagePackBucket{i}(type);")))
            .Replace("BUCKETS", string.Join("\n", buckets.Select((types, i) => $$"""
                        static object? MessagePackBucket{{i}}(global::System.Type type)
                        {
                {{string.Join("\n", types.Select(type => $"            if (type == typeof(global::Lib.{type})) return new global::Lib.{type}Formatter();"))}}
                            return null;
                        }
                """)))
            .Replace("REGISTRATIONS", string.Join("\n", buckets.SelectMany(types => types).Order(StringComparer.Ordinal).Select(type =>
                $"            MessagePack.SourceGeneratedFormatterFactory.Instance.Register<global::Lib.{type}>(GeneratedMessagePackFormatterFactory.Instance);")));
    }

    [Test]
    [Arguments("a changed alias", "namespace G { using V = System.Int32; class C { public static bool M() => typeof(V) == typeof(int); } }",
        "namespace G { using V = System.Int64; class C { public static bool M() => typeof(V) == typeof(int); } }", false)]
    [Arguments("a changed #nullable directive", "#nullable enable\nclass C { public static string M() => \"\"; }",
        "#nullable disable\nclass C { public static string M() => \"\"; }", false)]
    [Arguments("a moved #nullable directive", "class C {\n#nullable enable\npublic static string A() => \"\";\npublic static string B() => \"\"; }",
        "class C {\npublic static string A() => \"\";\n#nullable enable\npublic static string B() => \"\"; }", false)]
    [Arguments("a #nullable directive moved between equal tokens", "class C { public static (\n#nullable disable\nstring, string) M() => default; }",
        "class C { public static (string,\n#nullable disable\nstring) M() => default; }", false)]
    [Arguments("a #nullable directive moved to a generic type of the same name",
        "class C {\n#nullable disable\npublic static string M() => \"\"; }\nclass C<T> {\npublic static string M() => \"\"; }",
        "class C {\npublic static string M() => \"\"; }\nclass C<T> {\n#nullable disable\npublic static string M() => \"\"; }", false)]
    [Arguments("a #nullable directive moved to another delegate", "#nullable disable\ndelegate string A();\ndelegate string B();",
        "delegate string A();\n#nullable disable\ndelegate string B();", false)]
    [Arguments("a #nullable directive moved to another indexer", "class C {\n#nullable disable\npublic string this[int i] => \"\";\npublic string this[long i] => \"\"; }",
        "class C {\npublic string this[int i] => \"\";\n#nullable disable\npublic string this[long i] => \"\"; }", false)]
    [Arguments("a #nullable directive moved to another operator", "class C {\n#nullable disable\npublic static string operator +(C a, C b) => \"\";\npublic static string operator -(C a, C b) => \"\"; }",
        "class C {\npublic static string operator +(C a, C b) => \"\";\n#nullable disable\npublic static string operator -(C a, C b) => \"\"; }", false)]
    [Arguments("a #nullable directive moved to the checked operator", "class C {\n#nullable disable\npublic static string operator +(C a, C b) => \"\";\npublic static string operator checked +(C a, C b) => \"\"; }",
        "class C {\npublic static string operator +(C a, C b) => \"\";\n#nullable disable\npublic static string operator checked +(C a, C b) => \"\"; }", false)]
    [Arguments("a #nullable directive moved to another explicit implementation", "interface I1 { string this[int i] { get; } } interface I2 { string this[int i] { get; } }\nclass C : I1, I2 {\n#nullable disable\nstring I1.this[int i] => \"\";\nstring I2.this[int i] => \"\"; }",
        "interface I1 { string this[int i] { get; } } interface I2 { string this[int i] { get; } }\nclass C : I1, I2 {\nstring I1.this[int i] => \"\";\n#nullable disable\nstring I2.this[int i] => \"\"; }", false)]
    [Arguments("a changed body under a stable directive", "#nullable enable\nclass C { public static string M() => \"a\"; }",
        "#nullable enable\nclass C { public static string M() => \"b\"; }", true)]
    public async Task Generated_Output_Is_Compared_By_Declaration_Only_When_They_Tell_What_Changed(string scenario, string before, string after, bool precise)
    {
        const string path = "obj/Gen/Gen.Generator/C.g.cs";
        var source = new SourceImpact();
        source.CompareGenerated(path, CSharpSyntaxTree.ParseText(before, path: path), CSharpSyntaxTree.ParseText(after, path: path));
        var changes = source.TakeGeneratedChanges(path);
        await Assert.That(changes is not null).IsEqualTo(precise).Because(scenario);
        if (precise)
        {
            await Assert.That(changes!.Value.Members).IsEquivalentTo(["C::M"]).Because(scenario);
            await Assert.That(changes.Value.Types).IsEmpty().Because(scenario);
        }
    }

    [Test]
    [Arguments("a conditional indexer", "static int M(Grid? grid) => grid?[0] ?? 0;", true)]
    [Arguments("a collection expression", "static Bag M() => [1];", true)]
    [Arguments("a collection expression with an inherited Add", "static DerivedBag M() => [1];", true)]
    [Arguments("a collection expression with an extension Add", "static ExtensionBag M() => [1];", true)]
    [Arguments("a collection expression whose instance Add cannot take the element", "static TextBag M() => [1];", true)]
    [Arguments("a collection expression whose instance Add takes the element", "static TextBag M() => [\"a\"];", false)]
    [Arguments("a collection expression whose instance Add takes the element by ref", "static RefBag M() => [1];", true)]
    [Arguments("a collection expression of constants that convert", "static List<byte> M() => [1, 2];", false)]
    [Arguments("a collection expression with null", "static List<string?> M() => [null, \"a\"];", false)]
    [Arguments("a collection expression with a spread", "static List<long> M(int[] items) => [..items];", false)]
    [Arguments("a collection expression whose instance Add is private", "static PrivateBag M() => [1];", true)]
    [Arguments("a collection expression of a list", "static List<int> M() => [1];", false)]
    [Arguments("a collection expression of a span", "static int M() { System.ReadOnlySpan<int> span = [1]; return span.Length; }", false)]
    [Arguments("an indexer given the line", "static int M(Grid grid) => grid[0, 7];", false)]
    [Arguments("no call", "static int M() => 1;", false)]
    public async Task Generated_Output_That_Passes_Its_Line_Counts_Whole(string scenario, string code, bool passes)
    {
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText("""
            using System.Collections;
            using System.Collections.Generic;
            using System.Runtime.CompilerServices;
            class Grid { public int this[int index, [CallerLineNumber] int line = 0] => line; }
            class Bag : IEnumerable<int>
            {
                public void Add(int item, [CallerLineNumber] int line = 0) { }
                public IEnumerator<int> GetEnumerator() => null!;
                IEnumerator IEnumerable.GetEnumerator() => null!;
            }
            class DerivedBag : Bag { }
            class ExtensionBag : IEnumerable<int>
            {
                public IEnumerator<int> GetEnumerator() => null!;
                IEnumerator IEnumerable.GetEnumerator() => null!;
            }
            class TextBag : IEnumerable<object>
            {
                public void Add(string item) { }
                public IEnumerator<object> GetEnumerator() => null!;
                IEnumerator IEnumerable.GetEnumerator() => null!;
            }
            class RefBag : IEnumerable<int>
            {
                public void Add(ref int item) { }
                public IEnumerator<int> GetEnumerator() => null!;
                IEnumerator IEnumerable.GetEnumerator() => null!;
            }
            class PrivateBag : IEnumerable<int>
            {
                private void Add(int item) { }
                public IEnumerator<int> GetEnumerator() => null!;
                IEnumerator IEnumerable.GetEnumerator() => null!;
            }
            static class Extensions
            {
                public static void Add(this PrivateBag bag, int item, [CallerLineNumber] int line = 0) { }
                public static void Add(this RefBag bag, int item, [CallerLineNumber] int line = 0) { }
                public static void Add(this ExtensionBag bag, int item, [CallerLineNumber] int line = 0) { }
                public static void Add(this TextBag bag, int item, [CallerLineNumber] int line = 0) { }
            }
            static class C { CODE }
            """.Replace("CODE", code))], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        await Assert.That(compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)).IsEmpty().Because(scenario);
        await Assert.That(Reachability.PassesCallerInfo(compilation.GetSemanticModel(compilation.SyntaxTrees[0]), default)).IsEqualTo(passes).Because(scenario);
    }

    [Test]
    [Arguments("object?", true)]
    [Arguments("Result", false)]
    public async Task A_Method_That_Dispatches_On_A_Type_Only_Registers_When_Its_Null_Runs_No_Conversion(string returns, bool onlyRegisters)
    {
        // return null; into Result calls the implicit operator, which is code of the repository that runs for every type.
        var code = Usings + App + """
            class Widget { }
            struct Result { public static implicit operator Result(string? text) { App.Changed(); return default; } }
            #nullable enable
            class Factory
            {
                public RETURNS Pick(Type type)
                {
                    if (type == typeof(Widget)) return "widget";
                    return null;
                }
            }
            """.Replace("RETURNS", returns);
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(code)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        await Assert.That(compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var member = Reachability.Index(compilation.GetSemanticModel(compilation.SyntaxTrees[0])).Members["Factory::Pick"];
        await Assert.That(member.OnlyRegisters && !member.Ordinary).IsEqualTo(onlyRegisters);
    }

    [Test]
    [Arguments("AsksByName")]
    [Arguments("AsksByQualifiedName")]
    [Arguments("AsksForABoxedValue")]
    [Arguments("AsksByTypeOf")]
    [Arguments("AsksByTheTypeOfAValue")]
    public async Task A_Branch_For_A_Library_Type_Runs_For_Code_That_Asks_For_It_Without_TypeOf(string test)
    {
        // The branch for int runs for whoever hands the factory typeof(int), also by its name or through a boxed value.
        var code = Usings + App + """
            static class Factory
            {
                public static object? Pick(Type type)
                {
                    if (type == typeof(int)) return Make();
                    return null;
                }
                static object Make() { App.Changed(); return 1; }
            }
            static class Serializer { public static object? Write(object value) => Factory.Pick(value.GetType()); }
            #nullable enable
            class Tests
            {
                [Test] public void AsksByName() => Factory.Pick(Type.GetType("System.Int32")!);
                [Test] public void AsksByQualifiedName() => Factory.Pick(Type.GetType("System.Int32, System.Private.CoreLib")!);
                [Test] public void AsksForABoxedValue() => Serializer.Write(1);
                [Test] public void AsksByTypeOf() => Factory.Pick(typeof(int));
                [Test] public void AsksByTheTypeOfAValue() => Factory.Pick(1.GetType());
            }
            """;
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(code)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        await Assert.That(compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var reach = new Reachability();
        reach.Merge("Fixture", Reachability.Index(compilation.GetSemanticModel(compilation.SyntaxTrees[0])));
        var touched = new Reachability.Touched();
        touched.Types.Add("App");
        await Assert.That(reach.Follow("Tests", test, ["Fixture"], new HashSet<string> { "App::Changed" }, touched).Hit).IsNotNull().Because(test);
    }

    [Test]
    [Arguments("Boxes", "int")]
    [Arguments("HidesAReference", "System.Collections.Generic.List<int>")]
    [Arguments("NamesByString", "long")]
    [Arguments("HandsOnTheTypeOfAString", "string")]
    [Arguments("HandsOnTheTypeOfAnObject", "*")]
    [Arguments("HandsOnTheTypeOfAStringThatMayBeNull", "string")]
    [Arguments("HandsOnTheTypeOfAnObjectThatMayBeNull", "*")]
    [Arguments("HandsOnTheTypeOfANullableValue", "int")]
    [Arguments("HandsOnTheTypeOfANullableValueThatMayBeNull", "int")]
    [Arguments("BoxesANullableValue", "int")]
    [Arguments("CastsAValueToObject", "int")]
    [Arguments("CastsAListToObject", "System.Collections.Generic.List<int>")]
    [Arguments("HandsOnTheTypeOfACovariantArray", "*")]
    [Arguments("HandsOnTheTypeOfAnArrayOfValues", "int[]")]
    [Arguments("HandsOnAnElementType", "*")]
    [Arguments("HandsOnABaseType", "*")]
    [Arguments("HandsOnGenericArguments", "*")]
    [Arguments("NamesByAStringThatVaries", "*")]
    public async Task Code_That_Hands_Over_A_Value_Or_Names_A_Type_Asks_For_Its_Type(string method, string asked)
    {
        // A library that gets the value as object, such as a serializer, asks for its type at run time (#8187 review).
        var code = Usings + """
            class Tests
            {
                void Boxes() => Library.Use(1);
                void HidesAReference() => Library.Use(new List<int>());
                void NamesByString() => Library.Use(Type.GetType("System.Int64")!);
                void HandsOnTheTypeOfAString() => Library.Use("hello".GetType());
                void HandsOnTheTypeOfAnObject(object value) => Library.Use(value.GetType());
                void HandsOnTheTypeOfAStringThatMayBeNull() => Library.Use("hello"?.GetType()!);
                void HandsOnTheTypeOfAnObjectThatMayBeNull(object? value) => Library.Use(value?.GetType()!);
                void HandsOnTheTypeOfANullableValue(int? value) => Library.Use(value.GetType());
                void HandsOnTheTypeOfANullableValueThatMayBeNull(int? value) => Library.Use(value?.GetType()!);
                void BoxesANullableValue(int? value) => Library.Use(value);
                void CastsAValueToObject(int value) => Library.Use((object)value);
                void CastsAListToObject(List<int> value) => Library.Use(value as object);
                void HandsOnTheTypeOfACovariantArray(object[] values) => Library.Use(values.GetType());
                void HandsOnTheTypeOfAnArrayOfValues(int[] values) => Library.Use(values.GetType());
                void HandsOnAnElementType() => Library.Use(typeof(int[]).GetElementType()!);
                void HandsOnABaseType(Type type) => Library.Use(type.BaseType!);
                void HandsOnGenericArguments(Type type) => Library.Use(type.GetGenericArguments()[0]);
                void NamesByAStringThatVaries(string name) => Library.Use(Type.GetType(name)!);
            }
            """;
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(code)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        await Assert.That(compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var member = Reachability.Index(compilation.GetSemanticModel(compilation.SyntaxTrees[0])).Members["Tests::" + method];
        await Assert.That(member.Asks ?? []).Contains(asked).Because(string.Join(", ", member.Asks ?? []));
    }

    [Test]
    [Arguments("HandsOnTheTypeOfAString")]
    [Arguments("ReadsTheNameOfTheTypeOfAString")]
    [Arguments("ComparesTheTypeOfAString")]
    [Arguments("ReadsTheNameOfABaseType")]
    [Arguments("ComparesAnElementType")]
    [Arguments("HandsOnTheTypeOfAStringThatMayBeNull")]
    public async Task Code_That_Hands_On_An_Exact_Type_Or_Only_Reads_A_Type_Asks_For_No_Type_Of_Libraries(string method)
    {
        // Only a type that can be any type of libraries asks for all of them, which would select tests for every registration (#8187 review).
        var code = Usings + """
            class Tests
            {
                void HandsOnTheTypeOfAString() => Library.Use("hello".GetType());
                string ReadsTheNameOfTheTypeOfAString() => "hello".GetType().Name;
                bool ComparesTheTypeOfAString(Type type) => "hello".GetType() == type;
                string ReadsTheNameOfABaseType(Type type) => type.BaseType!.Name;
                bool ComparesAnElementType(Type type) => type.GetElementType() == typeof(int);
                void HandsOnTheTypeOfAStringThatMayBeNull() => Library.Use("hello"?.GetType()!);
            }
            """;
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(code)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        await Assert.That(compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var member = Reachability.Index(compilation.GetSemanticModel(compilation.SyntaxTrees[0])).Members["Tests::" + method];
        await Assert.That(member.Asks ?? []).DoesNotContain(Reachability.AnyLibraryType).Because(string.Join(", ", member.Asks ?? []));
    }

    [Test]
    public async Task An_Overload_Only_Keeps_The_Branches_That_Its_Own_Merge_Base_Had()
    {
        // Pick(Type) gains the branch for int that Pick<T>(Type) had already. The parameter lists alone do not tell them apart.
        const string generic = "public object? Pick<T>(System.Type type) { if (type == typeof(int)) return 1; return null; }";
        var before = CSharpSyntaxTree.ParseText("class F { public object? Pick(System.Type type) { return null; } " + generic + " }").GetRoot();
        var after = CSharpSyntaxTree.ParseText("class F { public object? Pick(System.Type type) { if (type == typeof(int)) return 1; return null; } " + generic + " }").GetRoot();
        var source = new SourceImpact();
        source.RecordDropped(before, after);
        var added = after.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.IfStatementSyntax>().First();
        await Assert.That(source.Touched.Kept["F::Pick"]).DoesNotContain("F::Pick#" + added.SpanStart.ToString(System.Globalization.CultureInfo.InvariantCulture));
        await Assert.That(source.Touched.Kept["F::Pick"]).Contains("F::Pick#" + after.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.IfStatementSyntax>().Last().SpanStart.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Test]
    public async Task A_Type_Nested_In_A_Generic_Library_Type_Is_Asked_For_Without_Failing()
    {
        // Dictionary<string, List<int>>.Enumerator, KeyCollection and ValueCollection have no type arguments of their own (#8184).
        var code = Usings + App + """
            static class Counter
            {
                public static int Count(Dictionary<string, List<int>> groups)
                {
                    var total = 0;
                    foreach (var group in groups) { total += group.Value.Count; }
                    foreach (var values in groups.Values) { total += values.Count; }
                    foreach (var key in groups.Keys) { total += key.Length; }
                    return total;
                }
                public static int Dynamic(Dictionary<string, dynamic[]> groups) { var total = 0; foreach (var group in groups) { total++; } return total; }
                public static List<int[]>.Enumerator Arrays(List<int[]> items) => items.GetEnumerator();
            }
            class Tests { [Test] public void Counts() => Counter.Count(new()); [Test] public void Changes() => App.Changed(); }
            """;
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(code)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var reach = new Reachability();
        reach.Merge("Fixture", Reachability.Index(compilation.GetSemanticModel(compilation.SyntaxTrees[0])));
        var touched = new Reachability.Touched();
        touched.Types.Add("App");
        await Assert.That(reach.Follow("Tests", "Counts", ["Fixture"], new HashSet<string> { "App::Changed" }, touched).Hit).IsNull();
        await Assert.That(reach.Follow("Tests", "Changes", ["Fixture"], new HashSet<string> { "App::Changed" }, touched).Hit).IsNotNull();
    }

    [Test]
    [Arguments("Check", null)]
    [Arguments("UsesWidget", "App")]
    [Arguments("AsksForString", "App")]
    [Arguments("AsksForStringByType", "App")]
    [Arguments("AsksThroughTheType", "App")]
    [Arguments("AsksWithAMethodGroup", "App")]
    [Arguments("AsksThroughAHelper", "App")]
    [Arguments("AsksThroughAGenericHelperType", "App")]
    [Arguments("AsksForStringByAnnotatedName", "App")]
    [Arguments("AsksForATupleWithoutNames", "App")]
    [Arguments("AsksForANestedTupleWithOtherNames", "App")]
    [Arguments("AsksThroughAHelperThatBuildsTheType", "App")]
    [Arguments("AsksForObject", "App")]
    [Arguments("AsksForAListOfObjects", "App")]
    [Arguments("AsksThroughWhatItReturns", "App")]
    public async Task A_Registration_Of_Only_Library_Types_Runs_For_Code_That_Asks_For_Them(string test, string? hit)
    {
        // The factory runs for whoever asks the library for string, which need not use Widget.
        var code = Usings + App + """
            class Widget { }
            sealed class Factory : IHandler { public static readonly Factory Instance = new Factory(); Factory() { } public void Handle() => App.Changed(); }
            static class Startup
            {
                [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register()
                {
                    Registry.RegisterWith<Widget>(Factory.Instance);
                    Registry.RegisterWith<string>(Factory.Instance);
                    Registry.RegisterWith<List<string>>(Factory.Instance);
                    Registry.RegisterWith<HashSet<long>>(Factory.Instance);
                    Registry.RegisterWith<dynamic>(Factory.Instance);
                    Registry.RegisterWith<decimal>(Factory.Instance);
                    Registry.RegisterWith<Dictionary<int, dynamic[]>>(Factory.Instance);
                    Registry.RegisterWith<(int X, int Y)>(Factory.Instance);
                    Registry.RegisterWith<List<(string Name, int Count)>>(Factory.Instance);
                }
            }
            static class Helper<T> { public static T Get() => Registry<T>.Resolve(); }
            #nullable enable
            class Tests
            {
                [Test] public void Check() { }
                [Test] public void UsesWidget() => Registry.Resolve<Widget>();
                [Test] public void AsksForString() => Registry.Resolve<string>();
                [Test] public void AsksForStringByType() => Library.RunAll(typeof(string));
                [Test] public void AsksThroughTheType() => Registry<string>.Resolve();
                [Test] public void AsksWithAMethodGroup() => Library.Use((Func<string>)Registry.Resolve<string>);
                [Test] public void AsksThroughAHelper() => Get<string>();
                [Test] public void AsksThroughAGenericHelperType() => Helper<string>.Get();
                [Test] public void AsksForStringByAnnotatedName() => Registry.Resolve<List<string?>>();
                [Test] public void AsksForATupleWithoutNames() => Registry.Resolve<(int, int)>();
                [Test] public void AsksForANestedTupleWithOtherNames() => Registry.Resolve<List<(string A, int B)>>();
                [Test] public void AsksThroughAHelperThatBuildsTheType() => GetSet<long>();
                [Test] public void AsksForObject() => Registry.Resolve<object>();
                [Test] public void AsksThroughWhatItReturns() => Registry.ResolveDecimal();
                [Test] public void AsksForAListOfObjects() => Registry.Resolve<Dictionary<int, object[]>>();
                static HashSet<T> GetSet<T>() => Registry.Resolve<HashSet<T>>();
                static T Get<T>() => Registry.Resolve<T>();
            }
            """;
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(code)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var reach = new Reachability();
        reach.Merge("Fixture", Reachability.Index(compilation.GetSemanticModel(compilation.SyntaxTrees[0])));
        var touched = new Reachability.Touched();
        touched.Types.Add("App");
        var hitKey = reach.Follow("Tests", test, ["Fixture"], new HashSet<string> { "App::Changed" }, touched).Hit;
        await Assert.That(hitKey is null ? null : hitKey.StartsWith("App", StringComparison.Ordinal) ? "App" : hitKey).IsEqualTo(hit);
    }

    [Test]
    public async Task A_Registration_Of_Only_Library_Types_Needs_The_Same_Argument_Tokens()
    {
        // The argument lists join to the same text without spaces, but Flagisbool is another field than Flag is bool.
        var code = Usings + App + """
            class Widget { }
            static class Startup
            {
                static object Flag = 1; static bool Flagisbool = false;
                [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register()
                {
                    Registry.Register<Widget>(() => Flag is bool ? null! : null!);
                    Registry.Register<string>(() => Flagisbool ? null! : null!);
                }
            }
            """;
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(code)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var initializer = Reachability.Index(compilation.GetSemanticModel(compilation.SyntaxTrees[0])).Members["Startup::Register"];
        await Assert.That(initializer.Registers["Widget"]).Count().IsEqualTo(1);
        await Assert.That(initializer.Ordinary).IsTrue();
    }

    [Test]
    [Arguments("Registry.RegisterAt<Widget>(new object[0]);")]
    [Arguments("Registry.Register<Widget>(() => { Registry.Line(); return new Widget(); });")]
    [Arguments("Registry.Register<Widget>(() => { _ = new Grid()[0]; return new Widget(); });")]
    [Arguments("Registry.Register<Widget>(() => { Registry.File(); return new Widget(); });")]
    public async Task A_Registration_That_Takes_The_Caller_Line_Counts_As_Changed_When_Statements_Are_Added(string registration)
    {
        // Adding a registration above it moves its line, which the comparison of the text cannot see.
        var code = Usings + App + """
            class Widget { } class Gadget { }
            static class Startup
            {
                [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register()
                {
                    Registry.RegisterAt<Gadget>(new object[0]);
                    REGISTRATION
                }
            }
            class Tests { [Test] public void UsesWidget() => Registry.Resolve<Widget>(); }
            """.Replace("REGISTRATION", registration);
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(code)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var part = Reachability.Index(compilation.GetSemanticModel(compilation.SyntaxTrees[0]));
        var widget = "Startup::Register#" + code.IndexOf(registration, StringComparison.Ordinal);
        await Assert.That(part.Members[widget].Positional).IsTrue();
        var reach = new Reachability();
        reach.Merge("Fixture", part);
        var touched = new Reachability.Touched();
        touched.Members.Add("Startup::Register");
        touched.Kept.Add("Startup::Register", [widget]);
        await Assert.That(reach.Follow("Tests", "UsesWidget", ["Fixture"], new HashSet<string>(), touched).Hit).IsEqualTo("Startup::Register");
    }

    [Test]
    public async Task Declarations_With_One_Key_Keep_Only_What_Each_Keeps()
    {
        // Two projects can declare Startup.Register, and their registrations can start at the same place.
        const string code = "static class Startup { internal static void Register() BODY static object F() => null!; }";
        var source = new SourceImpact();
        var first = CSharpSyntaxTree.ParseText(code.Replace("BODY", "{ Registry.Register<A>(F); Registry.Register<B>(F); }")).GetRoot();
        source.RecordDropped(CSharpSyntaxTree.ParseText(code.Replace("BODY", "{ Registry.Register<A>(F); }")).GetRoot(), first);
        await Assert.That(source.Touched.Kept["Startup::Register"]).Count().IsEqualTo(1);
        source.RecordDropped(CSharpSyntaxTree.ParseText(code.Replace("BODY", "{ Registry.Register<B>(F); }")).GetRoot(), first);
        await Assert.That(source.Touched.Kept["Startup::Register"]).IsEmpty();
        // Output that the merge base did not have keeps nothing.
        var added = new SourceImpact();
        added.RecordDropped(CSharpSyntaxTree.ParseText(code.Replace("BODY", "{ Registry.Register<A>(F); }")).GetRoot(), first);
        added.RecordDropped(CSharpSyntaxTree.ParseText("").GetRoot(), first);
        await Assert.That(added.Touched.Kept["Startup::Register"]).IsEmpty();
    }

    [Test]
    public async Task Another_File_Of_A_Partial_Type_Keeps_A_Registration_Only_Initializer()
    {
        // The other file declares nothing of Register, but its index still names every static member of Startup.
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(Usings + App + """
            class Widget { } class Gadget { }
            static partial class Startup
            {
                [System.Runtime.CompilerServices.ModuleInitializer] internal static void Register()
                {
                    Registry.Register<Widget>(() => new Widget());
                    Registry.Register<Gadget>(() => new Gadget());
                }
            }
            class Tests { [Test] public void Check() { } }
            """), CSharpSyntaxTree.ParseText("static partial class Startup { internal static int Count() => 1; }")], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var reach = new Reachability();
        foreach (var tree in compilation.SyntaxTrees)
        {
            reach.Merge("Fixture", Reachability.Index(compilation.GetSemanticModel(tree)));
        }

        await Assert.That(reach.Follow("Tests", "Check", ["Fixture"], new HashSet<string> { "Startup::Register" }).Hit).IsNull();
    }

    [Test]
    [Arguments("an alias in the same file", "using A = Host.MarkAttribute; [assembly: A]", "")]
    [Arguments("a global alias in another file", "[assembly: A]", "global using A = Host.MarkAttribute;")]
    public async Task Assembly_Attributes_Mention_The_Names_Of_What_An_Alias_Stands_For(string scenario, string attributes, string other)
    {
        // Removing Host.MarkAttribute can bind the alias to a MarkAttribute that Host inherits.
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(attributes + " class HostBase { public class MarkAttribute : System.Attribute { } } " +
            "class Host : HostBase { public new class MarkAttribute : System.Attribute { } }"), CSharpSyntaxTree.ParseText(other)], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var part = Reachability.Index(compilation.GetSemanticModel(compilation.SyntaxTrees[0]));
        await Assert.That(part.Members[Reachability.AssemblyAttributes + "Fixture"].Mentions).IsNotNull().And.Contains("MarkAttribute").Because(scenario);
    }

    [Test]
    public async Task Equally_Named_Types_Of_Two_Projects_Cannot_Form_An_Endless_Loop()
    {
        var reach = new Reachability();
        Merge("First", "class Y { } class X : Y { [Test] public void Check() { } } class Box<T> { [Test] public void Check() { } }");
        Merge("Second", "class X { } class Y : X { } class Box<TItem> { [Test] public void Check() => new X(); }");
        await Assert.That(reach.Follow("X", "Check", ["First"], new HashSet<string>())).IsEqualTo((null, null));
        // The type parameters have different names, but the manifest calls both Box`1.
        await Assert.That(reach.Follow("Box`1", "Check", ["First"], new HashSet<string> { "X::.ctor" }).Hit).IsEqualTo("X::.ctor");

        void Merge(string assembly, string code)
        {
            var compilation = CSharpCompilation.Create(assembly, [CSharpSyntaxTree.ParseText(Usings + code)], References,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            reach.Merge(assembly, Reachability.Index(compilation.GetSemanticModel(compilation.SyntaxTrees[0])));
        }
    }

    private const string OrdersProject = "public class Order { } " +
        "public class OrderConfiguration : IEntityTypeConfiguration<Order> { public void Configure(Order builder) { _ = 1; } } " +
        "public class OrdersContext { public void Build(ModelBuilder builder) => builder.ApplyConfigurationsFromAssembly(typeof(OrdersContext).Assembly); } " +
        "public class OrdersTests { [Test] public void Builds() => new OrdersContext().Build(new()); [Test] public void Other() { } }";

    private static readonly string CatalogProject = OrdersProject.Replace("Orders", "Catalog").Replace("Order", "Product");

    [Test]
    [Arguments("Orders", "changed", "OrdersTests.Builds")]
    [Arguments("Orders", "added", "OrdersTests.Builds")]
    // No call leads to a removed configuration, so it keeps every test of the projects that use its file.
    [Arguments("Orders", "removed", "OrdersTests.Builds,OrdersTests.Other")]
    [Arguments("Catalog", "changed", "CatalogTests.Builds")]
    [Arguments("Catalog", "added", "CatalogTests.Builds")]
    [Arguments("Catalog", "removed", "CatalogTests.Builds,CatalogTests.Other")]
    public async Task A_Configuration_Only_Counts_For_The_Models_Of_Its_Assembly(string project, string edit, string expected)
    {
        const string extra = " public class ExtraConfiguration : IEntityTypeConfiguration<string> { public void Configure(string builder) { } }";
        var code = project == "Orders" ? OrdersProject : CatalogProject;
        var (before, after) = edit switch
        {
            "added" => (code, code + extra),
            "removed" => (code + extra, code),
            _ => (code.Replace("_ = 1;", ""), code)
        };
        ModelProject[] projects = [new("Orders", OrdersProject), new("Catalog", CatalogProject)];
        await Assert.That(await Selected([.. projects.Select(p => p.Name == project ? p with { Code = after } : p)], project, before)).IsEqualTo(expected);
    }

    [Test]
    [Arguments("named arguments in another order", "builder.ApplyConfigurationsFromAssembly(predicate: _ => true, assembly: typeof(CatalogContext).Assembly);")]
    [Arguments("chain", "builder.ApplyConfigurationsFromAssembly(typeof(CatalogContext).Assembly).ApplyConfigurationsFromAssembly(typeof(Box<>).Assembly);")]
    [Arguments("parentheses", "builder.ApplyConfigurationsFromAssembly((typeof(CatalogContext)).Assembly);")]
    [Arguments("conditional access", "builder?.ApplyConfigurationsFromAssembly(typeof(CatalogContext).Assembly);")]
    [Arguments("lambda", "Action run = () => builder.ApplyConfigurationsFromAssembly(typeof(CatalogContext).Assembly); run();")]
    [Arguments("open generic type", "builder.ApplyConfigurationsFromAssembly(typeof(Box<>).Assembly);")]
    [Arguments("generic type of a type parameter", "Apply<int>(); void Apply<T>() => builder.ApplyConfigurationsFromAssembly(typeof(Box<T>).Assembly);")]
    public async Task A_Call_Can_Name_Its_Assembly(string form, string build)
    {
        await Assert.That(await SelectedByOrders(build)).IsEqualTo("OrdersTests.Builds").Because(form);
    }

    [Test]
    [Arguments("variable", "var assembly = typeof(CatalogContext).Assembly; builder.ApplyConfigurationsFromAssembly(assembly);")]
    [Arguments("property", "builder.ApplyConfigurationsFromAssembly(Own); } static Assembly Own => typeof(CatalogContext).Assembly; void Unused() {")]
    [Arguments("parameter", "Apply(builder, typeof(CatalogContext).Assembly); } static void Apply(ModelBuilder builder, Assembly assembly) { builder.ApplyConfigurationsFromAssembly(assembly);")]
    [Arguments("executing assembly", "builder.ApplyConfigurationsFromAssembly(Assembly.GetExecutingAssembly());")]
    [Arguments("type at run time", "builder.ApplyConfigurationsFromAssembly(GetType().Assembly);")]
    [Arguments("module of a type", "builder.ApplyConfigurationsFromAssembly(typeof(CatalogContext).Module.Assembly);")]
    [Arguments("choice", "builder.ApplyConfigurationsFromAssembly(builder == null ? typeof(string).Assembly : typeof(CatalogContext).Assembly);")]
    [Arguments("type parameter of a method", "Apply<CatalogContext>(builder); } static void Apply<T>(ModelBuilder builder) { builder.ApplyConfigurationsFromAssembly(typeof(T).Assembly);")]
    [Arguments("array", "builder.ApplyConfigurationsFromAssembly(typeof(CatalogContext[]).Assembly);")]
    [Arguments("pointer", "unsafe { builder.ApplyConfigurationsFromAssembly(typeof(int*).Assembly); }")]
    [Arguments("unresolved type", "builder.ApplyConfigurationsFromAssembly(typeof(Missing).Assembly);")]
    [Arguments("type of a library", "builder.ApplyConfigurationsFromAssembly(typeof(ModelBuilder).Assembly);")]
    [Arguments("method group", "Func<Assembly, Func<Type, bool>?, ModelBuilder> apply = builder.ApplyConfigurationsFromAssembly; apply(typeof(CatalogContext).Assembly, null);")]
    [Arguments("both kinds of calls", "builder.ApplyConfigurationsFromAssembly(typeof(CatalogContext).Assembly); builder.ApplyConfigurationsFromAssembly(GetType().Assembly);")]
    [Arguments("both kinds of calls in a chain", "builder.ApplyConfigurationsFromAssembly(GetType().Assembly).ApplyConfigurationsFromAssembly(typeof(CatalogContext).Assembly);")]
    [Arguments("both kinds of calls, reversed", "builder.ApplyConfigurationsFromAssembly(GetType().Assembly); builder.ApplyConfigurationsFromAssembly(typeof(CatalogContext).Assembly);")]
    [Arguments("virtual property of a base context", "new Derived().Build(builder); } " +
        "abstract class Base { protected abstract Assembly Own { get; } public void Build(ModelBuilder builder) => builder.ApplyConfigurationsFromAssembly(Own); } " +
        "class Derived : Base { protected override Assembly Own => typeof(Derived).Assembly; void Unused() { }")]
    [Arguments("generic base context", "new Derived().Build(builder); } " +
        "abstract class Base<TContext> { public void Build(ModelBuilder builder) => builder.ApplyConfigurationsFromAssembly(typeof(TContext).Assembly); } " +
        "class Derived : Base<Derived> { void Unused() { }")]
    public async Task A_Call_That_Does_Not_Name_Its_Assembly_Uses_Every_Configuration(string form, string build)
    {
        await Assert.That(await SelectedByOrders(build)).IsEqualTo("OrdersTests.Builds,CatalogTests.Builds").Because(form);
    }

    // The tests that an edit of a configuration of Orders selects, when the context of Catalog builds its model with the code.
    private static Task<string> SelectedByOrders(string build) => Selected(
        [
            new("Orders", OrdersProject),
            new("Catalog", CatalogProject.Replace("Build(ModelBuilder builder) => builder.ApplyConfigurationsFromAssembly(typeof(CatalogContext).Assembly);",
                "Build(ModelBuilder builder) { " + build + " }") + " public class Box<T> { }")
        ], "Orders", OrdersProject.Replace("_ = 1;", ""));

    [Test]
    [Arguments("Orders", false, "OrdersTests.Builds,CatalogTests.Builds")]
    [Arguments("Orders", true, "OrdersTests.Builds,CatalogTests.Builds")]
    [Arguments("Catalog", false, "")]
    [Arguments("Catalog", true, "")]
    public async Task The_Assembly_Of_The_Named_Type_Counts_And_Not_That_Of_The_Context(string changed, bool compiledReference, string expected)
    {
        var catalog = CatalogProject.Replace("typeof(CatalogContext)", "typeof(Order)");
        ModelProject[] projects = [new("Orders", OrdersProject), new("Catalog", catalog, "Orders") { CompiledReferences = compiledReference }];
        await Assert.That(await Selected(projects, changed, (changed == "Orders" ? OrdersProject : catalog).Replace("_ = 1;", ""))).IsEqualTo(expected);
    }

    [Test]
    [Arguments("Orders")]
    [Arguments("orders")]
    public async Task Projects_With_One_Assembly_Name_Share_Their_Configurations(string name)
    {
        ModelProject[] projects = [new("Orders", OrdersProject), new("Second", CatalogProject) { Assembly = name }];
        const string expected = "OrdersTests.Builds,CatalogTests.Builds";
        await Assert.That(await Selected(projects, "Orders", OrdersProject.Replace("_ = 1;", ""))).IsEqualTo(expected);
        await Assert.That(await Selected(projects, "Second", CatalogProject.Replace("_ = 1;", ""))).IsEqualTo(expected);
    }

    [Test]
    [Arguments("Orders", "OrdersTests.Builds,CatalogTests.Builds")]
    [Arguments("Catalog", "OrdersTests.Builds,CatalogTests.Builds")]
    [Arguments("Stock", "StockTests.Builds")]
    public async Task A_Linked_Context_Uses_The_Configurations_Of_Each_Project_That_Compiles_It(string changed, string expected)
    {
        const string linked = "public class LinkedContext { public void Build(ModelBuilder builder) => builder.ApplyConfigurationsFromAssembly(typeof(LinkedContext).Assembly); }";
        var orders = OrdersProject.Replace("new OrdersContext()", "new LinkedContext()");
        var catalog = CatalogProject.Replace("new CatalogContext()", "new LinkedContext()");
        var stock = OrdersProject.Replace("Orders", "Stock").Replace("Order", "Item");
        ModelProject[] projects = [new("Orders", orders) { Linked = linked }, new("Catalog", catalog) { Linked = linked }, new("Stock", stock)];
        await Assert.That(await Selected(projects, changed, projects.Single(project => project.Name == changed).Code.Replace("_ = 1;", ""))).IsEqualTo(expected);
    }

    [Test]
    [Arguments("base class", "public abstract class Shared<T> : IEntityTypeConfiguration<T> { public void Configure(T builder) { _ = 1; } }")]
    [Arguments("virtual method of a base class", "public abstract class Shared<T> : IEntityTypeConfiguration<T> { public void Configure(T builder) => Map(); protected virtual void Map() { _ = 1; } }")]
    [Arguments("default interface method", "public interface Shared<T> : IEntityTypeConfiguration<T> { void IEntityTypeConfiguration<T>.Configure(T builder) { _ = 1; } }")]
    [Arguments("default interface method that another one calls",
        "public interface Shared<T> : IEntityTypeConfiguration<T> { void IEntityTypeConfiguration<T>.Configure(T builder) => Map(); void Map() { _ = 1; } }")]
    public async Task A_Configuration_Can_Inherit_From_Another_Assembly(string scenario, string shared)
    {
        foreach (var compiled in new[] { false, true })
        {
            var orders = OrdersProject.Replace("IEntityTypeConfiguration<Order> { public void Configure(Order builder) { _ = 1; } }", "Shared<Order> { }");
            ModelProject[] projects = [new("Shared", shared), new("Orders", orders, "Shared") { CompiledReferences = compiled }, new("Catalog", CatalogProject)];
            await Assert.That(await Selected(projects, "Shared", shared.Replace("_ = 1;", ""))).IsEqualTo("OrdersTests.Builds").Because($"{scenario}, compiled: {compiled}");
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_Configuration_Can_Inherit_Configure_From_A_Base_Without_The_Interface(bool compiled)
    {
        const string shared = "public abstract class Root<T> { public void Configure(T builder) { _ = 1; } } public abstract class Middle<T> : Root<T> { }";
        var orders = OrdersProject.Replace("IEntityTypeConfiguration<Order> { public void Configure(Order builder) { _ = 1; } }",
            "Middle<Order>, IEntityTypeConfiguration<Order> { }");
        ModelProject[] projects = [new("Shared", shared), new("Orders", orders, "Shared") { CompiledReferences = compiled }, new("Catalog", CatalogProject)];
        await Assert.That(await Selected(projects, "Shared", shared.Replace("_ = 1;", ""))).IsEqualTo("OrdersTests.Builds");
    }

    [Test]
    public async Task A_Base_Without_The_Interface_Is_No_Configuration()
    {
        // Orders has a configuration that inherits Root, but no other type that lists Root configures an entity.
        const string helper = " public abstract class Root<T> { public void Configure(T builder) { } } public class Helper";
        var orders = OrdersProject.Replace(": IEntityTypeConfiguration<Order> { public void Configure(Order builder) { _ = 1; } }",
            ": Root<Order>, IEntityTypeConfiguration<Order> { }") + helper;
        ModelProject[] projects = [new("Orders", orders + " { }"), new("Catalog", CatalogProject)];
        await Assert.That(await Selected(projects, "Orders", orders + " : Root<Order> { }")).IsEqualTo("");
    }

    private sealed record ModelProject(string Name, string Code, params string[] References)
    {
        internal string Assembly { get; init; } = Name;
        // A file outside the project directory that several projects compile.
        internal string? Linked { get; init; }
        internal bool CompiledReferences { get; init; }
    }

    /// <summary>The tests that an edit of the code of one project selects. Each index goes through the cache.</summary>
    private static async Task<string> Selected(ModelProject[] projects, string changed, string before)
    {
        var source = new SourceImpact { Reach = new() };
        source.Read(changed + ".cs", before, projects.Single(project => project.Name == changed).Code, true);
        var infos = projects.Select(project => new ProjectInfo(project.Name + ".csproj") { Assemblies = { project.Assembly }, Inputs = { project.Name + ".cs" }, IsTest = true }).ToArray();
        var compilations = new Dictionary<string, CSharpCompilation>();
        var directory = Directory.CreateTempSubdirectory("reach-");
        try
        {
            foreach (var (project, info) in projects.Zip(infos))
            {
                info.References.UnionWith(project.References.Select(reference => reference + ".csproj"));
                var trees = new List<SyntaxTree> { CSharpSyntaxTree.ParseText("using System.Reflection; " + Usings + project.Code, path: Path.GetFullPath(project.Name + ".cs")) };
                if (project.Linked != null)
                {
                    trees.Add(CSharpSyntaxTree.ParseText(Usings + project.Linked, path: Path.GetFullPath("Linked.cs")));
                }

                var compilation = CSharpCompilation.Create(project.Assembly, trees,
                    [.. References, .. project.References.Select(name => project.CompiledReferences ? Compile(compilations[name]) : compilations[name].ToMetadataReference())],
                    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
                if (compilation.GetDiagnostics().FirstOrDefault(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && !diagnostic.GetMessage().Contains("Missing")) is { } error)
                {
                    throw new InvalidOperationException(error.ToString());
                }

                compilations.Add(project.Name, compilation);
                var (index, _) = WorkspaceAnalysis.Refresh(compilation, null, WorkspaceAnalysis.HashFiles(compilation, default), default, reachable: true);
                var file = Path.Combine(directory.FullName, project.Name + ".bin");
                await CacheFile.WriteAsync(file, index);
                foreach (var part in (await CacheFile.ReadAsync<WorkspaceAnalysis.ProjectIndex>(file))!.Files.Values)
                {
                    source.MergeFile(project.Assembly, part.Index, part.Reach!, compilation: compilation);
                }
            }
        }
        finally
        {
            directory.Delete(true);
        }

        foreach (var (project, info) in projects.Zip(infos))
        {
            WorkspaceAnalysis.ResolveChanges(source, compilations[project.Name], new HashSet<string>(), default, info);
        }

        string[] changes = [changed + ".cs"];
        var active = new HashSet<string>();
        var build = Impact.Analyze(infos, new(), changes, active);
        var planner = new TestPlanner(infos, new(), build, active, changes, source, false, true);
        return string.Join(",", from pair in projects.Zip(infos)
            from Match suite in Regex.Matches(pair.First.Code, "class (\\w+Tests)")
            from method in new[] { "Builds", "Other" }
            let name = suite.Groups[1].Value
            where planner.Reason(pair.Second, new ImpactTest(method, name, method, []), []) != null
            select name + "." + method);

        static MetadataReference Compile(CSharpCompilation compilation)
        {
            using var stream = new MemoryStream();
            var result = compilation.Emit(stream);
            return result.Success ? MetadataReference.CreateFromImage(stream.ToArray()) : throw new InvalidOperationException(string.Join("\n", result.Diagnostics));
        }
    }

    [Test]
    [Arguments("src/TUnit.Core.SourceGenerator/Helper.cs", false, true)]
    [Arguments("src/TUnit.Core.SourceGenerator/TUnit.Core.SourceGenerator.Helpers/Helper.g.cs", false, true)]
    [Arguments("Other.Generator/Other.Generator.Helpers/Helper.g.cs", true, true)]
    [Arguments("TUnit.Core.SourceGenerator/TUnit.Core.SourceGenerator.Generators.TestMetadataGenerator/Tests.g.cs", true, false)]
    public async Task Only_Sources_Generated_By_TUnit_Are_Skipped(string path, bool generated, bool indexed)
    {
        var compilation = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText("class Helper { void Go() { } }", path: path)], References);
        var part = Reachability.Index(compilation.GetSemanticModel(compilation.SyntaxTrees[0]), generated: new HashSet<string>(generated ? [path] : []));
        await Assert.That(part.Members.ContainsKey("Helper::Go")).IsEqualTo(indexed);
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
