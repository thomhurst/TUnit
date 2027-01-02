using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Core.SourceGenerator.CodeGenerators.Writers;

namespace TUnit.Core.SourceGenerator.Tests;

public class AttributeInitializerCacheTests
{
    [Test]
    public async Task ArgumentFreeApplicationsDoNotReplaceExplicitArguments()
    {
        var compilation = CreateCompilation("""
            public class MarkerAttribute : System.Attribute
            {
                public MarkerAttribute(int value = 0) { }
                public int Value { get; set; }
            }
            public class Tests
            {
                [Marker] public void First() { }
                [Marker()] public void Second() { }
                [Marker(42)] public void Explicit() { }
                [Marker(Value = 17)] public void Named() { }
            }
            """);
        var writer = new AttributeWriter(compilation);

        await Assert.That(Initializer("First")).IsEqualTo("new global::MarkerAttribute()");
        await Assert.That(Initializer("Second")).IsEqualTo("new global::MarkerAttribute()");
        await Assert.That(Initializer("Explicit")).IsEqualTo("new global::MarkerAttribute(42)");
        await Assert.That(Initializer("Named")).Contains("Value = 17");
        await Assert.That(Initializer("First")).IsEqualTo("new global::MarkerAttribute()");

        string Initializer(string method) => writer.GetAttributeObjectInitializer(
            compilation.GetTypeByMetadataName("Tests")!.GetMembers(method).Single().GetAttributes().Single());
    }

    [Test]
    public async Task ConstructedAttributeTypesKeepDistinctInitializers()
    {
        var compilation = CreateCompilation("""
            public class MarkerAttribute<T> : System.Attribute { }
            public class Tests
            {
                [Marker<int>] public void First() { }
                [Marker<string>] public void Second() { }
            }
            """);
        var writer = new AttributeWriter(compilation);
        var methods = compilation.GetTypeByMetadataName("Tests")!.GetMembers();
        var first = writer.GetAttributeObjectInitializer(methods.Single(m => m.Name == "First").GetAttributes().Single());
        var second = writer.GetAttributeObjectInitializer(methods.Single(m => m.Name == "Second").GetAttributes().Single());

        await Assert.That(first).IsNotEqualTo(second);
        await Assert.That(first).Contains("MarkerAttribute<int>");
        await Assert.That(second).Contains("MarkerAttribute<string>");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task KeywordNamespacesCompileInAttributeInitializers(bool withoutSyntax)
    {
        var compilation = CreateCompilation("""
            namespace @event.@class
            {
                public class MarkerAttribute<T> : System.Attribute { }
                public class @struct { }
                public class Tests
                {
                    [Marker<@struct>] public void Run() { }
                }
            }
            """);
        var attribute = compilation.GetTypeByMetadataName("event.class.Tests")!
            .GetMembers("Run").Single().GetAttributes().Single();
        string initializer;
        if (withoutSyntax)
        {
            var writer = new CodeWriter("", includeHeader: false);
            new AttributeWriter(compilation).WriteAttributeWithoutSyntax(writer, attribute);
            initializer = writer.ToString();
        }
        else
        {
            initializer = new AttributeWriter(compilation).GetAttributeObjectInitializer(attribute);
        }

        await Assert.That(initializer).IsEqualTo(
            "new global::@event.@class.MarkerAttribute<global::@event.@class.@struct>()");
        var generated = CSharpSyntaxTree.ParseText(
            $"public class Factory {{ public object Create() => {initializer}; }}",
            new CSharpParseOptions(LanguageVersion.Preview));
        var errors = compilation.AddSyntaxTrees(generated).GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        await Assert.That(errors).IsEmpty();
    }

    [Test]
    public async Task RegisteredSemanticModelIsReusedOnlyForItsCompilation()
    {
        var tree = CSharpSyntaxTree.ParseText("public class A { }", new CSharpParseOptions(LanguageVersion.Preview));
        var compilation = CSharpCompilation.Create(
            "RegisteredModel",
            [tree],
            ReferencesHelper.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var semanticModel = compilation.GetSemanticModel(tree);
        var writer = new AttributeWriter(compilation);
        writer.RegisterSemanticModel(semanticModel);

        await Assert.That(ReferenceEquals(writer.GetSemanticModel(tree), semanticModel)).IsTrue();

        var otherCompilation = CSharpCompilation.Create(
            "OtherModel",
            [tree],
            ReferencesHelper.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var otherSemanticModel = otherCompilation.GetSemanticModel(tree);
        var otherWriter = new AttributeWriter(compilation);
        otherWriter.RegisterSemanticModel(otherSemanticModel);

        var resolved = otherWriter.GetSemanticModel(tree);
        await Assert.That(ReferenceEquals(resolved, otherSemanticModel)).IsFalse();
        await Assert.That(ReferenceEquals(resolved.Compilation, compilation)).IsTrue();
    }

    [Test]
    public async Task PlainAndNonLiteralAttributeArgumentsUseExpectedInitializers()
    {
        var compilation = CreateCompilation("""
            public enum Mode { A, B }
            public class MarkerAttribute : System.Attribute
            {
                public const int Constant = 5;
                public MarkerAttribute(object? value) { }
                public int Value { get; set; }
                public int[]? Items { get; set; }
            }
            public class Tests
            {
                [Marker(1)] public void Int() { }
                [Marker(-1)] public void Negative() { }
                [Marker(+2)] public void Positive() { }
                [Marker("text")] public void Text() { }
                [Marker(true)] public void Bool() { }
                [Marker(null)] public void Null() { }
                [Marker(default)] public void Default() { }
                [Marker(1, Value = 2)] public void NamedLiteral() { }
                [Marker(MarkerAttribute.Constant)] public void ConstantArgument() { }
                [Marker(Mode.B)] public void Enum() { }
                [Marker(typeof(int))] public void TypeOf() { }
                [Marker(nameof(Int))] public void NameOf() { }
                [Marker($"text{"1"}")] public void Interpolated() { }
                [Marker(1, Items = new int[] { 1, 2 })] public void ArrayCreation() { }
            }
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        await Assert.That(errors).IsEmpty();

        var writer = new AttributeWriter(compilation);
        await Assert.That(Initializer("Int")).IsEqualTo("new global::MarkerAttribute(1)");
        await Assert.That(Initializer("Negative")).IsEqualTo("new global::MarkerAttribute(-1)");
        await Assert.That(Initializer("Positive")).IsEqualTo("new global::MarkerAttribute(+2)");
        await Assert.That(Initializer("Text")).IsEqualTo("new global::MarkerAttribute(\"text\")");
        await Assert.That(Initializer("Bool")).IsEqualTo("new global::MarkerAttribute(true)");
        await Assert.That(Initializer("Null")).IsEqualTo("new global::MarkerAttribute(null)");
        await Assert.That(Initializer("Default")).IsEqualTo("new global::MarkerAttribute(default)");
        await Assert.That(Initializer("NamedLiteral")).Contains("Value = 2");
        await Assert.That(Initializer("ConstantArgument")).IsEqualTo("new global::MarkerAttribute(5)");
        await Assert.That(Initializer("Enum")).IsEqualTo("new global::MarkerAttribute(global::Mode.B)");
        await Assert.That(Initializer("TypeOf")).IsEqualTo("new global::MarkerAttribute(typeof(int))");
        await Assert.That(Initializer("NameOf")).IsEqualTo("new global::MarkerAttribute(\"Int\")");
        await Assert.That(Initializer("Interpolated")).IsEqualTo("new global::MarkerAttribute($\"text{\"1\"}\")");
        await Assert.That(Initializer("ArrayCreation")).Contains("new int[]");
        await Assert.That(Initializer("ArrayCreation")).Contains("1, 2");

        string Initializer(string method) => writer.GetAttributeObjectInitializer(
            compilation.GetTypeByMetadataName("Tests")!.GetMembers(method).Single().GetAttributes().Single());
    }

    [Test]
    public async Task ParameterlessOptionalAndSharedAttributesReturnStableInitializers()
    {
        var compilation = CreateCompilation("""
            using TUnit.Core;
            [assembly: Marker(7)]
            public class MarkerAttribute : System.Attribute
            {
                public MarkerAttribute(int value = 0) { }
            }
            public class PlainAttribute : System.Attribute { }
            [Marker(1)]
            public class Tests
            {
                [Test, Plain, Marker]
                public void First() { }
                [Test, Plain, Marker()]
                public void Second() { }
            }
            """);
        var writer = new AttributeWriter(compilation);
        var testsType = compilation.GetTypeByMetadataName("Tests")!;
        var first = testsType.GetMembers("First").Single();
        var second = testsType.GetMembers("Second").Single();

        var testAttribute = first.GetAttributes().Single(a => a.AttributeClass!.Name == "TestAttribute");
        var plainAttribute = first.GetAttributes().Single(a => a.AttributeClass!.Name == "PlainAttribute");
        var firstMarker = first.GetAttributes().Single(a => a.AttributeClass!.Name == "MarkerAttribute");
        var secondMarker = second.GetAttributes().Single(a => a.AttributeClass!.Name == "MarkerAttribute");
        var classMarker = testsType.GetAttributes().Single();
        var assemblyMarker = compilation.Assembly.GetAttributes().Single();

        var testInitializer = writer.GetAttributeObjectInitializer(testAttribute);
        await Assert.That(testInitializer).IsEqualTo("new global::TUnit.Core.TestAttribute()");
        await Assert.That(writer.GetAttributeObjectInitializer(testAttribute)).IsEqualTo(testInitializer);

        await Assert.That(writer.GetAttributeObjectInitializer(plainAttribute)).IsEqualTo("new global::PlainAttribute()");
        await Assert.That(writer.GetAttributeObjectInitializer(firstMarker)).IsEqualTo("new global::MarkerAttribute()");
        await Assert.That(writer.GetAttributeObjectInitializer(secondMarker)).IsEqualTo("new global::MarkerAttribute()");

        var classInitializer = writer.GetAttributeObjectInitializer(classMarker);
        await Assert.That(classInitializer).IsEqualTo("new global::MarkerAttribute(1)");
        await Assert.That(writer.GetAttributeObjectInitializer(classMarker)).IsEqualTo(classInitializer);

        var assemblyInitializer = writer.GetAttributeObjectInitializer(assemblyMarker);
        await Assert.That(assemblyInitializer).IsEqualTo("new global::MarkerAttribute(7)");
        await Assert.That(writer.GetAttributeObjectInitializer(assemblyMarker)).IsEqualTo(assemblyInitializer);

        var dependency = CreateCompilation("""
            public class ExternalMarkerAttribute : System.Attribute
            {
                public ExternalMarkerAttribute(int value) { }
            }
            [ExternalMarker(123)]
            public class Marked { }
            """);
        var dependencyAttribute = dependency.GetTypeByMetadataName("Marked")!.GetAttributes().Single();
        var mainCompilation = CSharpCompilation.Create(
            "AttributeInitializerCrossCompilation",
            [CSharpSyntaxTree.ParseText("public class Empty { }", new CSharpParseOptions(LanguageVersion.Preview))],
            ReferencesHelper.References.Cast<MetadataReference>().Append(dependency.ToMetadataReference()),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var mainWriter = new AttributeWriter(mainCompilation);
        var externalInitializer = mainWriter.GetAttributeObjectInitializer(dependencyAttribute);
        await Assert.That(externalInitializer).IsEqualTo("new global::ExternalMarkerAttribute(123)");
        await Assert.That(mainWriter.GetAttributeObjectInitializer(dependencyAttribute)).IsEqualTo(externalInitializer);
    }

    private static CSharpCompilation CreateCompilation(string source) => CSharpCompilation.Create(
        "AttributeInitializers",
        [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview))],
        ReferencesHelper.References,
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
}
