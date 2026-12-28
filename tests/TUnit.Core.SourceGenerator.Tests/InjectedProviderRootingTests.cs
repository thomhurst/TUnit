using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Core.SourceGenerator.Generators;

namespace TUnit.Core.SourceGenerator.Tests;

public class InjectedProviderRootingTests
{
    [Test]
    public async Task PropertySourcesKeepProvidersForTheSelectedAndInvokedValue()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using TUnit.Core;
            public class BaseRow
            {
                [MethodDataSource(nameof(Rows))] public int Value { get; set; }
                public static int Rows => 1;
            }
            public class Single : BaseRow { private new static int Rows() => 2; }
            public class Nested : BaseRow { private new static int Rows() => 3; }
            public class First : BaseRow { private new static int Rows() => 4; }
            public class Custom : BaseRow { private new static int Rows() => 5; }
            public class MethodFirst : BaseRow { private new static int Rows() => 6; }
            public class MethodNested : BaseRow { private new static int Rows() => 7; }
            public class Selected : BaseRow { private new static int Rows() => 8; }
            public class Unused : BaseRow { private new static int Rows() => 9; }
            public class ClassFirst : BaseRow { private new static int Rows() => 10; }
            public class ClassFactory : BaseRow { private new static int Rows() => 11; }
            public class TypedTuple : Tuple<ClassFirst, Unused> { public TypedTuple() : base(new(), new()) { } }
            public class FactoryTuple : Tuple<Func<ClassFactory>, int> { public FactoryTuple() : base(() => new(), 1) { } }
            public class DirectTuple : Tuple<Unused, int> { public DirectTuple() : base(new(), 1) { } }
            public delegate Custom Factory();
            public class SourceAttribute<T> : DataSourceGeneratorAttribute<T>
            {
                protected override IEnumerable<Func<T>> GenerateDataSources(DataGeneratorMetadata metadata)
                    => [() => default!];
            }
            public class Tests
            {
                [Source<Func<Single>>] public object Child { get; set; }
                [Source<Func<Func<Nested>>>] public object NestedChild { get; set; }
                [Source<(First, Unused)>] public object TupleChild { get; set; }
                [Source<Factory>] public object CustomChild { get; set; }
                [Source<Func<Tuple<Func<Selected>, Unused>>>] public object SelectedChild { get; set; }
                [Source<Func<Func<Func<Unused>>>>] public object NotInvoked { get; set; }
                [Source<TestDataRow<Unused>>] public object NotUnwrapped { get; set; }
                [Source<(Unused, int)>] public (Unused, int) PreservedTuple { get; set; }
                [ClassDataSource<TypedTuple>] public object ClassTuple { get; set; }
                [ClassDataSource<FactoryTuple>] public object ClassFactoryTuple { get; set; }
                [ClassDataSource(typeof(DirectTuple))] public object ClassControl { get; set; }
                public static (MethodFirst, Unused) MakeTuple() => (new(), new());
                public static Func<Func<MethodNested>> MakeNested() => () => () => new();
                public static Func<Func<Func<Unused>>> MakeUnused() => () => () => () => new();
                public static TestDataRow<Unused> MakeWrapper() => new(new Unused());
                [MethodDataSource(nameof(MakeTuple))] public object MethodTuple { get; set; }
                [MethodDataSource(nameof(MakeNested))] public object MethodChild { get; set; }
                [MethodDataSource(nameof(MakeUnused))] public object MethodControl { get; set; }
                [MethodDataSource(nameof(MakeWrapper))] public object MethodWrapper { get; set; }
                [Test] public void Verify() { }
            }
            """;
        var compilation = CSharpCompilation.Create("Consumer", [CSharpSyntaxTree.ParseText(source)],
            ReferencesHelper.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new TestMetadataGenerator(), new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(tree => tree.ToString()));
        foreach (var type in new[] { "Single", "Nested", "First", "Custom", "Selected", "MethodFirst", "MethodNested", "ClassFirst", "ClassFactory" })
            await Assert.That(generated).Contains($"DynamicDependency(\"Rows\", \"{type}\", \"Consumer\")");
        await Assert.That(generated).DoesNotContain("DynamicDependency(\"Rows\", \"Unused\"");
    }

    [Test]
    public async Task PropertySourcesKeepRowsFromProtectedIntermediateProviders()
    {
        const string source = """
            using TUnit.Core;
            public class BaseRow
            {
                [MethodDataSource(nameof(Rows))] public int Value { get; set; }
                public static int Rows => 1;
            }
            public class FromMethod : BaseRow { private new static int Rows() => 2; }
            public class FromProperty : BaseRow { private new static int Rows() => 3; }
            public class FromField : BaseRow { private new static int Rows() => 4; }
            public class Unused : BaseRow { private new static int Rows() => 5; }
            public class Holder
            {
                public static BaseRow Make() => new();
                public static BaseRow Property => new();
                public static BaseRow Field = new();
                public static BaseRow Hidden() => new();
                [MethodDataSource(nameof(Make))] public BaseRow First { get; set; }
                [MethodDataSource(nameof(Property))] public BaseRow Second { get; set; }
                [MethodDataSource(nameof(Field))] public BaseRow Third { get; set; }
                [MethodDataSource(nameof(Hidden))] public BaseRow Control { get; set; }
            }
            public class Middle : Holder
            {
                protected new static FromMethod Make() => new();
                protected new static FromProperty Property => new();
                protected new static FromField Field = new();
                private new static Unused Hidden() => new();
            }
            public class Tests : Middle
            {
                public new static Unused Property(int value) => new();
                public new static Unused Field(int value) => new();
                [Test] public void Verify() { }
            }
            """;
        var compilation = CSharpCompilation.Create("Consumer", [CSharpSyntaxTree.ParseText(source)],
            ReferencesHelper.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new TestMetadataGenerator(), new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(tree => tree.ToString()));
        foreach (var type in new[] { "FromMethod", "FromProperty", "FromField" })
            await Assert.That(generated).Contains($"DynamicDependency(\"Rows\", \"{type}\", \"Consumer\")");
        await Assert.That(generated).DoesNotContain("DynamicDependency(\"Rows\", \"Unused\"");
    }

    [Test]
    public async Task InheritedPropertySourcesKeepBothTheRegistrationAndInstanceRows()
    {
        const string source = """
            using TUnit.Core;
            public class BaseRow
            {
                [MethodDataSource(nameof(Rows))] public int Value { get; set; }
                public static int Rows => 1;
            }
            public class Registration : BaseRow { private new static int Rows() => 2; }
            public class Instance : BaseRow { private new static int Rows() => 3; }
            public class Unused : BaseRow { private new static int Rows() => 4; }
            public class Holder<T, U> where T : BaseRow, new() where U : BaseRow, new()
            {
                public static T Make() => new();
                public static U Explicit() => new();
                [MethodDataSource(nameof(Make))] public BaseRow Child { get; set; }
                [MethodDataSource(typeof(Tests), nameof(Explicit))] public BaseRow Control { get; set; }
            }
            public class Tests : Holder<Registration, Unused>
            {
                public new Instance Make() => new();
                public new static BaseRow Explicit() => new();
                [Test] public void Verify() { }
            }
            """;
        var compilation = CSharpCompilation.Create("Consumer", [CSharpSyntaxTree.ParseText(source)],
            ReferencesHelper.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new TestMetadataGenerator(), new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(tree => tree.ToString()));
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"Instance\", \"Consumer\")");
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"Registration\", \"Consumer\")");
        await Assert.That(generated).DoesNotContain("DynamicDependency(\"Rows\", \"Unused\"");
    }

    [Test]
    public async Task ClosedFixtureSourcesKeepProvidersWhenArgumentTypesStayUnchanged()
    {
        const string source = """
            using TUnit.Core;
            public class Base
            {
                [MethodDataSource(nameof(Rows))] public int Value { get; set; }
                public static int Rows => 1;
            }
            public class MethodRow : Base { private new static int Rows() => 2; }
            public class ClassRow : Base { private new static int Rows() => 3; }
            public class ParameterRow : Base { private new static int Rows() => 4; }
            public class ConstructorRow : Base { private new static int Rows() => 5; }
            public class InheritedRow : Base { private new static int Rows() => 6; }
            public class Unused : Base { private new static int Rows() => 7; }
            [GenerateGenericTest(typeof(MethodRow), typeof(ParameterRow), typeof(Unused))]
            public class Tests<T, U, V> where T : Base, new() where U : Base, new() where V : Base, new()
            {
                public static T Make() => new();
                public static U Parameter() => new();
                public static V Other() => new();
                [Test, MethodDataSource(nameof(Make))] public void Check(Base value) { }
                [Test] public void CheckParameter([MethodDataSource(nameof(Parameter))] Base value) { }
            }
            [GenerateGenericTest(typeof(ClassRow)), MethodDataSource(nameof(Make))]
            public class ClassTests<T> where T : Base, new()
            {
                public static T Make() => new();
                public ClassTests(Base value) { }
                [Test] public void Check() { }
            }
            [GenerateGenericTest(typeof(ConstructorRow))]
            public class ConstructorTests<T> where T : Base, new()
            {
                public static T Make() => new();
                public ConstructorTests([MethodDataSource(nameof(Make))] Base value) { }
                [Test] public void Check() { }
            }
            public abstract class Parent
            {
                public static Base Make() => new();
                [Test, MethodDataSource(nameof(Make))] public void Check(Base value) { }
            }
            [InheritsTests]
            public class Concrete : Parent { public new static InheritedRow Make() => new(); }
            """;
        var compilation = CSharpCompilation.Create("Consumer", [CSharpSyntaxTree.ParseText(source)],
            ReferencesHelper.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new TestMetadataGenerator(), new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(tree => tree.ToString()));
        foreach (var type in new[] { "MethodRow", "ParameterRow", "ClassRow", "ConstructorRow", "InheritedRow" })
            await Assert.That(generated).Contains($"DynamicDependency(\"Rows\", \"{type}\", \"Consumer\")");
        await Assert.That(generated).DoesNotContain("DynamicDependency(\"Rows\", \"Unused\"");
    }

    [Test]
    public async Task TypedCustomSourcesKeepProvidersForDeclaredRows()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using TUnit.Core;
            public class Base
            {
                [MethodDataSource(nameof(Rows))] public int Value { get; set; }
                public static int Rows => 1;
            }
            public class Sync : Base { private new static int Rows() => 2; }
            public class Async : Base { private new static int Rows() => 3; }
            public class Inherited : Base { private new static int Rows() => 4; }
            public class RuntimeOnly : Base { private new static int Rows() => 5; }
            public class Wrapped : Base { private new static int Rows() => 6; }
            public class Factory : Base { private new static int Rows() => 7; }
            public class FromReference : Base { private new static int Rows() => 8; }
            public class FromNullable : Base { private new static int Rows() => 9; }
            public class WrappedRowsAttribute : TypedDataSourceAttribute<TestDataRow<Wrapped>>
            {
                public override async IAsyncEnumerable<Func<Task<TestDataRow<Wrapped>>>> GetTypedDataRowsAsync(DataGeneratorMetadata metadata)
                {
                    await Task.CompletedTask;
                    yield return () => Task.FromResult(new TestDataRow<Wrapped>(new Wrapped()));
                }
            }
            public class FactoryRowsAttribute : DataSourceGeneratorAttribute<TestDataRow<Func<Factory>>>
            {
                protected override IEnumerable<Func<TestDataRow<Func<Factory>>>> GenerateDataSources(DataGeneratorMetadata metadata)
                    => [() => new(() => new Factory())];
            }
            public class ReferenceRowsAttribute : DataSourceGeneratorAttribute<TestDataRow<Tuple<FromReference, int>>>
            {
                protected override IEnumerable<Func<TestDataRow<Tuple<FromReference, int>>>> GenerateDataSources(DataGeneratorMetadata metadata)
                    => [() => new(Tuple.Create(new FromReference(), 1))];
            }
            public class NullableRowsAttribute : DataSourceGeneratorAttribute<TestDataRow<(FromNullable, int)?>>
            {
                protected override IEnumerable<Func<TestDataRow<(FromNullable, int)?>>> GenerateDataSources(DataGeneratorMetadata metadata)
                    => [() => new((new FromNullable(), 1))];
            }
            public class SyncRowsAttribute : DataSourceGeneratorAttribute<Sync>
            {
                protected override IEnumerable<Func<Sync>> GenerateDataSources(DataGeneratorMetadata metadata)
                    => [() => new Sync()];
            }
            public class AsyncRowsAttribute : AsyncDataSourceGeneratorAttribute<Async>
            {
                protected override async IAsyncEnumerable<Func<Task<Async>>> GenerateDataSourcesAsync(DataGeneratorMetadata metadata)
                {
                    await Task.CompletedTask;
                    yield return () => Task.FromResult(new Async());
                }
            }
            public abstract class Source<T> : DataSourceGeneratorAttribute<T> where T : new()
            {
                protected override IEnumerable<Func<T>> GenerateDataSources(DataGeneratorMetadata metadata)
                    => [() => new T()];
            }
            public class InheritedRowsAttribute : Source<Inherited> { }
            public class UnknownRowsAttribute : DataSourceGeneratorAttribute<Base>
            {
                protected override IEnumerable<Func<Base>> GenerateDataSources(DataGeneratorMetadata metadata)
                    => [() => new RuntimeOnly()];
            }
            public class Tests
            {
                [SyncRows] public Base First { get; set; }
                [AsyncRows] public Base Second { get; set; }
                [InheritedRows] public Base Third { get; set; }
                [UnknownRows] public Base Control { get; set; }
                [Test, WrappedRows] public void WrappedArgument(object value) { }
                [Test, FactoryRows] public void FactoryArgument(object value) { }
                [Test, ReferenceRows] public void ReferenceArguments(object value, int number) { }
                [Test, NullableRows] public void NullableArguments(object value, int number) { }
                [Test] public void Verify() { }
            }
            """;
        var compilation = CSharpCompilation.Create("Consumer", [CSharpSyntaxTree.ParseText(source)],
            ReferencesHelper.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new TestMetadataGenerator(), new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(tree => tree.ToString()));
        foreach (var type in new[] { "Sync", "Async", "Inherited", "Wrapped", "Factory", "FromReference", "FromNullable" })
            await Assert.That(generated).Contains($"DynamicDependency(\"Rows\", \"{type}\", \"Consumer\")");
        await Assert.That(generated).DoesNotContain("DynamicDependency(\"Rows\", \"RuntimeOnly\"");
    }

    [Test]
    public async Task InheritedStaticInjectionsKeepOnlyImplicitFixtureProviders()
    {
        const string source = """
            using TUnit.Core;
            public class Parent
            {
                [MethodDataSource(nameof(Rows))] public static int Value { get; set; }
                [MethodDataSource(typeof(Parent), nameof(Explicit))] public static int Other { get; set; }
                public static int Rows() => 1;
                public static int Explicit() => 2;
            }
            public class Tests : Parent
            {
                private new static int Rows() => 3;
                private new static int Explicit() => 4;
                [Test] public void Verify() { }
            }
            """;
        var compilation = CSharpCompilation.Create("Consumer", [CSharpSyntaxTree.ParseText(source)],
            ReferencesHelper.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new TestMetadataGenerator(), new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(tree => tree.ToString()));
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", typeof(global::Tests))");
        await Assert.That(generated).DoesNotContain("DynamicDependency(\"Explicit\", typeof(global::Tests))");
    }

    [Test]
    public async Task MethodSourcesKeepProvidersForStaticallyKnownRowsAndDeclaredTargets()
    {
        const string source = """
            using TUnit.Core;
            public class Base
            {
                [MethodDataSource(nameof(Rows))] public int Value { get; set; }
                public static int Rows => 1;
            }
            public class Direct : Base { private new static int Rows() => 2; }
            public class External : Base { private new static int Rows() => 3; }
            public class Generic : Base { private new static int Rows() => 4; }
            public class Closed : Base { private new static int Rows() => 5; }
            public class RuntimeOnly : Base { private new static int Rows() => 6; }
            public class Hidden : Base { private new static int Rows() => 7; }
            public class Sources
            {
                public static System.Threading.Tasks.Task<External[]> Values() =>
                    System.Threading.Tasks.Task.FromResult(new[] { new External() });
                public static Generic Value => new();
            }
            public class Holder<T> where T : Base, new()
            {
                public static T Make() => new();
                [MethodDataSource(nameof(Make))] public Base Child { get; set; }
            }
            public class Parent
            {
                public static Base Make() => new();
                [MethodDataSource(nameof(Make))] public Base Child { get; set; }
            }
            public class Receiver : Parent { public new static Hidden Make() => new(); }
            public class Tests
            {
                public static Direct Make() => new();
                public static Base Unknown() => new RuntimeOnly();
                [MethodDataSource(nameof(Make))] public Base First { get; set; }
                [MethodDataSource(typeof(Sources), nameof(Sources.Values))] public Base Second { get; set; }
                [MethodDataSource<Sources>(nameof(Sources.Value))] public Base Third { get; set; }
                [ClassDataSource] public Holder<Closed> Holder { get; set; }
                [ClassDataSource] public Receiver Receiver { get; set; }
                [MethodDataSource(nameof(Unknown))] public Base Control { get; set; }
                [Test] public void Verify() { }
            }
            """;
        var compilation = CSharpCompilation.Create("Consumer", [CSharpSyntaxTree.ParseText(source)],
            ReferencesHelper.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new TestMetadataGenerator(), new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(tree => tree.ToString()));
        foreach (var type in new[] { "Direct", "External", "Generic", "Closed", "Hidden" })
            await Assert.That(generated).Contains($"DynamicDependency(\"Rows\", \"{type}\", \"Consumer\")");
        await Assert.That(generated).DoesNotContain("DynamicDependency(\"Rows\", \"RuntimeOnly\"");
    }

    [Test]
    [Timeout(60_000)]
    public async Task GrowingTupleArgumentsStopWithoutPruningEqualDepthElements(CancellationToken cancellationToken)
    {
        const string source = """
            using System;
            using TUnit.Core;
            public class Base
            {
                [MethodDataSource(nameof(Rows))] public int Value { get; set; }
                public static int Rows => 1;
            }
            public class Fixture : Base { private new static int Rows() => 2; }
            public class Grow<T> : Tuple<Grow<Tuple<T, T>>> { public Grow() : base(null) { } }
            public class Swap<T, U> : Tuple<Swap<U, T>, T> { public Swap() : base(null, default) { } }
            [ClassDataSource]
            public class Tests
            {
                public Tests(Grow<int> growing, Swap<int, Fixture> equal) { }
                [Test] public void Verify() { }
            }
            """;
        var compilation = CSharpCompilation.Create("Consumer", [CSharpSyntaxTree.ParseText(source)],
            ReferencesHelper.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new TestMetadataGenerator());
        var result = await Task.Run(() => driver.RunGenerators(compilation, cancellationToken).GetRunResult(), cancellationToken);

        await Assert.That(result.Diagnostics.Where(d => d.Id == "CS8785")).IsEmpty();
        var generated = string.Join("\n", result.GeneratedTrees.Select(tree => tree.ToString()));
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"Fixture\", \"Consumer\")");
    }

    [Test]
    [Timeout(60_000)]
    public async Task ConvergingInjectionsReuseCompletedLayersButRetryARestrictedCycle(CancellationToken cancellationToken)
    {
        // Every layer reaches the same child twice. At the bottom A -> B -> C -> B
        // must not prevent the direct route to C from reaching A<Fixture<int>>.
        var layers = string.Concat(Enumerable.Repeat("Layer<", 14)) + "Root<int>" + new string('>', 14);
        var source = $$"""
            using TUnit.Core;
            public class Base
            {
                [MethodDataSource(nameof(Rows))] public int Value { get; set; }
                public static int Rows => 1;
            }
            public class Fixture<T> : Base { private new static int Rows() => 2; }
            public class Layer<T>
            {
                [ClassDataSource] public Left<T> Left { get; set; }
                [ClassDataSource] public Right<T> Right { get; set; }
            }
            public class Left<T> { [ClassDataSource] public T Value { get; set; } }
            public class Right<T> { [ClassDataSource] public T Value { get; set; } }
            public class Root<T>
            {
                [ClassDataSource] public C<T> Direct { get; set; }
                [ClassDataSource] public A<T> Restricted { get; set; }
            }
            public class A<T>
            {
                [ClassDataSource] public B<T> Next { get; set; }
                [ClassDataSource] public T Value { get; set; }
            }
            public class B<T>
            {
                [ClassDataSource] public A<Fixture<T>> Child { get; set; }
                [ClassDataSource] public C<T> Next { get; set; }
            }
            public class C<T> { [ClassDataSource] public B<T> Back { get; set; } }
            public class Tests
            {
                [ClassDataSource] public {{layers}} First { get; set; }
                [Test] public void Verify() { }
            }
            """;
        var compilation = CSharpCompilation.Create("Consumer", [CSharpSyntaxTree.ParseText(source)],
            ReferencesHelper.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new TestMetadataGenerator());
        var result = await Task.Run(() => driver.RunGenerators(compilation, cancellationToken).GetRunResult(), cancellationToken);

        await Assert.That(result.Diagnostics.Where(d => d.Id == "CS8785")).IsEmpty();
        var generated = string.Join("\n", result.GeneratedTrees.Select(tree => tree.ToString()));
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"Fixture`1\", \"Consumer\")");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task LessRestrictedInjectionPathsKeepTheirProvidersInEitherOrder(bool directFirst)
    {
        const string direct = "[ClassDataSource] public Wrap<T> Direct { get; set; }";
        const string indirect = "[ClassDataSource] public Box<T> ViaBox { get; set; }";
        var source = $$"""
            using TUnit.Core;
            public class Base
            {
                [MethodDataSource(nameof(Rows))] public int Value { get; set; }
                public static int Rows => 1;
            }
            public class Fixture<T> : Base { private new static int Rows() => 2; }
            public class Root<T>
            {
                {{(directFirst ? direct : indirect)}}
                {{(directFirst ? indirect : direct)}}
            }
            public class Box<T>
            {
                [ClassDataSource] public Wrap<T> Next { get; set; }
                [ClassDataSource] public T Value { get; set; }
            }
            public class Wrap<T> { [ClassDataSource] public Box<Fixture<T>> Child { get; set; } }
            public class Tests
            {
                [ClassDataSource] public Root<int> Root { get; set; }
                [Test] public void Verify() { }
            }
            """;
        var compilation = CSharpCompilation.Create("Consumer", [CSharpSyntaxTree.ParseText(source)],
            ReferencesHelper.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new TestMetadataGenerator(), new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(tree => tree.ToString()));
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"Fixture`1\", \"Consumer\")");
    }

    [Test]
    public async Task InheritedClassSourcesKeepProvidersForConcreteConstructorArguments()
    {
        const string source = """
            using TUnit.Core;
            public class BaseFixture
            {
                [MethodDataSource(nameof(Rows))] public int Value { get; set; }
                public static int Rows => 1;
            }
            public class Derived : BaseFixture { private new static int Rows() => 2; }
            public class Converted : BaseFixture
            {
                private new static int Rows() => 3;
                public static implicit operator Converted(Row row) => new();
            }
            public class Unused : BaseFixture { private new static int Rows() => 4; }
            public class Row { }
            [ClassDataSource] public abstract class Parent { }
            public class Direct : Parent
            {
                public Direct(Unused value) { }
                [TestConstructor]
                public Direct(Derived value) { }
                [Test] public void Verify() { }
            }
            [ClassDataSource<Row>] public abstract class Ancestor { }
            public abstract class Middle : Ancestor { }
            public class Concrete : Middle
            {
                public Concrete(Converted value) { }
                [Test] public void Verify() { }
            }
            public class Control : Parent
            {
                public Control(Unused value) { }
            }
            """;
        var compilation = CSharpCompilation.Create("Consumer", [CSharpSyntaxTree.ParseText(source)],
            ReferencesHelper.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new TestMetadataGenerator(), new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(tree => tree.ToString()));
        foreach (var type in new[] { "Derived", "Converted" })
            await Assert.That(generated).Contains($"DynamicDependency(\"Rows\", \"{type}\", \"Consumer\")");
        await Assert.That(generated).DoesNotContain("DynamicDependency(\"Rows\", \"Unused\"");
    }

    [Test]
    public async Task TupleSubclassesKeepProvidersOnShallowerRepeatedPaths()
    {
        // The long path first reaches Hop<Leaf> at depth 49 and Leaf at the expansion limit.
        var chain = string.Concat(Enumerable.Repeat("Hop<", 49)) + "Leaf" + new string('>', 49);
        var source = $$"""
            using TUnit.Core;
            public class Base
            {
                [MethodDataSource(nameof(Rows))] public int Value { get; set; }
                public static int Rows => 1;
            }
            public class Fixture : Base { public new static int Rows => 2; }
            public class TailFixture : Base { private new static int Rows() => 3; }
            public class Tail : System.Tuple<TailFixture> { public Tail() : base(new()) { } }
            public class Leaf : System.Tuple<Fixture, int> { public Leaf() : base(new(), 0) { } }
            public class Hop<T> : System.Tuple<T> { public Hop(T value) : base(value) { } }
            public class RowBase : System.Tuple<{{chain}}, Hop<Leaf>, Row, int, int, int, int, Tail>
            {
                public RowBase() : base(null, new(new()), null, 0, 0, 0, 0, new()) { }
            }
            public class Row : RowBase { }
            public class Tests
            {
                public static Row GetRow() => new();
                [Test, MethodDataSource(nameof(GetRow))]
                public void Check(Row value) { }
            }
            """;
        var compilation = CSharpCompilation.Create("Consumer", [CSharpSyntaxTree.ParseText(source)],
            ReferencesHelper.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new TestMetadataGenerator(), new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(tree => tree.ToString()));
        await Assert.That(generated.Split("DynamicDependency(\"Rows\", \"Fixture\", \"Consumer\")").Length).IsEqualTo(2);
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"TailFixture\", \"Consumer\")");
    }

    [Test]
    public async Task TupleArgumentsKeepProvidersForNestedAndSubstitutedElements()
    {
        const string source = """
            using TUnit.Core;
            public class Base
            {
                [MethodDataSource(nameof(Rows))] public int Value { get; set; }
                public static int Rows => 1;
            }
            public class Direct : Base { private new static int Rows() => 2; }
            public class Nested : Base { private new static int Rows() => 3; }
            public class Constructor : Base { private new static int Rows() => 4; }
            public class Method : Base { private new static int Rows() => 5; }
            public class Fixture : Base { private new static int Rows() => 6; }
            public class Unused : Base { private new static int Rows() => 7; }
            [MethodDataSource(nameof(Arguments))]
            public class Tests
            {
                public static (Constructor, int) Arguments() => (new(), 0);
                public Tests((Constructor, int) value) { }
                public static (Direct, int) Pair() => (new(), 0);
                [Test, MethodDataSource(nameof(Pair))]
                public void Check((Direct, int) value) { }
                public static System.Tuple<int, (Nested, int)?> Mixed() => new(0, (new(), 0));
                [Test, MethodDataSource(nameof(Mixed))]
                public void Reference(System.Tuple<int, (Nested, int)?> value) { }
                public static (Method, int) GenericPair() => (new(), 0);
                [Test, GenerateGenericTest(typeof(Method)), MethodDataSource(nameof(GenericPair))]
                public void Generic<T>((T, int) value) { }
                [ClassDataSource] public (Unused, int) Property { get; set; }
            }
            [GenerateGenericTest(typeof(Fixture))]
            public class GenericTests<T>
            {
                [Test] public void Verify([ClassDataSource] (T, int) value) { }
            }
            """;
        var compilation = CSharpCompilation.Create("Consumer", [CSharpSyntaxTree.ParseText(source)],
            ReferencesHelper.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new TestMetadataGenerator(), new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(tree => tree.ToString()));
        foreach (var type in new[] { "Direct", "Nested", "Constructor", "Method", "Fixture" })
            await Assert.That(generated).Contains($"DynamicDependency(\"Rows\", \"{type}\", \"Consumer\")");
        await Assert.That(generated).DoesNotContain("DynamicDependency(\"Rows\", \"Unused\"");
    }

    [Test]
    public async Task GenericMethodArgumentsKeepProvidersForExplicitAndInferredEntries()
    {
        const string source = """
            using TUnit.Core;
            public class Base
            {
                [MethodDataSource(nameof(Rows))] public int Value { get; set; }
                public static int Rows => 1;
            }
            public class Explicit : Base { private new static int Rows() => 2; }
            public class Inferred : Base { private new static int Rows() => 3; }
            public class Generic<T> : Base { private new static int Rows() => 4; }
            public class Parameter : Base { private new static int Rows() => 5; }
            public class Unused : Base { private new static int Rows() => 6; }
            public class Tests
            {
                public static Explicit ExplicitValue() => new();
                public static Inferred InferredValue() => new();
                [Test, GenerateGenericTest(typeof(Explicit)), MethodDataSource(nameof(ExplicitValue))]
                public void Check<T>(T value) { }
                [Test, MethodDataSource(nameof(InferredValue))]
                public void Infer<T>(T value) { }
                [Test, ClassDataSource, GenerateGenericTest(typeof(Generic<int>)), GenerateGenericTest(typeof(Generic<string>))]
                public void Several<T>(T value) { }
                [Test, GenerateGenericTest(typeof(Parameter))]
                public void FromParameter<T>([ClassDataSource] T value) { }
                [Test, GenerateGenericTest(typeof(Unused))]
                public void WithoutParameter<T>() { }
            }
            """;
        var compilation = CSharpCompilation.Create("Consumer", [CSharpSyntaxTree.ParseText(source)],
            ReferencesHelper.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new TestMetadataGenerator(), new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(tree => tree.ToString()));
        foreach (var type in new[] { "Explicit", "Inferred", "Parameter" })
            await Assert.That(generated).Contains($"DynamicDependency(\"Rows\", \"{type}\", \"Consumer\")");
        await Assert.That(generated.Split("DynamicDependency(\"Rows\", \"Generic`1\", \"Consumer\")").Length).IsEqualTo(2);
        await Assert.That(generated).DoesNotContain("DynamicDependency(\"Rows\", \"Unused\"");
    }

    [Test]
    public async Task NestedClosedFixturesKeepDistinctProvidersAndStopAtRecursiveInjections()
    {
        const string source = """
            using TUnit.Core;
            public class Base
            {
                [MethodDataSource(nameof(Rows))] public int Value { get; set; }
                public static int Rows => 1;
            }
            public class Deep : Base { private new static int Rows() => 2; }
            public class Left : Base { private new static int Rows() => 3; }
            public class Right : Base { private new static int Rows() => 4; }
            public class Cyclic : Base { private new static int Rows() => 5; }
            public class Expanding : Base { private new static int Rows() => 6; }
            public class Unused : Base { private new static int Rows() => 7; }
            public class Holder<T> { [ClassDataSource] public T Child { get; set; } }
            public class Pair<T, U, V>
            {
                [ClassDataSource] public Holder<T> First { get; set; }
                [ClassDataSource] public Holder<U> Second { get; set; }
                public V Other { get; set; }
            }
            public class Cycle<T> { [ClassDataSource] public Link<T> Next { get; set; } }
            public class Link<T> : Holder<T> { [ClassDataSource] public Cycle<T> Back { get; set; } }
            public class Growing<T> : Holder<T> { [ClassDataSource] public Growing<Holder<T>> Next { get; set; } }
            public class Tests
            {
                [ClassDataSource] public Holder<Holder<Holder<Deep>>> First { get; set; }
                [ClassDataSource] public Pair<Left, Right, Unused> Second { get; set; }
                [ClassDataSource] public Cycle<Cyclic> Third { get; set; }
                [ClassDataSource] public Growing<Expanding> Fourth { get; set; }
                [Test] public void Verify() { }
            }
            """;
        var compilation = CSharpCompilation.Create("Consumer", [CSharpSyntaxTree.ParseText(source)],
            ReferencesHelper.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new TestMetadataGenerator(), new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(tree => tree.ToString()));
        foreach (var type in new[] { "Deep", "Left", "Right", "Cyclic", "Expanding" })
            await Assert.That(generated).Contains($"DynamicDependency(\"Rows\", \"{type}\", \"Consumer\")");
        await Assert.That(generated).DoesNotContain("DynamicDependency(\"Rows\", \"Unused\"");
    }

    [Test]
    public async Task ClosedGenericInjectionUsesTheSubstitutedFixtureTypes()
    {
        const string source = """
            using TUnit.Core;
            public class Base
            {
                [MethodDataSource(nameof(Rows))] public int Value { get; set; }
                public static int Rows => 1;
            }
            public class Derived : Base { private new static int Rows() => 2; }
            public class Nested : Base { private new static int Rows() => 3; }
            public class Argument : Base { private new static int Rows() => 4; }
            public class Unrelated : Base { private new static int Rows() => 5; }
            public class Holder<T>
            {
                [ClassDataSource] public T Child { get; set; }
            }
            public class Middle<T> : Holder<T> { }
            public class Tests : Middle<Derived>
            {
                [ClassDataSource<Holder<Nested>>] public Holder<Nested> Fixture { get; set; }
                [Test] public void Verify() { }
            }
            [GenerateGenericTest(typeof(Argument))]
            public class GenericTests<T>
            {
                [Test, ClassDataSource] public void Verify(T value) { }
            }
            public class Plain<T> { public T Child { get; set; } }
            public class Control : Plain<Unrelated> { [Test] public void Verify() { } }
            """;
        var compilation = CSharpCompilation.Create("Consumer", [CSharpSyntaxTree.ParseText(source)],
            ReferencesHelper.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new TestMetadataGenerator(), new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(tree => tree.ToString()));
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"Derived\", \"Consumer\")");
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"Nested\", \"Consumer\")");
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"Argument\", \"Consumer\")");
        await Assert.That(generated).DoesNotContain("DynamicDependency(\"Rows\", \"Unrelated\"");
    }

    [Test]
    public async Task RuntimeMethodSourceWrappersKeepCandidateProvidersOnlyOnTheirFixtureHierarchy()
    {
        const string source = """
            using TUnit.Core;
            public class RowsAttribute : MethodDataSourceAttribute
            {
                public RowsAttribute() : base("Rows") { }
            }
            public class ForwardAttribute(string name) : MethodDataSourceAttribute(name);
            public class ExplicitAttribute() : MethodDataSourceAttribute<Base>("Rows");
            public class Base
            {
                [Rows] public int Value { get; set; }
                public static int Rows => 1;
            }
            public class Middle : Base { protected new static int Rows() => 2; }
            public class Derived : Middle
            {
                private new static int Rows => 3;
                private void Helper() { }
                [Test] public void Verify() { }
            }
            public class Fixture : Base { private new static int Rows = 4; }
            public class PublicFixture : Base { public new static int Rows => 8; }
            public class Known
            {
                [Forward(nameof(Rows))] public int Value { get; set; }
                [Arguments(9)] public int Constant { get; set; }
                [Explicit] public int Other { get; set; }
                public static int Rows => 5;
            }
            public class Control : Known
            {
                [ClassDataSource<Fixture>] public Fixture Injected { get; set; }
                [ClassDataSource] public PublicFixture OtherFixture { get; set; }
                private new static int Rows => 6;
                private static int Unrelated => 7;
                [Test] public void Verify() { }
            }
            """;
        var compilation = CSharpCompilation.Create("Consumer", [CSharpSyntaxTree.ParseText(source)],
            ReferencesHelper.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new TestMetadataGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(tree => tree.ToString()));
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", typeof(global::Derived))");
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"Middle\", \"Consumer\")");
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"Fixture\", \"Consumer\")");
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"PublicFixture\", \"Consumer\")");
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", typeof(global::Control))");
        await Assert.That(generated).DoesNotContain("DynamicDependency(\"Helper\"");
        await Assert.That(generated).DoesNotContain("DynamicDependency(\"Unrelated\"");
    }

    [Test]
    public async Task NonTestFixturesKeepInheritedProvidersAcrossClassMethodAndCustomSources()
    {
        const string source = """
            using TUnit.Core;
            public class Base
            {
                [MethodDataSource(nameof(Rows))] public int Value { get; set; }
                public static int Rows => 1;
            }
            public class StaticFixture : Base { private new static int Rows() => 2; }
            public class Explicit : Base { private new static int Rows() => 3; }
            public class Converted : Base
            {
                private new static int Rows() => 9;
                public static implicit operator Converted(Explicit value) => new();
            }
            public class ConvertedByType : Base
            {
                private new static int Rows() => 10;
                public static implicit operator ConvertedByType(Explicit value) => new();
            }
            public class Inferred : Base { private new static int Rows() => 4; }
            public class FromMethod : Base { private new static int Rows() => 5; }
            public class FromExternal : Base { private new static int Rows() => 6; }
            public class FromInstance : Base { private new static int Rows() => 7; }
            public class FromContainer : Base { private new static int Rows() => 8; }
            public class ResolveAttribute : DependencyInjectionDataSourceAttribute<object>
            {
                public override object CreateScope(DataGeneratorMetadata metadata) => new();
                public override object Create(object scope, System.Type type) => new FromContainer();
            }
            public class Sources
            {
                public static FromExternal GetExternal() => new();
            }
            public class Container
            {
                [ClassDataSource<StaticFixture>] public static StaticFixture First { get; set; }
                [ClassDataSource(typeof(Explicit))] public Base Second { get; set; }
                [ClassDataSource(typeof(Explicit))] public ConvertedByType ByType { get; set; }
                [ClassDataSource<Explicit>] public Converted Converted { get; set; }
                [ClassDataSource] public Inferred Third { get; set; }
                [Resolve] public FromContainer Injected { get; set; }
                public static FromMethod GetFixture() => new();
                public FromInstance GetInstance() => new();
                [Test, MethodDataSource(nameof(GetFixture))] public void TestMethod(FromMethod value) { }
                [Test, MethodDataSource<Sources>(nameof(Sources.GetExternal))] public void TestExternal(FromExternal value) { }
                [Test, InstanceMethodDataSource(nameof(GetInstance))] public void TestInstance(FromInstance value) { }
            }
            """;
        var compilation = CSharpCompilation.Create("Consumer", [CSharpSyntaxTree.ParseText(source)],
            ReferencesHelper.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new TestMetadataGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(tree => tree.ToString()));
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"StaticFixture\", \"Consumer\")");
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"Explicit\", \"Consumer\")");
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"Converted\", \"Consumer\")");
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"ConvertedByType\", \"Consumer\")");
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"Inferred\", \"Consumer\")");
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"FromMethod\", \"Consumer\")");
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"FromExternal\", \"Consumer\")");
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"FromInstance\", \"Consumer\")");
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"FromContainer\", \"Consumer\")");
        await Assert.That(generated).Contains("static TUnit_PropertyRegistration()");
    }
}
