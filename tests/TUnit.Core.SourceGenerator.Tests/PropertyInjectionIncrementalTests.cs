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
                public new Dependency Child { get => base.Child; set => base.Child = value; }
                public new Dependency Other { get => base.Other; set => base.Other = value; }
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

