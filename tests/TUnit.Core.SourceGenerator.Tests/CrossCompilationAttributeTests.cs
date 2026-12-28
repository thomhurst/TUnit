using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Core.SourceGenerator.CodeGenerators;
using TUnit.Core.SourceGenerator.CodeGenerators.Writers;
using TUnit.Core.SourceGenerator.Generators;

namespace TUnit.Core.SourceGenerator.Tests;

/// <summary>
/// Regression tests for https://github.com/thomhurst/TUnit/issues/6854.
/// In IDE workspaces (C# DevKit, Visual Studio, Rider) project references are
/// <see cref="CompilationReference"/>s rather than PE references, so attributes applied
/// in a referenced project keep an <see cref="AttributeData.ApplicationSyntaxReference"/>
/// into that project's syntax trees. Asking the consuming compilation for a semantic model
/// on such a tree throws "SyntaxTree is not part of the compilation" and crashes the generator.
/// </summary>
public class CrossCompilationAttributeTests
{
    private const string BaseSource =
        """
        using TUnit.Core;

        [Category("FromBase")]
        [Retry(3)]
        public abstract class BaseTests
        {
            private sealed class Hidden { }

            [Test]
            [Arguments(typeof(Hidden))]
            [Arguments(typeof(Hidden[]))]
            public void InheritedPrivateType(System.Type value) { }

            [Test]
            [Arguments(1, 2)]
            [Timeout(5_000)]
            [DisplayName("Inherited $a $b")]
            public void Inherited(int a, int b)
            {
            }

            [Test]
            [Arguments(123_999.00000000000000001, Skip = "from base", Categories = new[] { "slow" })]
            [Arguments(-1.5)]
            [Arguments(+0.5)]
            [Arguments(1.5f)]
            [Arguments(2e1)]
            [Arguments(new object[] { 2.5 })]
            [Arguments(100L)]
            [Arguments(100U)]
            [Arguments(0x1F)]
            [Arguments(0b1010)]
            [Arguments("3\n")]
            [Arguments("1.5")]
            [Arguments("1e2")]
            public void InheritedDecimal(decimal value)
            {
            }

            [Test]
            [Arguments("abc")]
            [Arguments("0x10")]
            [Arguments("42")]
            [Arguments("say \"hi\"\\")]
            public void InheritedNullableIntFromString(int? value)
            {
            }

            [Test]
            [Arguments("abc")]
            [Arguments("0x10")]
            [Arguments("42")]
            [Arguments("say \"hi\"\\")]
            public void InheritedIntFromString(int value)
            {
            }

            [Test]
            [Arguments(new object[] { new string[] { "1", "2" } })]
            [Arguments(new object[] { new object[] { 3, "4" } })]
            public void InheritedIntArrayFromStrings(int[] values)
            {
            }

            [Test]
            [Arguments("1.5")]
            public void InheritedNullableDoubleFromString(double? value)
            {
            }

            [Test]
            [Arguments("1.5")]
            public void InheritedDoubleFromString(double value)
            {
            }

            [Test]
            [Arguments("1.5")]
            [Arguments("abc")]
            [Arguments("1e2")]
            public void InheritedNullableDecimalFromString(decimal? value)
            {
            }

            [Test]
            [Arguments(0, new string[] { "5", "6" })]
            public void InheritedIntArrayAfterMarker(int marker, int[] values)
            {
            }

            [Test]
            [Arguments(new object[] { new string[] { "7", "8", "9" } })]
            public void InheritedIntArrayWithOptional(int[] values, int other = 0)
            {
            }

            [Test]
            [Arguments("a")]
            public void InheritedCharFromString(char value)
            {
            }

            [Test]
            [Arguments("12")]
            public void InheritedNintFromString(nint value)
            {
            }

            [Test]
            [Arguments("00000000-0000-0000-0000-000000000000")]
            [Arguments("abc")]
            public void InheritedNullableGuidFromString(System.Guid? value)
            {
            }

            [Test]
            [Arguments("00000000-0000-0000-0000-000000000000")]
            public void InheritedGuidFromString(System.Guid value)
            {
            }

            [Test]
            [Arguments("2020-01-02")]
            public void InheritedNullableDateTimeFromString(System.DateTime? value)
            {
            }

            [Test]
            [Arguments("00:00:01")]
            public void InheritedNullableTimeSpanFromString(System.TimeSpan? value)
            {
            }

            [Test]
            [Arguments(0, new string[] { "42" })]
            public void InheritedNullableIntArrayFromStrings(int marker, int?[] values)
            {
            }

            [Test]
            [Arguments(0, new string[] { "00000000-0000-0000-0000-000000000000" })]
            public void InheritedNullableGuidArrayFromStrings(int marker, System.Guid?[] values)
            {
            }

            [Test]
            [Arguments("Friday")]
            public void InheritedEnumFromString(System.DayOfWeek value)
            {
            }

            [Test]
            [Arguments(1, new object[] { null, new string[] { "43" } })]
            [Arguments(2, new object[] { null, new int[] { 44 } })]
            public void InheritedJaggedArray(int marker, int[][] values)
            {
            }

            [Test]
            [Arguments(3, new object[] { (string[])null, new string[] { "45", null } })]
            [Arguments(4, new object[] { "46", new object[] { null, 47, "abc" } })]
            public void InheritedNullableJaggedArray(int marker, int?[][] values)
            {
            }

            [Test]
            [Arguments(5, new object[] { new string[] { "00000000-0000-0000-0000-000000000000", "abc" } })]
            public void InheritedNullableGuidJaggedArray(int marker, System.Guid?[][] values)
            {
            }

            [Test]
            [Arguments(6, new object[] { new object[] { new string[] { "1e2" } } })]
            public void InheritedDecimalJaggedArray(int marker, decimal[][][] values)
            {
            }

            [Test]
            [Arguments(7, new object[] { new string[] { "a", "abc" } })]
            public void InheritedCharJaggedArray(int marker, char[][] values)
            {
            }

            [Test]
            [Arguments(8, new object[] { new string[] { "Friday", "Someday" } })]
            public void InheritedEnumJaggedArray(int marker, System.DayOfWeek[][] values)
            {
            }

            [Test]
            [Arguments(null)]
            [Arguments("1.5")]
            [Arguments("1e2")]
            public void InheritedNullable(decimal? value)
            {
            }
        }

        [Arguments(0.1)]
        [Arguments("3\n")]
        public abstract class DecimalRows;

        [Arguments(1.5)]
        public abstract class IntegerRows;

        [Arguments<int>(3)]
        public abstract class GenericRows;

        [Arguments<int[]>(new int[] { 1, 2 })]
        public abstract class GenericArrayRows;

        [Arguments<object[]>(new object[] { System.DayOfWeek.Monday, (System.DayOfWeek)99 })]
        public abstract class GenericEnumArrayRows;

        [Arguments<int[]>(null)]
        public abstract class GenericNullArrayRows;
        """;

    private const string DerivedSource =
        """
        using TUnit.Core;

        [InheritsTests]
        public class DecimalDerived(decimal value) : DecimalRows
        {
            [Test] public void Run() { }
        }

        public class IntegerDerived(int value) : IntegerRows
        {
            [Test] public void Run() { }
        }

        public class GenericDerived(decimal value) : GenericRows
        {
            [Test] public void Run() { }
        }

        public class GenericArrayDerived(int[] value) : GenericArrayRows
        {
            [Test] public void Run() { }
        }

        public class GenericEnumArrayDerived(object[] value) : GenericEnumArrayRows
        {
            [Test] public void Run() { }
        }

        public class GenericNullArrayDerived(int[] value) : GenericNullArrayRows
        {
            [Test] public void Run() { }
        }

        [InheritsTests]
        public class DerivedTests : BaseTests
        {
            [Test]
            public void Own()
            {
            }
        }
        """;

    [Test]
    public async Task AttributeWriter_FallsBackToTypedConstants_ForAttributesFromReferencedCompilation()
    {
        var references = CreateIsolatedReferences();
        var baseCompilation = CreateCompilation("CrossCompilationBase", BaseSource, references);
        var derivedCompilation = CreateCompilation("CrossCompilationDerived", DerivedSource, references, baseCompilation.ToMetadataReference());

        var derivedType = derivedCompilation.GetTypeByMetadataName("DerivedTests")!;
        var baseAttributes = derivedType.BaseType!.GetAttributes();

        // Precondition: this is the IDE shape — syntax references exist but point into another compilation.
        await Assert.That(baseAttributes.Length).IsEqualTo(2);
        foreach (var attribute in baseAttributes)
        {
            await Assert.That(attribute.ApplicationSyntaxReference).IsNotNull();
            await Assert.That(derivedCompilation.ContainsSyntaxTree(attribute.ApplicationSyntaxReference!.SyntaxTree)).IsFalse();
        }

        var attributeWriter = new AttributeWriter(derivedCompilation);
        var codeWriter = new CodeWriter("", includeHeader: false);

        attributeWriter.WriteAttributes(codeWriter, baseAttributes);
        var output = codeWriter.ToString();

        await Assert.That(output).Contains("new global::TUnit.Core.CategoryAttribute(\"FromBase\")");
        await Assert.That(output).Contains("new global::TUnit.Core.RetryAttribute(3)");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TestMetadataGenerator_DoesNotThrow_ForAttributesFromReferencedCompilation(bool useMetadataReference)
    {
        var references = CreateIsolatedReferences();
        var baseCompilation = CreateCompilation("CrossCompilationBase", BaseSource, references);
        using var assembly = new MemoryStream();
        MetadataReference reference = baseCompilation.ToMetadataReference();
        if (useMetadataReference)
        {
            await Assert.That(baseCompilation.Emit(assembly).Success).IsTrue();
            reference = MetadataReference.CreateFromImage(assembly.ToArray());
        }
        var derivedCompilation = CreateCompilation(
            "CrossCompilationDerived",
            DerivedSource,
            references,
            reference)
            .AddSyntaxTrees(
                Parse(
                    """
                    namespace System.Diagnostics.CodeAnalysis;

                    public class ExcludeFromCodeCoverageAttribute : Attribute;
                    """),
                Parse(
                    """
                    namespace System.Diagnostics.CodeAnalysis;

                    public class UnconditionalSuppressMessageAttribute : Attribute;
                    """));

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new TestMetadataGenerator().AsSourceGenerator()], parseOptions: ParseOptions);

        driver = driver.RunGeneratorsAndUpdateCompilation(derivedCompilation, out var outputCompilation, out var generatorDiagnostics);

        var generatorResult = driver.GetRunResult().Results.Single();

        await Assert.That(generatorResult.Exception).IsNull();
        await Assert.That(generatorDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();

        var generated = string.Join(Environment.NewLine, generatorResult.GeneratedSources.Select(s => s.SourceText.ToString()));

        // Class-level attributes inherited from the referenced project (per-class helper path)
        await Assert.That(generated).Contains("new global::TUnit.Core.CategoryAttribute(\"FromBase\")");
        await Assert.That(generated).Contains("new global::TUnit.Core.RetryAttribute(3)");

        // Method-level attributes on the inherited test method ([InheritsTests] path)
        await Assert.That(generated).Contains("new global::TUnit.Core.TimeoutAttribute(5000)");
        await Assert.That(generated).Contains("new global::TUnit.Core.DisplayNameAttribute(\"Inherited $a $b\")");
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(1, 2)");

        if (!useMetadataReference)
        {
            // [Arguments] from the referenced project: numeric literals for decimal parameters keep their
            // source text (a double TypedConstant would round 123_999.00000000000000001), named arguments
            // are preserved, and a non-literal argument such as the array form uses the typed constant.
            await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(123_999.00000000000000001m)");
            await Assert.That(generated).Contains("Skip = \"from base\"");
            await Assert.That(generated).Contains("Categories = ");
            await Assert.That(generated).Contains("\"slow\"");
            await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(-1.5m)");
            await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(0.5m)");
            await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(1.5m)");
            await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(2e1m)");
            await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(2.5m)");
        }

        // Hex/binary prefixes and integral suffixes have no decimal literal form: appending "m" to the
        // source text would not compile, so these come from the typed constants.
        await Assert.That(generated).DoesNotContain("100Lm");
        await Assert.That(generated).DoesNotContain("100Um");
        await Assert.That(generated).DoesNotContain("0x1Fm");
        await Assert.That(generated).DoesNotContain("0x1m");
        await Assert.That(generated).DoesNotContain("0b1010m");

        // Referenced class rows retain boxed values for runtime constructor conversion.
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(0.10000000000000001d)");
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(1.5d)");
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute<int>(3)");

        await Assert.That(generated).Contains("global::System.DayOfWeek.Monday");
        await Assert.That(generated).Contains("(global::System.DayOfWeek)99");

        // String rows for non-string parameters stay strings, as in same-project and reflection mode,
        // so the runtime conversion handles them.
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(\"3\\n\")");
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(\"1e2\")");
        await Assert.That(generated).DoesNotContain("ParseDecimalWithCultureFallback");
        await Assert.That(generated).DoesNotContain("DecimalParsingHelper");
        await Assert.That(generated).DoesNotContain("decimal.Parse(");
        await Assert.That(generated).DoesNotContain("System.Decimal.Parse(");
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(\"abc\")");
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(\"0x10\")");
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(\"say \\\"hi\\\"\\\\\")");
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(\"1.5\")");
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(\"42\")");
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(\"00000000-0000-0000-0000-000000000000\")");
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(\"2020-01-02\")");
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(\"00:00:01\")");
        await Assert.That(generated).DoesNotContain("ArgumentsAttribute(int.Parse");
        await Assert.That(generated).DoesNotContain("ArgumentsAttribute(double.Parse");
        await Assert.That(generated).DoesNotContain("ArgumentsAttribute(global::System.Guid.Parse");
        await Assert.That(generated).DoesNotContain("ArgumentsAttribute(global::System.DateTime.Parse");
        await Assert.That(generated).DoesNotContain("ArgumentsAttribute(global::System.TimeSpan.Parse");

        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(\"Friday\")");

        // String elements for a value type stay strings too, so the array keeps its source element type.
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(0, new string[] { \"42\" })");
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(0, new string[] { \"00000000-0000-0000-0000-000000000000\" })");
        // A jagged row gets the declared array type, as Native AOT cannot convert its inner arrays.
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(1, new int[][] { global::TUnit.Core.Helpers.CastHelper.Cast<int[]>(null), new int[] { global::TUnit.Core.Helpers.CastHelper.Cast<int>(\"43\") } })");
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(2, new int[][] { null, new int[] { 44 } })");
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(3, new int?[][] { global::TUnit.Core.Helpers.CastHelper.Cast<int?[]>(null), new int?[] { global::TUnit.Core.Helpers.CastHelper.Cast<int?>(\"45\"), global::TUnit.Core.Helpers.CastHelper.Cast<int?>(null) } })");
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(4, new int?[][] { global::TUnit.Core.Helpers.CastHelper.Cast<int?[]>(\"46\"), new int?[] { global::TUnit.Core.Helpers.CastHelper.Cast<int?>(null), global::TUnit.Core.Helpers.CastHelper.Cast<int?>(47), global::TUnit.Core.Helpers.CastHelper.Cast<int?>(\"abc\") } })");
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(6, new decimal[][][] { new decimal[][] { new decimal[] { global::TUnit.Core.Helpers.CastHelper.Cast<decimal>(\"1e2\") } } })");
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(7, new char[][] { new char[] { global::TUnit.Core.Helpers.CastHelper.Cast<char>(\"a\"), global::TUnit.Core.Helpers.CastHelper.Cast<char>(\"abc\") } })");
        await Assert.That(generated).Contains("new global::System.Guid?[] { global::TUnit.Core.Helpers.CastHelper.Cast<global::System.Guid?>(\"00000000-0000-0000-0000-000000000000\")");
        await Assert.That(generated).Contains("new global::System.DayOfWeek[] { global::TUnit.Core.Helpers.CastHelper.Cast<global::System.DayOfWeek>(\"Friday\")");

        await Assert.That(generated).DoesNotContain("(int)abc");
        // A lone array row value is one argument, as in reflection mode. Without the object cast a
        // reference-type array would bind as the params array itself and spread into several values.
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute((object)new string[] { \"1\", \"2\" })");
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute((object)new object[] { 3, \"4\" })");
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute((object)new string[] { \"7\", \"8\", \"9\" })");
        // Beside other values the array keeps its source element type rather than the parameter's.
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(0, new string[] { \"5\", \"6\" })");
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(\"a\")");
        // A non-trailing int[] parameter converts the string[] row element by element, without the
        // reflection array conversion that Native AOT lacks.
        await Assert.That(generated).Contains("instance.InheritedIntArrayWithOptional((args[0] switch { int[] __array0 => __array0, global::System.Array { Rank: 1 } __arraySource0 when !global::TUnit.Core.Converters.AotConverterRegistry.TryGetConverter(__arraySource0.GetType(), typeof(int[]), out _) => global::TUnit.Core.Helpers.CastHelper.ToTrailingArray<int>(__arraySource0), var __arrayOther0 => global::TUnit.Core.Helpers.CastHelper.Cast<int[]>(__arrayOther0) })");
        // nint also stays a string literal (one rule for any non-string target), so the runtime
        // conversion handles it; the compilation check below covers the generated code.
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(\"12\")");
        await Assert.That(generated).DoesNotContain("nint.Parse(\"12\"");

        // [Arguments(null)] binds null to the params array itself.
        await Assert.That(generated).Contains("new global::TUnit.Core.ArgumentsAttribute(null)");

        var compilationErrors = outputCompilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.ToString())
            .ToList();

        await Assert.That(compilationErrors).IsEmpty();
    }

    private static CSharpCompilation CreateCompilation(string assemblyName, string source, MetadataReference[] references, params MetadataReference[] additionalReferences)
    {
        return CSharpCompilation.Create(
            assemblyName,
            [Parse(source)],
            [..references, ..additionalReferences],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.Preview);

    // Roslyn caches assembly symbols on each reference's metadata. When the shared
    // ReferencesHelper.References are also bound by tests running in parallel, the derived
    // compilation can pick different cached symbols than the base compilation did. It then sees
    // the base project through retargeting symbols, whose attributes have no syntax reference, and
    // the IDE-shape precondition fails. Fresh references per test avoid that race.
    private static MetadataReference[] CreateIsolatedReferences()
    {
        return ReferencesHelper.References
            .Select(reference => (MetadataReference) MetadataReference.CreateFromFile(reference.FilePath!))
            .ToArray();
    }

    private static SyntaxTree Parse(string source)
    {
        return CSharpSyntaxTree.ParseText(source, ParseOptions);
    }
}
