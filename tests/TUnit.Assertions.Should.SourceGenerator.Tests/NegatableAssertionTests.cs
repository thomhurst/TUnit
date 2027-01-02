using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions.Core;
using TUnit.Assertions.SourceGenerator.Generators;
using TUnit.Tests.Shared;

namespace TUnit.Assertions.Should.SourceGenerator.Tests;

/// <summary>
/// Runs both generators the way a consumer meets them: <see cref="AssertionExtensionGenerator"/>
/// writes the <c>[AssertionExtension(NegatedMethodName = "...")]</c> pair into a library, and
/// <see cref="ShouldExtensionGenerator"/> sees that library as metadata only. The Should methods
/// must pass the sense their source methods pass, which no longer appears on any signature.
/// </summary>
public class NegatableAssertionTests
{
    [Test]
    [Arguments("bool negated = false")]
    [Arguments("bool negated")]
    public async Task Both_methods_pass_their_sense(string negationParameter)
    {
        var library = BuildLibrary(Mentions($$"""
            public MentionsAssertion(AssertionContext<string> context, string expected, {{negationParameter}}) : base(context)
            {
                _expected = expected;
                _negated = negated;
            }
            """));

        var (output, consumer) = await BuildConsumer(library, """
            public static async Task Positive(string value) => await value.Should().Mention("b");
            public static async Task Negative(string value) => await value.Should().NotMention("b");
            """);

        await Assert.That(output).Contains("new global::Lib.MentionsAssertion(innerContext, expected, negated: false)");
        await Assert.That(output).Contains("new global::Lib.MentionsAssertion(innerContext, expected, negated: true)");
        await Assert.That(output).DoesNotContain("bool negated");

        await Invoke(library, consumer, "Positive", "abc");
        await Invoke(library, consumer, "Negative", "xyz");
        await Assert.That(() => Invoke(library, consumer, "Positive", "xyz")).ThrowsException();
        await Assert.That(() => Invoke(library, consumer, "Negative", "abc")).ThrowsException();
    }

    [Test]
    public async Task Pair_matches_snapshot()
    {
        var library = BuildLibrary(Mentions("""
            public MentionsAssertion(AssertionContext<string> context, string expected, bool negated = false) : base(context)
            {
                _expected = expected;
                _negated = negated;
            }
            """));

        var (output, _) = await BuildConsumer(library, "");

        await Verify(output)
            .UseFileName($"{nameof(NegatableAssertionTests)}.{nameof(Pair_matches_snapshot)}")
            .UniqueForTargetFrameworkAndVersion();
    }

    /// <summary>
    /// The generated methods expose every other constructor parameter, including the booleans and
    /// strings the Should generator never fills in itself, so no pair is lost to them. The shorter
    /// constructor comes first on purpose: by types alone it matches the longer one's method and would
    /// take the caller's <c>ignoreCase</c> for the sense.
    /// </summary>
    [Test]
    public async Task Other_boolean_and_string_parameters_are_forwarded_and_never_taken_for_the_sense()
    {
        var library = BuildLibrary(Mentions("""
            public MentionsAssertion(AssertionContext<string> context, string expected, bool negated) : base(context)
            {
                _expected = expected;
                _negated = negated;
            }

            public MentionsAssertion(AssertionContext<string> context, string expected, bool ignoreCase, bool negated) : this(context, expected, negated)
            {
                _comparison = ignoreCase ? System.StringComparison.OrdinalIgnoreCase : System.StringComparison.Ordinal;
            }

            public MentionsAssertion(AssertionContext<string> context, string expected, int start, bool ignoreCase = false, string? culture = null, bool negated = false)
                : this(context, expected, ignoreCase, negated)
            {
            }
            """));

        var (output, consumer) = await BuildConsumer(library, """
            public static async Task Positive(string value) => await value.Should().Mention("b", true);
            public static async Task Negative(string value) => await value.Should().NotMention("b", true);
            public static async Task Short(string value) => await value.Should().NotMention("b");
            public static async Task Long(string value) => await value.Should().NotMention("b", 0, true, "nl");
            """);

        await Assert.That(output).Contains("(innerContext, expected, ignoreCase, negated: false)");
        await Assert.That(output).Contains("(innerContext, expected, ignoreCase, negated: true)");
        await Assert.That(output).Contains("(innerContext, expected, start, ignoreCase, culture, negated: false)");
        await Assert.That(output).Contains("(innerContext, expected, start, ignoreCase, culture, negated: true)");

        await Invoke(library, consumer, "Positive", "ABC");
        await Invoke(library, consumer, "Short", "ABC");
        await Assert.That(() => Invoke(library, consumer, "Negative", "ABC")).ThrowsException();
        await Assert.That(() => Invoke(library, consumer, "Long", "ABC")).ThrowsException();
    }

    [Test]
    public async Task ShouldName_renames_only_the_positive_method()
    {
        var library = BuildLibrary(Mentions("""
            public MentionsAssertion(AssertionContext<string> context, string expected, bool negated) : base(context)
            {
                _expected = expected;
                _negated = negated;
            }
            """, "[TUnit.Assertions.Should.Attributes.ShouldName(\"Name\")]"));

        // Compiling is part of the check: both methods under one name would be CS0111.
        var (output, _) = await BuildConsumer(library, """
            public static async Task Positive(string value) => await value.Should().Name("b");
            public static async Task Negative(string value) => await value.Should().NotMention("b");
            """);

        await Assert.That(output).DoesNotContain(" Mention(");
    }

    /// <summary>
    /// A library built before the generated methods supplied the sense has it on their signatures. The
    /// Should methods keep mirroring that surface, so call sites against such a package still compile.
    /// </summary>
    [Test]
    public async Task Negated_parameter_exposed_by_an_older_library_is_forwarded()
    {
        var library = Compile("Lib", Mentions("""
            public MentionsAssertion(AssertionContext<string> context, string expected, bool negated = false) : base(context)
            {
                _expected = expected;
                _negated = negated;
            }
            """) + """

            public static class MentionsAssertionExtensions
            {
                public static MentionsAssertion Mentions(this IAssertionSource<string> source, string expected, bool negated = false)
                    => new(source.Context, expected, negated);

                public static MentionsAssertion DoesNotMention(this IAssertionSource<string> source, string expected, bool negated = false)
                    => new(source.Context, expected, negated);
            }
            """, [], generator: null).Image;

        var (output, _) = await BuildConsumer(library, """
            public static async Task Negative(string value) => await value.Should().NotMention("b", negated: true);
            """);

        await Assert.That(output).Contains("new global::Lib.MentionsAssertion(innerContext, expected, negated);");
        await Assert.That(output).DoesNotContain("negated: ");
    }

    /// <summary>
    /// The longer constructor is declared first and matches the shorter method by types, with its own
    /// <c>negated</c> left over. Choosing it would hand the caller's <c>negated</c> to <c>ignoreCase</c>.
    /// </summary>
    [Test]
    public async Task Negated_parameter_exposed_by_an_older_library_is_never_taken_for_another_boolean()
    {
        var library = Compile("Lib", Mentions("""
            public MentionsAssertion(AssertionContext<string> context, string expected, bool ignoreCase, bool negated) : base(context)
            {
                _expected = expected;
                _comparison = ignoreCase ? System.StringComparison.OrdinalIgnoreCase : System.StringComparison.Ordinal;
                _negated = negated;
            }

            public MentionsAssertion(AssertionContext<string> context, string expected, bool negated = false) : this(context, expected, false, negated)
            {
            }
            """) + """

            public static class MentionsAssertionExtensions
            {
                public static MentionsAssertion Mentions(this IAssertionSource<string> source, string expected, bool ignoreCase, bool negated)
                    => new(source.Context, expected, ignoreCase, negated);

                public static MentionsAssertion DoesNotMention(this IAssertionSource<string> source, string expected, bool ignoreCase, bool negated)
                    => new(source.Context, expected, ignoreCase, negated);

                public static MentionsAssertion Mentions(this IAssertionSource<string> source, string expected, bool negated = false)
                    => new(source.Context, expected, negated);

                public static MentionsAssertion DoesNotMention(this IAssertionSource<string> source, string expected, bool negated = false)
                    => new(source.Context, expected, negated);
            }
            """, [], generator: null).Image;

        var (output, consumer) = await BuildConsumer(library, """
            public static async Task Negative(string value) => await value.Should().NotMention("b", negated: true);
            public static async Task IgnoringCase(string value) => await value.Should().Mention("b", ignoreCase: true, negated: false);
            """);

        await Assert.That(output).Contains("new global::Lib.MentionsAssertion(innerContext, expected, negated);");
        await Assert.That(output).Contains("new global::Lib.MentionsAssertion(innerContext, expected, ignoreCase, negated);");
        await Assert.That(output).DoesNotContain("negated: ");

        await Invoke(library, consumer, "Negative", "xyz");
        await Invoke(library, consumer, "IgnoringCase", "ABC");
        await Assert.That(() => Invoke(library, consumer, "Negative", "abc")).ThrowsException();
    }

    /// <summary>
    /// A hand-written method may leave out optional constructor parameters. When another constructor can be
    /// called with the same arguments, the emitted call would be CS0121, so the pair gets no counterpart.
    /// Compiling is part of the check. The rival may be one the generator would never choose itself: it
    /// fills in no booleans, and an <c>internal</c> constructor is still visible to code generated next to it.
    /// </summary>
    [Test]
    [Arguments("public", "System.Collections.IEqualityComparer? comparer = null")]
    [Arguments("public", "bool ignoreCase = false")]
    [Arguments("internal", "System.Collections.IEqualityComparer? comparer = null")]
    public async Task Pair_that_leaves_the_constructor_ambiguous_is_skipped(string accessibility, string rivalParameter)
    {
        var output = GenerateForHandWrittenPair($$"""
            {{ComparisonConstructor}}

            {{accessibility}} MentionsAssertion(AssertionContext<string> context, string expected, {{rivalParameter}}, bool negated = false) : base(context)
            {
                _expected = expected;
                _negated = negated;
            }
            """);

        await Assert.That(output).DoesNotContain("(innerContext, expected, negated:");

        // The overloads that name the comparison leave no doubt and keep their counterparts.
        await Assert.That(output).Contains("(innerContext, expected, comparison, negated: false)");
        await Assert.That(output).Contains("(innerContext, expected, comparison, negated: true)");
    }

    /// <summary>
    /// One candidate, or one that needs no default besides the others that do, is what C# picks too.
    /// </summary>
    [Test]
    [Arguments("")]
    [Arguments("""
        public MentionsAssertion(AssertionContext<string> context, string expected, bool negated) : this(context, expected, System.StringComparison.Ordinal, negated)
        {
        }
        """)]
    [Arguments("""
        public MentionsAssertion(AssertionContext<string> context, string expected, int start, bool negated = false) : this(context, expected, System.StringComparison.Ordinal, negated)
        {
        }
        """)]
    public async Task Pair_that_omits_an_optional_parameter_unambiguously_is_generated(string otherConstructor)
    {
        var output = GenerateForHandWrittenPair($"{ComparisonConstructor}\n{otherConstructor}");

        await Assert.That(output).Contains("(innerContext, expected, negated: false)");
        await Assert.That(output).Contains("(innerContext, expected, negated: true)");
    }

    /// <summary>
    /// The generated call passes its arguments by value. A constructor that takes one of them by <c>ref</c>
    /// or <c>out</c> cannot be called that way, and one that takes it <c>in</c> or <c>ref readonly</c> loses
    /// to a by-value parameter, so neither leaves the call ambiguous. Each rival is tried before and after
    /// the constructor the pair uses, and compiling the generated code is part of the check.
    /// </summary>
    [Test]
    [Arguments("ref AssertionContext<string> context, string expected", "", true)]
    [Arguments("ref AssertionContext<string> context, string expected", "", false)]
    [Arguments("AssertionContext<string> context, out string expected", "expected = string.Empty;", true)]
    [Arguments("AssertionContext<string> context, out string expected", "expected = string.Empty;", false)]
    [Arguments("in AssertionContext<string> context, string expected", "", true)]
    [Arguments("AssertionContext<string> context, ref readonly string expected", "", false)]
    public async Task Pair_whose_rival_takes_an_argument_by_reference_is_generated(string rivalParameters, string assignment, bool rivalFirst)
    {
        var rival = $$"""
            public MentionsAssertion({{rivalParameters}}, System.Collections.IEqualityComparer? comparer = null, bool negated = false) : base(context)
            {
                {{assignment}}
                _expected = expected;
                _negated = negated;
            }
            """;

        var output = GenerateForHandWrittenPair(rivalFirst ? $"{rival}\n{ComparisonConstructor}" : $"{ComparisonConstructor}\n{rival}");

        await Assert.That(output).Contains("(innerContext, expected, negated: false)");
        await Assert.That(output).Contains("(innerContext, expected, negated: true)");
    }

    /// <summary>
    /// When the only constructor that fits a method takes an argument by <c>ref</c>, the generated call
    /// cannot reach it, so the method gets no counterpart rather than one that does not compile.
    /// </summary>
    [Test]
    public async Task Pair_whose_only_fitting_constructor_takes_an_argument_by_reference_is_skipped()
    {
        var output = GenerateForHandWrittenPair("""
            public MentionsAssertion(ref AssertionContext<string> context, string expected, bool negated) : base(context)
            {
                _expected = expected;
                _negated = negated;
            }

            public MentionsAssertion(AssertionContext<string> context, string expected, System.StringComparison comparison, bool negated) : base(context)
            {
                _expected = expected;
                _comparison = comparison;
                _negated = negated;
            }
            """);

        await Assert.That(output).DoesNotContain("(innerContext, expected, negated:");
        await Assert.That(output).Contains("(innerContext, expected, comparison, negated: true)");
    }

    /// <summary>
    /// An <c>internal</c> rival takes part in overload resolution only for a consumer that sees the
    /// library's internals. Both consumers share one reference, and with it the generator's per-reference
    /// cache, so the order they are generated in must not decide what either of them gets.
    /// </summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Internal_rival_counts_only_for_a_consumer_that_sees_it(bool friendFirst)
    {
        var library = MetadataReference.CreateFromImage(Compile("Lib",
            HandWrittenPair($$"""
                {{ComparisonConstructor}}

                internal MentionsAssertion(AssertionContext<string> context, string expected, System.Collections.IEqualityComparer? comparer = null, bool negated = false) : base(context)
                {
                    _expected = expected;
                    _negated = negated;
                }
                """).Replace("namespace Lib;", "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Friend\")]\nnamespace Lib;"),
            [], generator: null).Image);

        // Compiling each consumer is part of the check: the friend would get CS0121 from the call.
        string friendOutput, strangerOutput;
        if (friendFirst)
        {
            friendOutput = GenerateConsumer("Friend", library, "");
            strangerOutput = GenerateConsumer("Stranger", library, NotMentionCall);
        }
        else
        {
            strangerOutput = GenerateConsumer("Stranger", library, NotMentionCall);
            friendOutput = GenerateConsumer("Friend", library, "");
        }

        await Assert.That(friendOutput).DoesNotContain("(innerContext, expected, negated:");
        await Assert.That(strangerOutput).Contains("(innerContext, expected, negated: false)");
        await Assert.That(strangerOutput).Contains("(innerContext, expected, negated: true)");
    }

    private const string NotMentionCall = """
        public static async Task Negative(string value) => await value.Should().NotMention("b");
        """;

    private static string GenerateConsumer(string assemblyName, MetadataReference library, string methods)
        => Compile(assemblyName, $$"""
            using System.Threading.Tasks;
            using TUnit.Assertions.Should;
            using TUnit.Assertions.Should.Extensions;

            public static class Calls
            {
                {{methods}}
            }
            """, [library], new ShouldExtensionGenerator()).Generated.Single(x => x.Contains("ShouldMentionsAssertionExtensions"));

    private const string ComparisonConstructor = """
        public MentionsAssertion(AssertionContext<string> context, string expected, System.StringComparison comparison = System.StringComparison.Ordinal, bool negated = false) : base(context)
        {
            _expected = expected;
            _comparison = comparison;
            _negated = negated;
        }
        """;

    private static string GenerateForHandWrittenPair(string constructors)
        => Compile("Lib", HandWrittenPair(constructors), [], new ShouldExtensionGenerator())
            .Generated.Single(x => x.Contains("ShouldMentionsAssertionExtensions"));

    private static string HandWrittenPair(string constructors)
        => Mentions(constructors) + """

            public static class MentionsAssertionExtensions
            {
                public static MentionsAssertion Mentions(this IAssertionSource<string> source, string expected)
                    => new(source.Context, expected, System.StringComparison.Ordinal, negated: false);

                public static MentionsAssertion DoesNotMention(this IAssertionSource<string> source, string expected)
                    => new(source.Context, expected, System.StringComparison.Ordinal, negated: true);

                public static MentionsAssertion Mentions(this IAssertionSource<string> source, string expected, System.StringComparison comparison)
                    => new(source.Context, expected, comparison, negated: false);

                public static MentionsAssertion DoesNotMention(this IAssertionSource<string> source, string expected, System.StringComparison comparison)
                    => new(source.Context, expected, comparison, negated: true);
            }
            """;

    private static string Mentions(string constructors, string attributes = "") => $$"""
        using System.Threading.Tasks;
        using TUnit.Assertions.Attributes;
        using TUnit.Assertions.Core;

        namespace Lib;

        [AssertionExtension("Mentions", NegatedMethodName = "DoesNotMention")]
        {{attributes}}
        public class MentionsAssertion : Assertion<string>
        {
            private readonly string _expected;
            private readonly bool _negated;
            private readonly System.StringComparison _comparison = System.StringComparison.Ordinal;

            {{constructors}}

            protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<string> metadata)
                => Task.FromResult(metadata.Value!.IndexOf(_expected, _comparison) >= 0 != _negated
                    ? AssertionResult.Passed
                    : AssertionResult.Failed("it did not"));

            protected override string GetExpectation() => _negated ? "to not mention" : "to mention";
        }
        """;

    private static byte[] BuildLibrary(string source)
        => Compile("Lib", source, [], new AssertionExtensionGenerator()).Image;

    private static async Task<(string Output, byte[] Image)> BuildConsumer(byte[] library, string methods)
    {
        var (image, generated) = Compile("Consumer", $$"""
            using System.Threading.Tasks;
            using TUnit.Assertions.Should;
            using TUnit.Assertions.Should.Extensions;

            public static class Calls
            {
                {{methods}}
            }
            """, [MetadataReference.CreateFromImage(library)], new ShouldExtensionGenerator());

        var output = generated.Single(x => x.Contains("ShouldMentionsAssertionExtensions"));
        await Assert.That(output).IsNotEmpty();
        return (output, image);
    }

    private static (byte[] Image, string[] Generated) Compile(
        string assemblyName, string source, MetadataReference[] references, IIncrementalGenerator? generator)
    {
        Compilation compilation = CSharpCompilation.Create(
            assemblyName,
            [GeneratorTestInput.Parse(source)],
            [.. References, .. references],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        if (generator is not null)
        {
            CSharpGeneratorDriver
                .Create([generator.AsSourceGenerator()], parseOptions: GeneratorTestInput.ParseOptions)
                .RunGeneratorsAndUpdateCompilation(compilation, out compilation, out var diagnostics);
            if (!diagnostics.IsEmpty)
            {
                throw new InvalidOperationException(string.Join(Environment.NewLine, diagnostics));
            }
        }

        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        if (!result.Success)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)));
        }

        return (stream.ToArray(), compilation.SyntaxTrees.Skip(1).Select(t => t.ToString()).ToArray());
    }

    private static async Task Invoke(byte[] library, byte[] consumer, string method, string value)
    {
        // Everything but the two images resolves from the test host, which references the same assemblies.
        var context = new AssemblyLoadContext(name: null, isCollectible: true);
        context.LoadFromStream(new MemoryStream(library));
        var calls = context.LoadFromStream(new MemoryStream(consumer)).GetType("Calls")!;
        await (Task)calls.GetMethod(method, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [value])!;
    }

    private static readonly List<PortableExecutableReference> References =
        TestHostReferences.CreateReferences(
            typeof(Assertion<>).Assembly,
            typeof(TUnit.Assertions.Should.Core.IShouldSource).Assembly);
}
