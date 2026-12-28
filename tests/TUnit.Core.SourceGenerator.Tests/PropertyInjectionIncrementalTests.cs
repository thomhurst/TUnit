using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Core.SourceGenerator.Generators;

namespace TUnit.Core.SourceGenerator.Tests;

public class PropertyInjectionIncrementalTests
{
    private const string Source = """
        using TUnit.Core;
        public class Fixture { }
        public class Tests
        {
            [ClassDataSource<Fixture>]
            public Fixture Value { get; set; }
        }
        """;

    [Test]
    public async Task InheritedPropertySourcesKeepHiddenFixtureProvidersUnderTrimming()
    {
        const string source = """
            using TUnit.Core;
            public class Base
            {
                [MethodDataSource(nameof(Rows))] public int Value { get; set; }
                [Arguments(9)] public int Constant { get; set; }
                [InstanceMethodDataSource(nameof(Field))] public int Number { get; set; }
                [MethodDataSource(typeof(Base), nameof(Explicit))] public int Other { get; set; }
                public static int Rows => 1;
                public int Field = 6;
                public static int Explicit => 2;
            }
            public class Derived : Base
            {
                private new static int Rows => 3;
                private new int Field = 7;
                private new static int Explicit => 4;
                [Test] public void Verify() { }
            }
            [GenerateGenericTest(typeof(int))]
            public class Fixture<T> : Base
            {
                private new static int Rows() => 5;
                [Test] public void Verify() { }
            }
            """;
        var compilation = CreateCompilation().RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText(source));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new TestMetadataGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = GetSource(driver);
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", typeof(global::Derived))");
        await Assert.That(generated).Contains("DynamicDependency(\"Field\", typeof(global::Derived))");
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", typeof(global::Fixture<int>))");
        await Assert.That(generated).DoesNotContain("DynamicDependency(\"Explicit\"");
    }

    [Test]
    public async Task InheritedPropertyProvidersCompileWithAliasOnlyBaseClasses()
    {
        var library = CreateCompilation().WithAssemblyName("AliasLibrary").RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            using TUnit.Core;
            namespace Library.@event;
            public class Base
            {
                [MethodDataSource(nameof(Rows))] public int Value { get; set; }
                public static int Rows => 1;
            }
            public class Middle : Base { protected new static int Rows => 2; }
            public interface IMarker { }
            public class Token : IMarker, System.IComparable<IMarker> { public int CompareTo(IMarker other) => 0; }
            public class Constrained<T> where T : IMarker, System.IComparable<IMarker>
            {
                [Arguments(9)] public int Number { get; init; }
            }
            public enum Choice { First, Second }
            public class GenericBase<T>
            {
                [Arguments(42)] public T Value { get; set; }
                [Arguments(typeof(Middle))] public System.Type Marker { get; set; }
                [Arguments(Choice.Second)] public Choice Kind { get; set; }
            }
            public class Outer<T>
            {
                public class Middle<U> : Base { protected new static int Rows => 3; }
            }
            """));
#if NETFRAMEWORK
        library = library.AddSyntaxTrees(CSharpSyntaxTree.ParseText(ReferencesHelper.NetFrameworkPolyfills));
#endif
        using var image = new MemoryStream();
        var result = library.Emit(image);
        await Assert.That(result.Success).IsTrue().Because(string.Join("\n", result.Diagnostics));

        var reference = MetadataReference.CreateFromImage(image.ToArray()).WithAliases(["lib"]);
        var compilation = CreateCompilation().RemoveAllSyntaxTrees().AddReferences(reference).AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            extern alias lib;
            using TUnit.Core;
            public class Derived : lib::Library.@event.Middle { [Test] public void Verify() { } }
            public class Nested : lib::Library.@event.Outer<lib::Library.@event.Middle>.Middle<int> { [Test] public void Verify() { } }
            public class Mixed : lib::Library.@event.GenericBase<int> { [Arguments(1)] public int Other { get; set; } }
            public class WithInit : lib::Library.@event.Constrained<lib::Library.@event.Token> { }
            """));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new TestMetadataGenerator(), new PropertyInjectionSourceGenerator());
#if NET9_0_OR_GREATER
        driver = driver.WithUpdatedParseOptions(CSharpParseOptions.Default.WithPreprocessorSymbols("NET8_0_OR_GREATER", "NET9_0_OR_GREATER"));
#endif
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = GetSource(driver);
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"Library.event.Middle\", \"AliasLibrary\")");
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"Library.event.Outer`1.Middle`1\", \"AliasLibrary\")");

        using var consumer = new MemoryStream();
        result = output.Emit(consumer);
        await Assert.That(result.Success).IsTrue().Because(string.Join("\n", result.Diagnostics));
        var providers = System.Reflection.Assembly.Load(image.ToArray());
        System.Reflection.Assembly? ResolveProviders(object? sender, ResolveEventArgs args) =>
            args.Name == providers.FullName ? providers : null;
        AppDomain.CurrentDomain.AssemblyResolve += ResolveProviders;
        try
        {
            var assembly = System.Reflection.Assembly.Load(consumer.ToArray());
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(assembly.GetType("TUnit.Generated.TUnit_PropertyRegistration")!.TypeHandle);
            var fixture = assembly.GetType("Mixed")!;
            var instance = Activator.CreateInstance(fixture)!;
            foreach (var type in new[] { fixture, fixture.BaseType! })
            {
                var source = PropertySourceRegistry.GetSource(type);
                await Assert.That(source).IsNotNull();
                foreach (var property in source!.GetPropertyMetadata())
                    property.SetProperty(instance, ((ArgumentsAttribute)property.CreateDataSource()).Values.Single());
            }
            await Assert.That(fixture.GetProperty("Other")!.GetValue(instance)).IsEqualTo(1);
            await Assert.That(fixture.GetProperty("Value")!.GetValue(instance)).IsEqualTo(42);
            await Assert.That(fixture.GetProperty("Marker")!.GetValue(instance)).IsEqualTo(providers.GetType("Library.event.Middle"));
            await Assert.That(fixture.GetProperty("Kind")!.GetValue(instance)!.ToString()).IsEqualTo("Second");

            var withInit = assembly.GetType("WithInit")!;
            var target = Activator.CreateInstance(withInit)!;
            var number = PropertySourceRegistry.GetSource(withInit.BaseType!)!.GetPropertyMetadata().Single();
            number.SetProperty(target, ((ArgumentsAttribute)number.CreateDataSource()).Values.Single());
            await Assert.That(number.GetProperty!(target)).IsEqualTo(9);
        }
        finally
        {
            AppDomain.CurrentDomain.AssemblyResolve -= ResolveProviders;
        }
    }

    [Test]
    public async Task ClosedGenericWithPublicForwardersCompilesWhenOnlyTheAttributeClosesTheType()
    {
        const string source = """
            using TUnit.Core;
            public class Dependency { }
            public class Base<T>
            {
                [ClassDataSource<Dependency>] public Dependency Child { get; protected set; }
                [ClassDataSource<Dependency>] public Dependency Other { protected get; set; }
            }
            public class Derived<T> : Base<T>
            {
                public new Dependency Child { [System.Obsolete("Read the annotated getter", true)] get => base.Child ?? new Dependency(); set => base.Child = value; }
                public new Dependency Other { [System.Obsolete("Read the protected getter", true)] get => base.Other ?? new Dependency(); set => base.Other = value; }
            }
            public class Fixture
            {
                [ClassDataSource<Derived<int>>] public Derived<int> Value { get; set; }
            }
            """;
        var compilation = CreateCompilation().RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText(source));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        await Assert.That(driver.GetRunResult().GeneratedTrees.Any(tree => tree.FilePath.EndsWith("Derived_int__Generic_PropertyInjection.g.cs", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task AddingAndRemovingReferenceRefreshesCompilationTypes()
    {
        var withoutCore = ReferencesHelper.References
            .Where(reference => !string.Equals(Path.GetFileName(reference.FilePath), "TUnit.Core.dll", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var compilation = CreateCompilation().WithReferences(withoutCore);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());

        driver = driver.RunGenerators(compilation);
        await Assert.That(driver.GetRunResult().GeneratedTrees).IsEmpty();

        compilation = compilation.WithReferences(ReferencesHelper.References);
        await Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        driver = driver.RunGenerators(compilation);
        await Assert.That(GetSource(driver)).Contains("PropertyName = \"Value\"");

        driver = driver.RunGenerators(compilation.WithReferences(withoutCore));
        await Assert.That(driver.GetRunResult().GeneratedTrees).IsEmpty();
        await Assert.That(driver.GetRunResult().Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
    }

    [Test]
    public async Task PropertyEditUpdatesReusedDriver()
    {
        var compilation = CreateCompilation();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());
        driver = driver.RunGenerators(compilation);
        await Assert.That(GetSource(driver)).Contains("PropertyName = \"Value\"");

        var originalTree = compilation.SyntaxTrees.Single();
        compilation = compilation.ReplaceSyntaxTree(originalTree,
            CSharpSyntaxTree.ParseText(Source.Replace("Value", "Renamed")));
        driver = driver.RunGenerators(compilation);

        await Assert.That(GetSource(driver)).Contains("PropertyName = \"Renamed\"");
        await Assert.That(GetSource(driver)).DoesNotContain("PropertyName = \"Value\"");
        await Assert.That(driver.GetRunResult().Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
    }

    [Test]
    public async Task InitializerGettersRespectInheritedMemberVisibilityAndHiding()
    {
        var compilation = CreateCompilation().RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            using TUnit.Core.Interfaces;
            public ref struct RefChild : IAsyncInitializer
            {
                public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
            }
            public abstract class Parent
            {
                public RefChild Unboxable => default;
                public IAsyncInitializer @event => null;
                public IAsyncInitializer Hidden => null;
                protected IAsyncInitializer Inaccessible => null;
                [System.Obsolete("removed", true)]
                public IAsyncInitializer Removed => null;
                public IAsyncInitializer RemovedGetter { [System.Obsolete("removed", true)] get => null; }
                public virtual IAsyncInitializer Overridden => null;
            }
            file class LocalFixture : Parent, IAsyncInitializer
            {
                public IAsyncInitializer Own => null;
                public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
            }
            public class Fixture : Parent, IAsyncInitializer
            {
                public new string Hidden => "";
                public override IAsyncInitializer Overridden => null;
                public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
            }
            """));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

        await Assert.That(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var source = GetSource(driver);
        await Assert.That(source).Contains("PropertyName = \"event\"");
        await Assert.That(source).Contains("((global::Parent)obj).Hidden");
        await Assert.That(source).DoesNotContain("PropertyName = \"Inaccessible\"");
        await Assert.That(source).DoesNotContain("LocalFixture");
        await Assert.That(source.Split(new[] { "PropertyName = \"Overridden\"" }, StringSplitOptions.None).Length).IsEqualTo(2);
    }

    [Test]
    public async Task InheritedInitializerTypesWithObsoleteArgumentsAreNotEmitted()
    {
        var compilation = CreateCompilation().RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            using TUnit.Core.Interfaces;
            [System.Obsolete("removed", true)]
            public class Retired { }
            public class Wrapper<T> : IAsyncInitializer
            {
                public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
            }
            public class Parent
            {
                [System.Obsolete]
                public Wrapper<Retired> Old => null;
                [System.Obsolete]
                public Wrapper<Wrapper<Retired[]>> Nested => null;
                public Wrapper<int> Current => null;
            }
            public class Fixture : Parent, IAsyncInitializer
            {
                public IAsyncInitializer Child => null;
                public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
            }
            """));
        await Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var source = GetSource(driver);
        await Assert.That(source).DoesNotContain("Retired");
        await Assert.That(source).Contains("PropertyName = \"Current\"");
    }

    [Test]
    public async Task ExclusionOnlyRegistrationsSkipErrorObsoleteTargets()
    {
        var compilation = CreateCompilation().RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            using TUnit.Core.Interfaces;
            public class Parent : IAsyncInitializer
            {
                public IAsyncInitializer Child => null;
                public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
            }
            [System.Obsolete("removed", true)]
            public class Retired : Parent
            {
                public new IAsyncInitializer Child { set { } }
            }
            [System.Obsolete("removed", true)]
            public class RetiredContainer
            {
                public class Nested : Parent
                {
                    public new IAsyncInitializer Child { set { } }
                }
            }
            [System.Obsolete("deprecated")]
            public class Deprecated : Parent
            {
                public new IAsyncInitializer Child { set { } }
            }
            """));
        await Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var source = GetSource(driver);
        await Assert.That(source).DoesNotContain("Retired");
        await Assert.That(source).Contains("typeof(global::Deprecated)");
    }

    [Test]
    public async Task SetterOverrideHidesGetterWhileGenericNestedTypeKeepsIt()
    {
        var compilation = CreateCompilation().RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            using TUnit.Core.Interfaces;
            public class Parent
            {
                public virtual IAsyncInitializer Child { get; set; }
                public IAsyncInitializer Other => null;
            }
            public class Leaf : Parent, IAsyncInitializer
            {
                public IAsyncInitializer Own => null;
                public override IAsyncInitializer Child { set => base.Child = value; }
                public class Other<T> { }
                public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
            }
            """));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var source = GetSource(driver);
        await Assert.That(source).DoesNotContain("PropertyName = \"Child\"");
        await Assert.That(source).Contains("(\"Child\", typeof(global::TUnit.Core.Interfaces.IAsyncInitializer), false, null)");
        await Assert.That(source).Contains("PropertyName = \"Other\"");
    }

    [Test]
    public async Task ExclusionOnlyAndReadableInitializerRegistrationsHaveDistinctHints()
    {
        var compilation = CreateCompilation().RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            using TUnit.Core.Interfaces;
            public class Parent : IAsyncInitializer
            {
                public IAsyncInitializer Child => null;
                public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
            }
            namespace A_B { public class C : Parent { public new IAsyncInitializer Child { set { } } } }
            namespace A { public class B_C : Parent { public IAsyncInitializer Own => null; } }
            """));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        await Assert.That(driver.GetRunResult().Results.Single().Exception).IsNull();
        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = GetSource(driver);
        await Assert.That(generated).Contains("Register(typeof(global::A_B.C)");
        await Assert.That(generated).Contains("Register(typeof(global::A.B_C)");
    }

    [Test]
    public async Task FieldCollisionsDoNotEmitUnsafeOrAliasOnlyReceivers()
    {
        var library = CreateCompilation().WithAssemblyName("External").RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            namespace Library;
            public class Parent
            {
                public TUnit.Core.Interfaces.IAsyncInitializer Child => null;
            }
            """));
        var compilation = CreateCompilation().RemoveAllSyntaxTrees()
            .WithOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true))
            .AddReferences(library.ToMetadataReference(aliases: ["external"]))
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
                extern alias external;
                using TUnit.Core.Interfaces;
                public class Aliased : external::Library.Parent, IAsyncInitializer
                {
                    public new string Child;
                    public IAsyncInitializer Own => null;
                    public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
                }
                public class Generic<T> : external::Library.Parent, IAsyncInitializer
                {
                    public new IAsyncInitializer Child;
                    public Generic() => Child = base.Child;
                    public IAsyncInitializer Own => null;
                    public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
                }
                public class Leaf : Generic<int> { }
                public class PrivateSetter : external::Library.Parent, IAsyncInitializer
                {
                    private new string Child { set { } }
                    public IAsyncInitializer Own => null;
                    public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
                }
                public class Parent<T>
                {
                    public IAsyncInitializer Child => null;
                }
                public unsafe class UnsafeLeaf : Parent<int*[]>, IAsyncInitializer
                {
                    public new string Child;
                    public IAsyncInitializer Other => null;
                    public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
                }
                """));
        await Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = GetSource(driver);
        await Assert.That(generated).Contains("PropertyName = \"Own\"");
        await Assert.That(generated).Contains("PropertyName = \"Other\"");
        await Assert.That(generated).Contains("((global::PrivateSetter)obj).Child");
        await Assert.That(generated).DoesNotContain("((global::Aliased)obj).Child");
        await Assert.That(generated).DoesNotContain("((global::UnsafeLeaf)obj).Child");
        await Assert.That(generated).Contains("typeof(global::Aliased).BaseType!.GetProperty(\"Child\", global::System.Reflection.BindingFlags.DeclaredOnly");
        await Assert.That(generated).Contains("typeof(global::Generic<int>).BaseType!.GetProperty(\"Child\", global::System.Reflection.BindingFlags.DeclaredOnly");
    }

    [Test]
    public async Task Reflected_Override_Resolves_The_Property_At_Registration()
    {
        var compilation = CreateCompilation().RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            using TUnit.Core.Interfaces;
            public class Parent
            {
                public virtual IAsyncInitializer Child { [System.Obsolete("retired", true)] get; set; }
            }
            public class Derived : Parent, IAsyncInitializer
            {
                public override IAsyncInitializer Child { get; set; }
                public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
            }
            """));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = GetSource(driver);
        await Assert.That(generated).Contains("GetValue = CreateGetter_");
        await Assert.That(generated).Contains("(typeof(global::Derived).GetProperty(\"Child\", global::System.Reflection.BindingFlags.DeclaredOnly");
        await Assert.That(generated).Contains("return property?.GetValue(obj);");
    }

    [Test]
    public async Task UnnameableGetterPrecedesAnOlderGetterWithTheSameName()
    {
        const string source = """
            using TUnit.Core.Interfaces;
            public class Dependency : IAsyncInitializer
            {
                public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
            }
            public class Oldest { public IAsyncInitializer Child => null; }
            public class Middle<T> : Oldest { public new Dependency Child { get; } = new(); }
            public unsafe class Generic<T> : Middle<int*[]>, IAsyncInitializer
            {
                public new Dependency Child;
                public Generic() => Child = base.Child;
                public IAsyncInitializer Own => null;
                public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
            }
            public class Leaf : Generic<int> { }
            """;
        var compilation = CreateCompilation().RemoveAllSyntaxTrees()
            .WithOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true))
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText(source));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = GetSource(driver);
        var nearer = generated.IndexOf("DeclaringType = typeof(global::Generic<int>).BaseType!,", StringComparison.Ordinal);
        var older = generated.IndexOf("DeclaringType = typeof(global::Oldest),", StringComparison.Ordinal);
        await Assert.That(nearer).IsGreaterThanOrEqualTo(0);
        await Assert.That(older).IsGreaterThan(nearer);
    }

    [Test]
    public async Task AliasOnlyBaseRetainsDeclarationIdentityOnClosedGeneric()
    {
        var library = CreateCompilation().WithAssemblyName("External").RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            using TUnit.Core.Interfaces;
            namespace Library;
            public class Root
            {
                protected IAsyncInitializer Child => null;
            }
            public class Restored : Root, IAsyncInitializer
            {
                public new IAsyncInitializer Child => null;
                public IAsyncInitializer Other => null;
                public IAsyncInitializer Forwarded => null;
                public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
            }
            public class Middle : Restored
            {
                protected new IAsyncInitializer Other { set { } }
                protected new IAsyncInitializer Forwarded => base.Forwarded;
            }
            """));
        var compilation = CreateCompilation().RemoveAllSyntaxTrees()
            .AddReferences(library.ToMetadataReference(aliases: ["external"]))
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
                extern alias external;
                public class Generic<T> : external::Library.Middle { }
                public class Leaf : Generic<int> { }
                """));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var source = GetSource(driver);
        await Assert.That(source).Contains("PropertyName = \"Child\"");
        await Assert.That(source).Contains("DeclaringType = typeof(global::Generic<");
        await Assert.That(source).Contains(").BaseType!.BaseType!,");
        await Assert.That(source).Contains(").BaseType!.GetProperty(\"Other\", global::System.Reflection.BindingFlags.DeclaredOnly");
        await Assert.That(source).Contains(").BaseType!.GetProperty(\"Forwarded\", global::System.Reflection.BindingFlags.DeclaredOnly");
    }

    [Test]
    public async Task AddingAFieldUpdatesOnlyTheInheritedGetterReceiver()
    {
        const string source = """
            using TUnit.Core.Interfaces;
            public class Wrapper<T> : IAsyncInitializer
            {
                public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
            }
            public class Parent<T>
            {
                public Wrapper<T> Child => null;
                public IAsyncInitializer Hidden => null;
            }
            public class Leaf : Parent<(int X, int Y)>, IAsyncInitializer
            {
                public IAsyncInitializer Own => null;
                public new string Hidden => "";
                public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
            }
            """;
        var compilation = CreateCompilation().RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText(source));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        await Assert.That(GetSource(driver)).Contains("((global::Leaf)obj).Child");

        var updated = CSharpSyntaxTree.ParseText(source.Replace("public new string Hidden", "public new string Child; public new string Hidden"));
        compilation = compilation.ReplaceSyntaxTree(compilation.SyntaxTrees.Single(), updated);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out output, out _);
        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = GetSource(driver);
        await Assert.That(generated).Contains("((global::Parent<");
        await Assert.That(generated).DoesNotContain("((global::Leaf)obj).Child");
        await Assert.That(generated).Contains(")obj).Child");
        await Assert.That(generated).Contains(")obj).Hidden");
    }

    [Test]
    public async Task ConsumerTypeCanShadowAnInheritedInitializerNamespace()
    {
        var library = CreateCompilation().WithAssemblyName("Dependencies").RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            namespace Deps
            {
                public class Child : TUnit.Core.Interfaces.IAsyncInitializer
                {
                    public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
                }
            }
            public class Root
            {
                public Deps.Child Child => null;
            }
            """));
        var shadow = CSharpSyntaxTree.ParseText("public class Deps { }");
        var compilation = CreateCompilation().RemoveAllSyntaxTrees().AddReferences(library.ToMetadataReference())
            .AddSyntaxTrees(shadow, CSharpSyntaxTree.ParseText("""
                using TUnit.Core.Interfaces;
                public class Fixture : Root, IAsyncInitializer
                {
                    public IAsyncInitializer Own => null;
                    public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
                }
                """));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        await Assert.That(GetSource(driver)).Contains("PropertyName = \"Own\"");
        await Assert.That(GetSource(driver)).DoesNotContain("PropertyName = \"Child\"");

        compilation = compilation.ReplaceSyntaxTree(shadow, CSharpSyntaxTree.ParseText("public class Deps<T> { }"));
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out output, out _);
        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        await Assert.That(GetSource(driver)).Contains("PropertyName = \"Child\"");
    }

    [Test]
    public async Task InternalDuplicateDoesNotHidePublicInitializerFromAnotherReference()
    {
        var library = CreateCompilation().WithAssemblyName("Dependencies").RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            namespace Deps;
            public class Child : TUnit.Core.Interfaces.IAsyncInitializer
            {
                public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
            }
            """));
        var duplicate = CreateCompilation().WithAssemblyName("Duplicate").RemoveAllSyntaxTrees()
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText("namespace Deps; internal class Child { }"));
        var compilation = CreateCompilation().RemoveAllSyntaxTrees()
            .AddReferences(library.ToMetadataReference(), duplicate.ToMetadataReference())
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
                using TUnit.Core.Interfaces;
                public class Fixture : IAsyncInitializer
                {
                    public Deps.Child Child => null;
                    public IAsyncInitializer Own => null;
                    public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
                }
                """));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        await Assert.That(GetSource(driver)).Contains("PropertyName = \"Child\"");
    }

    [Test]
    public async Task UnrelatedFileLocalTypeDoesNotHideGenericBaseDependency()
    {
        var compilation = CreateCompilation().RemoveAllSyntaxTrees().AddSyntaxTrees(
            CSharpSyntaxTree.ParseText("file class Child { }", path: "Unrelated.cs"),
            CSharpSyntaxTree.ParseText("""
                using TUnit.Core.Interfaces;
                public class Child : IAsyncInitializer
                {
                    public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
                }
                public class Root
                {
                    public Child Inherited => null;
                }
                public class Parent<T> : Root, IAsyncInitializer
                {
                    public IAsyncInitializer Own => null;
                    public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
                }
                public class Leaf : Parent<int> { }
                """, path: "Fixture.cs"));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        await Assert.That(GetSource(driver)).Contains("PropertyName = \"Inherited\"");
    }

    [Test]
    public async Task LeafPreservesAnExclusionFromAnUnregisteredMiddleType()
    {
        var library = CreateCompilation().WithAssemblyName("MiddleAssembly").RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            using TUnit.Core.Interfaces;
            public class Root
            {
                public IAsyncInitializer Child => null;
                public virtual IAsyncInitializer Retired => null;
            }
            public class Registered : Root, IAsyncInitializer
            {
                public IAsyncInitializer Own => null;
                public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
            }
            public class Middle : Registered
            {
                public new IAsyncInitializer Child { set { } }
                [System.Obsolete("Retired", true)] public override IAsyncInitializer Retired => null;
            }
            """));
        var compilation = CreateCompilation().RemoveAllSyntaxTrees().AddReferences(library.ToMetadataReference()).AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            public class Leaf : Middle
            {
                public TUnit.Core.Interfaces.IAsyncInitializer LeafOwn => null;
            }
            """));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        await Assert.That(GetSource(driver)).Contains("(\"Child\", typeof(global::TUnit.Core.Interfaces.IAsyncInitializer), false, typeof(global::Middle).GetProperty(\"Child\", global::System.Reflection.BindingFlags.DeclaredOnly");
        await Assert.That(GetSource(driver)).Contains("(\"Retired\", typeof(global::TUnit.Core.Interfaces.IAsyncInitializer), false, typeof(global::Middle).GetProperty(\"Retired\", global::System.Reflection.BindingFlags.DeclaredOnly");
    }

    [Test]
    public async Task ConcreteGenericRegistrationsDoNotRestoreRefReturns()
    {
        var compilation = CreateCompilation().RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            using TUnit.Core.Interfaces;
            public class Root
            {
                public IAsyncInitializer Shadowed => null;
                public IAsyncInitializer Blocked => null;
            }
            public class Parent<T> : Root, IAsyncInitializer
            {
                public new ref IAsyncInitializer Shadowed => throw new System.InvalidOperationException();
                public new IAsyncInitializer Blocked { set { } }
                private IAsyncInitializer Private => null;
                protected IAsyncInitializer Protected => null;
                [System.Obsolete("removed", true)]
                public IAsyncInitializer Removed => null;
                public ref IAsyncInitializer Child => throw new System.InvalidOperationException();
                public ref readonly IAsyncInitializer Other => throw new System.InvalidOperationException();
                public IAsyncInitializer Ordinary => null;
                public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
            }
            public class Leaf : Parent<int> { }
            """));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = GetSource(driver);
        await Assert.That(generated).Contains("PropertyName = \"Ordinary\"");
        await Assert.That(generated).Contains("((global::Root)obj).Shadowed");
        await Assert.That(generated).DoesNotContain("PropertyName = \"Blocked\"");
        await Assert.That(generated).Contains("(\"Blocked\", typeof(global::TUnit.Core.Interfaces.IAsyncInitializer), false, null)");
        await Assert.That(generated).DoesNotContain("PropertyName = \"Private\"");
        await Assert.That(generated).DoesNotContain("PropertyName = \"Protected\"");
        await Assert.That(generated).DoesNotContain("PropertyName = \"Removed\"");
        await Assert.That(generated).DoesNotContain("PropertyName = \"Child\"");
        await Assert.That(generated).DoesNotContain("PropertyName = \"Other\"");
    }

    [Test]
    public async Task ChangingOnlyTheHiddenNameUpdatesAnExclusionOnlyRegistration()
    {
        const string source = """
            using TUnit.Core.Interfaces;
            public class Parent : IAsyncInitializer
            {
                public IAsyncInitializer First => null;
                public IAsyncInitializer Second => null;
                public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
            }
            public class Leaf : Parent
            {
                public new IAsyncInitializer First { set { } }
            }
            """;
        var compilation = CreateCompilation().RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText(source));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        await Assert.That(GetSource(driver)).Contains("(\"First\", typeof(global::TUnit.Core.Interfaces.IAsyncInitializer), false, null)");

        var updated = CSharpSyntaxTree.ParseText(source.Replace("new IAsyncInitializer First", "new IAsyncInitializer Second"));
        compilation = compilation.ReplaceSyntaxTree(compilation.SyntaxTrees.Single(), updated);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out output, out _);
        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        await Assert.That(GetSource(driver)).Contains("(\"Second\", typeof(global::TUnit.Core.Interfaces.IAsyncInitializer), false, null)");
        await Assert.That(GetSource(driver)).DoesNotContain("(\"First\", typeof(global::TUnit.Core.Interfaces.IAsyncInitializer), false, null)");
    }

    [Test]
    public async Task UnresolvedBaseDoesNotAbortInitializerGeneration()
    {
        var compilation = CreateCompilation().RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            using TUnit.Core.Interfaces;
            public class Fixture : GeneratedElsewhere, IAsyncInitializer
            {
                public IAsyncInitializer Child => null;
                public System.Threading.Tasks.Task InitializeAsync() => System.Threading.Tasks.Task.CompletedTask;
            }
            """));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());
        driver = driver.RunGenerators(compilation);

        await Assert.That(driver.GetRunResult().Diagnostics.Where(d => d.Id == "CS8785")).IsEmpty();
        await Assert.That(GetSource(driver)).Contains("PropertyName = \"Child\"");
    }

    private static string GetSource(GeneratorDriver driver) =>
        string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(tree => tree.ToString()));

    [Test]
    public async Task Reflected_Injection_Delegates_Propagate_The_Original_Accessor_Error()
    {
        var compilation = CreateCompilation().RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            using TUnit.Core;
            public class Dependency { }
            public class Subject
            {
                public readonly System.InvalidOperationException Error = new();
                [ClassDataSource<Dependency>]
                protected Dependency Value { get => throw Error; set => throw Error; }
            }
            """));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        using var stream = new System.IO.MemoryStream();
        var result = output.Emit(stream);
        await Assert.That(result.Success).IsTrue().Because(string.Join("\n", result.Diagnostics));

        var assembly = System.Reflection.Assembly.Load(stream.ToArray());
        var subject = Activator.CreateInstance(assembly.GetType("Subject")!)!;
        var error = subject.GetType().GetField("Error")!.GetValue(subject);
        var sourceType = assembly.GetTypes().Single(t => typeof(Interfaces.SourceGenerator.IPropertySource).IsAssignableFrom(t));
        var source = (Interfaces.SourceGenerator.IPropertySource)Activator.CreateInstance(sourceType)!;
        var metadata = source.GetPropertyMetadata().Single();
        var read = await Assert.That(() => metadata.GetProperty!(subject)).ThrowsException();
        var write = await Assert.That(() => metadata.SetProperty(subject, null)).ThrowsException();
        await Assert.That(ReferenceEquals(read, error)).IsTrue();
        await Assert.That(ReferenceEquals(write, error)).IsTrue();
    }

    [Test]
    public async Task ClosedGenericInjectionBindsTheActualBaseAccessors()
    {
        var source = """
            using TUnit.Core;
            public class Dependency { }
            public class Root<T>
            {
                public virtual Dependency Inherited { get; set; }
            }
            public class Base<T> : Root<T>
            {
                [ClassDataSource<Dependency>] public override Dependency Inherited { set => base.Inherited = value; }
                [ClassDataSource<Dependency>] public Dependency Protected { get; protected set; }
                [ClassDataSource<Dependency>] public Dependency ProtectedRead { protected get; set; }
                [ClassDataSource<Dependency>] public Dependency WriteOnly { set { } }
                [ClassDataSource<Dependency>] public Dependency Old { [System.Obsolete("old", true)] get; set; }
                [ClassDataSource<Dependency>] public Dependency Visible { get; set; }
            }
            public class Derived<T> : Base<T>
            {
                public new Dependency Protected { get; set; }
                public new Dependency ProtectedRead { get; set; }
                public new Dependency WriteOnly { get; set; }
                public new Dependency Old { get; set; }
                public new object Visible { get; set; }
            }
            public class Leaf : Derived<int> { }
            public class Fixture
            {
                [ClassDataSource<Derived<int>>] public Derived<int> Value { get; set; }
            }
            """;
        var compilation = CreateCompilation().RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText(source));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = driver.GetRunResult().GeneratedTrees.Single(tree => tree.FilePath.EndsWith("Derived_int__Generic_PropertyInjection.g.cs", StringComparison.Ordinal)).ToString();
        await Assert.That(generated).Contains("((global::Base<int>)instance).Visible");
        await Assert.That(generated).Contains("var typedInstance = (global::Base<int>)instance;");
        await Assert.That(generated).Contains("typedInstance.Visible =");
        await Assert.That(generated).Contains("typedInstance.Inherited =");
        await Assert.That(generated).Contains("typeof(global::Base<int>).GetProperty(\"Protected\", global::System.Reflection.BindingFlags.DeclaredOnly");
        await Assert.That(generated).Contains("typeof(global::Base<int>).GetProperty(\"ProtectedRead\", global::System.Reflection.BindingFlags.DeclaredOnly");
        await Assert.That(generated).DoesNotContain("typedInstance.Protected");
        await Assert.That(generated).DoesNotContain("WriteOnly");
        await Assert.That(generated).DoesNotContain("Old");
    }

    [Test]
    public async Task AddingAndRemovingAttributeUpdatesReusedDriver()
    {
        var plainSource = Source.Replace("[ClassDataSource<Fixture>]", "");
        var compilation = CreateCompilation().RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText(plainSource));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());
        driver = driver.RunGenerators(compilation);
        await Assert.That(driver.GetRunResult().GeneratedTrees).IsEmpty();

        compilation = compilation.ReplaceSyntaxTree(compilation.SyntaxTrees.Single(), CSharpSyntaxTree.ParseText(Source));
        driver = driver.RunGenerators(compilation);
        await Assert.That(GetSource(driver)).Contains("PropertyName = \"Value\"");

        compilation = compilation.ReplaceSyntaxTree(compilation.SyntaxTrees.Single(), CSharpSyntaxTree.ParseText(plainSource));
        driver = driver.RunGenerators(compilation);
        await Assert.That(driver.GetRunResult().GeneratedTrees).IsEmpty();
        await Assert.That(driver.GetRunResult().Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
    }

    private static CSharpCompilation CreateCompilation() => CSharpCompilation.Create(
        "PropertyInjectionEdits",
        [CSharpSyntaxTree.ParseText(Source)],
        ReferencesHelper.References,
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
}

