using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Mocks.SourceGenerator.Discovery;
using TUnit.Tests.Shared;

namespace TUnit.Mocks.SourceGenerator.Tests;

/// <summary>
/// Locks in the cross-assembly member-surface reuse decision for #7974: a compilation whose
/// referenced assembly already declares the <c>_MockMemberExtensions</c> surface for the mocked
/// type reuses it (suppressing its own copy — the CS0121 fix) only when the referenced class's
/// surface fingerprint agrees with the model, and re-emits its own surface otherwise.
/// <para>
/// The referenced surface cannot be produced by running the generator over a producer
/// compilation here (the test-pinned Roslyn cannot parse the C# 14 <c>extension(...)</c> blocks
/// the surface uses), so each test runs the generator once against a lone consumer of the same
/// type, extracts the emitted <c>MemberSurfaceFingerprint</c> constant, and hand-writes a
/// classic-extension producer surface around it — exactly the shape a compiled referenced
/// assembly presents. The mocked type itself always comes from the producer reference, so the
/// consumer compiles against exactly one declaration.
/// </para>
/// </summary>
public class Issue7974SurfaceReuseTests : SnapshotTestBase
{
    /// <summary>The lone-consumer source used only to harvest the emitted fingerprint constant.</summary>
    private const string FingerprintHarvestSource = """
        using TUnit.Mocks;

        namespace ExternalLib;

        public interface Greeter
        {
            string Greet(string name);
        }

        public class TestUsage
        {
            public void Run() => Mock.Of<ExternalLib.Greeter>().Greet("x").Returns("y");
        }
        """;

    private const string ConsumerUsageSource = """
        using TUnit.Mocks;
        using TUnit.Mocks.Generated;

        public class TestUsage
        {
            public void Run() => Mock.Of<ExternalLib.Greeter>().Greet("x").Returns("y");
        }
        """;

    [Test]
    public async Task Referenced_Surface_With_Matching_Fingerprint_Is_Reused()
    {
        var reference = CreateProducerReference();

        var sources = RunGenerator(ConsumerUsageSource, [reference]);

        // The referenced surface's extension class must not be re-emitted locally (a second copy
        // in the same globally-imported namespace makes every setup ambiguous — CS0121).
        await Assert.That(FindMemberSurfaceClass(sources)).IsNull();
        AssertNoBindingOrAmbiguityErrors(ConsumerUsageSource, [reference]);
    }

    [Test]
    public async Task Referenced_Surface_With_Different_Fingerprint_Is_Not_Reused()
    {
        // A fingerprint this generator did not write (unknown format version) proves nothing
        // about which slots the referenced extensions address; emitting the local surface
        // preserves the pre-#7974 behavior instead of risking setups that silently retarget.
        var reference = CreateProducerReference(fingerprint => "mock-surface-v0;t=global::ExternalLib.Greeter;");

        var sources = RunGenerator(ConsumerUsageSource, [reference]);

        await Assert.That(FindMemberSurfaceClass(sources)).IsNotNull();
    }

    [Test]
    public async Task Referenced_Surface_Missing_A_Member_Is_Not_Reused()
    {
        // The referenced surface predates a member this compilation discovers (its fingerprint
        // has no entry for Greet at all): remap requires every id-bearing member to find its
        // counterpart on the referenced surface, so reuse is refused.
        var reference = CreateProducerReference(fingerprint =>
            Regex.Replace(fingerprint, @"M\d+:[^;]*;?", string.Empty));

        var sources = RunGenerator(ConsumerUsageSource, [reference]);

        await Assert.That(FindMemberSurfaceClass(sources)).IsNotNull();
    }

    [Test]
    public async Task Member_Ids_Are_Remapped_Onto_Referenced_Surface_Ids()
    {
        // The referenced assembly's discovery assigned different member ids (e.g. an internal
        // virtual member consumed id 0 there — a member this compilation never sees). Reuse must
        // rewrite this model's ids onto the referenced ones so the reused extensions address the
        // slots this implementation dispatches; the local surface stays suppressed.
        var reference = CreateProducerReference(fingerprint => Regex.Replace(
            fingerprint,
            @"(?<kind>[MPS])(?<id>\d+):",
            match => $"{match.Groups["kind"].Value}{int.Parse(match.Groups["id"].Value) + 3}:"));

        var sources = RunGenerator(ConsumerUsageSource, [reference]);

        var impl = sources.Single(source => source.Contains("class GreeterMockImpl"));
        await Assert.That(impl).Contains("(3, \"Greet\"");
        await Assert.That(impl).DoesNotContain("(0, \"Greet\"");
        await Assert.That(FindMemberSurfaceClass(sources)).IsNull();
        AssertNoBindingOrAmbiguityErrors(ConsumerUsageSource, [reference]);
    }

    /// <summary>The lone-consumer source used only to harvest the IStore fingerprint constant.</summary>
    private const string StoreFingerprintHarvestSource = """
        using TUnit.Mocks;

        namespace ExternalLib;

        public interface IStore
        {
            string Value { get; set; }
        }

        public class TestUsage
        {
            public void Run() => Mock.Of<ExternalLib.IStore>();
        }
        """;

    [Test]
    public async Task Union_Shared_Slot_Alias_Follows_The_Primary_Remapped_Ids()
    {
        // A set/init redeclaration across the combo's interfaces makes the secondary's slot an
        // explicit alias copying the primary property's natural ids. The primary's ids remap onto
        // the referenced surface's (its producer saw members this compilation does not), so the
        // alias must follow its partner's move: an alias left on the natural ids no longer
        // dispatches to the slot the primary's setups configure, and the pair surface omits the
        // shared property, so no setup could repair the emitted accessor.
        var reference = CreateStoreProducerReference(fingerprint => Regex.Replace(
            fingerprint,
            @"(?<kind>[MPS])(?<id>\d+):",
            match => $"{match.Groups["kind"].Value}{int.Parse(match.Groups["id"].Value) + 3}:"));

        var source = """
            using TUnit.Mocks;
            using TUnit.Mocks.Generated;

            public class TestUsage
            {
                public void Run() => Mock.Of<ExternalLib.IStore, IView>();
            }

            public interface IView
            {
                int Other { get; set; }

                int Another { get; set; }

                string Value { get; init; }
            }
            """;

        var sources = RunGenerator(source, [reference]);
        var joined = string.Join(Environment.NewLine, sources);

        // The primary's standalone surface was reused (not re-emitted), so the union really
        // remapped onto the referenced ids rather than keeping its own.
        await Assert.That(joined).DoesNotContain("class ExternalLib_IStore_MockMemberExtensions");

        var impl = sources.Single(source => source.Contains("MockImpl") && source.Contains("IView"));

        // The primary part of the union dispatches the referenced surface's ids.
        await Assert.That(impl).Contains("HandleCall(4, \"set_Value\"");
        // The alias no longer keeps the natural setter id — it followed the primary's move.
        await Assert.That(impl).DoesNotContain("HandleCall(1, \"set_Value\"");

        // Secondary deconfliction renumbers the secondary member (its setter collided with the
        // primary's remapped getter id) and records that move by value. The alias — riding the
        // PRIMARY's remapped getter id, which the primary kept — must stay there: following the
        // same-valued secondary move would strand its getter on a slot the primary's setups
        // never configure, so reading Value through IView would miss its configured return.
        await Assert.That(impl).Contains("HandleCallWithReturn<string>(3, \"get_Value\"");
        await Assert.That(impl).DoesNotContain("(7, \"get_Value\"");

        // The same for the setter: Another's natural getter id equals the primary's remapped
        // setter id, so its move must not take the alias's setter along.
        await Assert.That(impl).Contains("HandleCallWithReturn<int>(8, \"get_Another\"");
        await Assert.That(impl).DoesNotContain("(8, \"set_Value\"");
    }

    /// <summary>
    /// Compiles the IStore interface plus a hand-written referenced surface carrying the
    /// harvested fingerprint (optionally rewritten), the same shape a compiled referenced
    /// assembly presents.
    /// </summary>
    private MetadataReference CreateStoreProducerReference(Func<string, string>? transformFingerprint = null)
    {
        var fingerprint = ExtractEmittedStoreFingerprint();
        if (transformFingerprint is not null)
        {
            fingerprint = transformFingerprint(fingerprint);
        }

        var producer = $$"""
            namespace ExternalLib
            {
                public interface IStore
                {
                    string Value { get; set; }
                }
            }

            namespace TUnit.Mocks.Generated
            {
                public static class ExternalLib_IStore_MockMemberExtensions
                {
                    public const string MemberSurfaceFingerprint = {{SymbolDisplay.FormatLiteral(fingerprint, quote: true)}};

                    public static global::TUnit.Mocks.MockMethodCall<int> Touch(this global::TUnit.Mocks.Mock<global::ExternalLib.IStore> mock)
                    {
                        var matchers = new global::TUnit.Mocks.Arguments.IArgumentMatcher[] { };
                        return new global::TUnit.Mocks.MockMethodCall<int>(global::TUnit.Mocks.MockRegistry.GetEngine(mock), 0, "Touch", matchers);
                    }
                }
            }
            """;
        return CreateExternalAssemblyReference(producer);
    }

    /// <summary>
    /// Runs the generator against a lone consumer of the IStore interface and extracts the
    /// <c>MemberSurfaceFingerprint</c> constant it emits.
    /// </summary>
    private static string ExtractEmittedStoreFingerprint()
    {
        var surface = FindMemberSurfaceClass(RunGenerator(StoreFingerprintHarvestSource));
        if (surface is null)
        {
            throw new InvalidOperationException("The consumer-only run emitted no member surface class to extract a fingerprint from.");
        }

        return Regex.Match(surface, "MemberSurfaceFingerprint = \"(?<fingerprint>.*)\";").Groups["fingerprint"].Value;
    }

    [Test]
    public async Task Referenced_Surface_Extending_A_Different_Type_Is_Not_Reused()
    {
        // The referenced assembly declares ITS OWN ExternalLib.Greeter with the same fully
        // qualified name; its surface class therefore sanitizes to the same name but extends a
        // different type symbol. The source declaration wins the lookup at the Mock.Of call site,
        // so only the source type is mocked.
        var reference = CreateProducerReference();
        var aliasedReference = reference.WithAliases(["global", "Lib"]);

        var source = """
            extern alias Lib;

            using TUnit.Mocks;
            using TUnit.Mocks.Generated;

            namespace ExternalLib;

            public interface Greeter
            {
                string Greet(string name);
            }

            public class TestUsage
            {
                public void Run() => Mock.Of<ExternalLib.Greeter>().Greet("x").Returns("y");
            }
            """;

        var sources = RunGenerator(source, [aliasedReference]);

        await Assert.That(FindMemberSurfaceClass(sources)).IsNotNull();
    }

    [Test]
    public async Task Referenced_Surface_Reachable_Only_Through_An_Extern_Alias_Is_Not_Reused()
    {
        // Setups are found through the global TUnit.Mocks.Generated using, which does not reach an
        // assembly referenced only under an alias: reusing its surface would leave them unresolved.
        var reference = CreateProducerReference().WithAliases(["Lib"]);

        var sources = RunGenerator("""
            extern alias Lib;

            using TUnit.Mocks;

            public class TestUsage
            {
                public void Run() => Mock.Of<Lib::ExternalLib.Greeter>();
            }
            """, [reference]);

        await Assert.That(FindMemberSurfaceClass(sources)).IsNotNull();
    }

    [Test]
    public async Task Combo_Implementation_Reads_Ref_Struct_Setters_Through_Declared_Delegates()
    {
        // The combo's model never reaches the members builder, so naming a delegate after the combo
        // referenced a type nothing declares (CS0246). Two same-named interfaces also must not
        // declare one delegate twice (CS0101), and both of their delegates feed the shared slot.
        const string source = """
            using TUnit.Mocks;

            namespace First { public interface ICursor { void Read(out Consumer.Cell cell); } }
            namespace Second { public interface ICursor { void Read(out Consumer.Cell value); } }

            namespace Consumer
            {
                public ref struct Cell { public int Value; }

                public interface IPrimary { void Move(ref Cell cell); }

                public class TestUsage
                {
                    public void Run() => Mock.Of<IPrimary, First.ICursor, Second.ICursor>();
                }
            }
            """;

        var errors = GetGeneratedCompilationErrors(source)
            .Where(diagnostic => diagnostic.Id is "CS0246" or "CS0426" or "CS0234" or "CS0101" or "CS0128" or "CS0136")
            .Select(diagnostic => diagnostic.ToString())
            .ToList();
        await Assert.That(errors).IsEmpty();

        var impl = RunGenerator(source).Single(generated => generated.Contains("IPrimary_ICursor_ICursorMockImpl :"));
        await Assert.That(impl).Contains("is global::Consumer.IPrimary_Move_M0_Cell_RefSetter");
        await Assert.That(impl).Contains("is global::Consumer.IPrimary_First_ICursor_Read_M0_Cell_OutSetter");
        await Assert.That(impl).Contains("is global::Consumer.IPrimary_Second_ICursor_Read_M0_Value_OutSetter");
    }

    [Test]
    public async Task Pair_Surface_Is_Not_Suppressed_By_Additional_Interface_Standalone_Surface()
    {
        // The referenced assembly mocks ExternalLib.Remote standalone. A Mock.Of<ILocal, Remote>()
        // combo's pair surface targets Mock<ILocal> — not the referenced Mock<Remote> — so it must
        // be emitted locally even though a referenced standalone surface for Remote exists.
        var reference = CreateExternalAssemblyReference("""
            namespace ExternalLib
            {
                public interface Remote
                {
                    int Ping();
                }
            }

            namespace TUnit.Mocks.Generated
            {
                public static class ExternalLib_Remote_MockMemberExtensions
                {
                    public const string MemberSurfaceFingerprint =
                        "mock-surface-v1;t=global::ExternalLib.Remote;M0:Ping`0()|global::System.Int32;";

                    public static global::TUnit.Mocks.MockMethodCall<int> Ping(this global::TUnit.Mocks.Mock<global::ExternalLib.Remote> mock)
                        => new global::TUnit.Mocks.MockMethodCall<int>(global::TUnit.Mocks.MockRegistry.GetEngine(mock), 0, "Ping", new global::TUnit.Mocks.Arguments.IArgumentMatcher[] { });
                }
            }
            """);

        var source = """
            using TUnit.Mocks;
            using TUnit.Mocks.Generated;

            public class TestUsage
            {
                public void Run()
                {
                    var mock = Mock.Of<ILocalGreeter, ExternalLib.Remote>();
                    mock.Speak().Returns("x");
                    mock.Ping().Returns(42);
                }
            }

            public interface ILocalGreeter
            {
                string Speak();
            }
            """;

        var sources = RunGenerator(source, [reference]);
        var joined = string.Join(Environment.NewLine, sources);

        // The pair surface (primary + additional interface) is emitted locally even though the
        // referenced assembly declares a standalone surface for the additional interface.
        await Assert.That(joined).Contains("ILocalGreeter__ExternalLib_Remote_MockMemberExtensions");
        AssertNoBindingOrAmbiguityErrors(source, [reference]);
    }

    [Test]
    public async Task Net8_Referenced_Assemblies_Are_Treated_As_Lacking_Net9_Control_Polyfills()
    {
        // A referenced surface compiled against net8.0 lacks the net9+ control polyfills (their
        // source is #if NET9_0_OR_GREATER gated); under reuse they are re-emitted into their own
        // class, or mock.Reset()/mock.Invocations would not exist. The version is read from the
        // producer's TargetFramework attribute; assuming net9 when absent would duplicate every
        // polyfill (CS0121), so a missing attribute also counts as "has polyfills".
        await Assert.That(MockSurfaceReuse.TargetsNet9OrGreater(CompilationWithFramework(".NETCoreApp,Version=v8.0").Assembly)).IsFalse();
        await Assert.That(MockSurfaceReuse.TargetsNet9OrGreater(CompilationWithFramework(".NETCoreApp,Version=v9.0.1").Assembly)).IsTrue();
        await Assert.That(MockSurfaceReuse.TargetsNet9OrGreater(CompilationWithFramework(".NETFramework,Version=v4.8.1").Assembly)).IsFalse();
        await Assert.That(MockSurfaceReuse.TargetsNet9OrGreater(CompilationWithFramework(null).Assembly)).IsTrue();
        await Assert.That(MockSurfaceReuse.TargetsNet9OrGreater(null)).IsTrue();
    }

    private static CSharpCompilation CompilationWithFramework(string? frameworkName)
    {
        var attribute = frameworkName is null
            ? string.Empty
            : $"[assembly: System.Runtime.Versioning.TargetFramework(\"{frameworkName}\")]\n";
        var source = CSharpSyntaxTree.ParseText($$"""
            {{attribute}}
            public class Marker;
            """, GeneratorTestInput.ParseOptions);

        return CSharpCompilation.Create(
            "FrameworkProbe",
            [source],
            GetCachedReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    /// <summary>The lone-consumer source used only to harvest the ISpanProcessor fingerprint constant.</summary>
    private const string SpanProcessorFingerprintHarvestSource = """
        using TUnit.Mocks;

        namespace ExternalLib;

        public ref struct PayloadBuffer
        {
            public byte First;
        }

        public interface ISpanProcessor
        {
            void Process(PayloadBuffer data);
        }

        public class TestUsage
        {
            public void Run() => Mock.Of<ExternalLib.ISpanProcessor>();
        }
        """;

    [Test]
    public async Task Net8_Referenced_Surface_Is_Reused_And_Supplemented_With_Ref_Struct_Overloads()
    {
        // Setup overloads for ref-struct parameters are #if NET9_0_OR_GREATER gated, so a net8
        // producer's surface has none and configures no matcher for those arguments. Refusing
        // reuse would make every other setup it contains ambiguous (CS0121). Instead only the
        // missing overloads are emitted, and the implementation adopts the producer's matcher
        // layout. A net9+ producer needs neither. TUnit.Mocks.Tests runs both kinds of setup
        // against a real net8.0 producer.
        var fingerprint = ExtractEmittedSpanProcessorFingerprint();
        var consumer = """
            using TUnit.Mocks;
            using TUnit.Mocks.Generated;

            public class TestUsage
            {
                public void Run() => Mock.Of<ExternalLib.ISpanProcessor>().Process(new ExternalLib.PayloadBuffer { First = 1 });
            }
            """;

        var net8Reference = CreateSpanProcessorProducerReference(fingerprint, declareNet8Framework: true);
        var net8Sources = RunGenerator(consumer, [net8Reference]);
        await Assert.That(FindMemberSurfaceClass(net8Sources)).IsNull();
        var supplement = net8Sources.Single(source => source.Contains("internal static class ExternalLib_ISpanProcessor_MockMemberPolyfills"));
        await Assert.That(supplement).Contains("Process(this global::TUnit.Mocks.Mock<global::ExternalLib.ISpanProcessor> mock, global::TUnit.Mocks.Arguments.RefStructArg<global::ExternalLib.PayloadBuffer> data)");
        await Assert.That(supplement).DoesNotContain("data.Matcher");
        await Assert.That(net8Sources.Single(source => source.Contains("class ISpanProcessorMockImpl"))).DoesNotContain("new object?[] { null }");

        var net9Reference = CreateSpanProcessorProducerReference(fingerprint, declareNet8Framework: false);
        var reusedSources = RunGenerator(consumer, [net9Reference]);
        await Assert.That(FindMemberSurfaceClass(reusedSources)).IsNull();
        await Assert.That(reusedSources.Any(source => source.Contains("_MockMemberPolyfills"))).IsFalse();
        await Assert.That(reusedSources.Single(source => source.Contains("class ISpanProcessorMockImpl"))).Contains("new object?[] { null }");
    }

    /// <summary>
    /// Compiles the span processor plus a hand-written referenced surface carrying the harvested
    /// fingerprint, shaped as a net8 producer's member surface: the extension accepts only the
    /// value-shaped call, with no RefStructArg matcher overload.
    /// </summary>
    private MetadataReference CreateSpanProcessorProducerReference(string fingerprint, bool declareNet8Framework)
    {
        var attribute = declareNet8Framework
            ? "[assembly: System.Runtime.Versioning.TargetFramework(\".NETCoreApp,Version=v8.0\")]\n\n"
            : string.Empty;

        var producer = $$"""
            {{attribute}}namespace ExternalLib
            {
                public ref struct PayloadBuffer
                {
                    public byte First;
                }

                public interface ISpanProcessor
                {
                    void Process(PayloadBuffer data);
                }
            }

            namespace TUnit.Mocks.Generated
            {
                public static class ExternalLib_ISpanProcessor_MockMemberExtensions
                {
                    public const string MemberSurfaceFingerprint = {{SymbolDisplay.FormatLiteral(fingerprint, quote: true)}};

                    public static void Process(this global::TUnit.Mocks.Mock<global::ExternalLib.ISpanProcessor> mock, global::ExternalLib.PayloadBuffer data)
                    {
                        _ = data.First;
                    }
                }
            }
            """;
        return CreateExternalAssemblyReference(producer);
    }

    /// <summary>
    /// Runs the generator against a lone consumer of the span processor and extracts the
    /// <c>MemberSurfaceFingerprint</c> constant it emits.
    /// </summary>
    private static string ExtractEmittedSpanProcessorFingerprint()
    {
        var surface = FindMemberSurfaceClass(RunGenerator(SpanProcessorFingerprintHarvestSource));
        if (surface is null)
        {
            throw new InvalidOperationException("The consumer-only run emitted no member surface class to extract a fingerprint from.");
        }

        return Regex.Match(surface, "MemberSurfaceFingerprint = \"(?<fingerprint>.*)\";").Groups["fingerprint"].Value;
    }

    [Test]
    public async Task Fingerprint_Parse_Rejects_Unknown_Format_Version()
    {
        await Assert.That(MockSurfaceFingerprint.TryParse("mock-surface-v0;t=global::ExternalLib.Greeter;", out var parsed)).IsFalse();

        await Assert.That(MockSurfaceFingerprint.TryParse(
            "mock-surface-v1;t=global::ExternalLib.Greeter;M0:Greet`1(0:global::System.String)|global::System.String;E:Changed|global::System.EventHandler",
            out parsed)).IsTrue();
        await Assert.That(parsed.MockedTypeFqn).IsEqualTo("global::ExternalLib.Greeter");
        await Assert.That(parsed.TryGetMemberId('M', "Greet`1(0:global::System.String)|global::System.String", out var id)).IsTrue();
        await Assert.That(id).IsEqualTo(0);
        await Assert.That(parsed.TryGetMemberId('M', "Missing`0()|global::System.Void", out _)).IsFalse();
        await Assert.That(parsed.Events).IsEquivalentTo(["Changed|global::System.EventHandler"]);
    }

    [Test]
    public async Task Open_Generic_Receiver_Is_Reused_For_Closed_Constructions()
    {
        // The producer mocked the open generic, so its extension's receiver argument is the
        // extension method's own T — a symbol this compilation cannot share. Requiring symbol
        // identity would re-emit the surface and make every setup ambiguous (CS0121); matching
        // the generic definitions keeps reuse working for every closed construction.
        var reference = CreateExternalAssemblyReference("""
            namespace ExternalLib
            {
                public interface Store<T>
                {
                    int Load(T item);
                }
            }

            namespace TUnit.Mocks.Generated
            {
                public static class ExternalLib_Store_T__MockMemberExtensions
                {
                    public const string MemberSurfaceFingerprint =
                        "mock-surface-v1;t=global::ExternalLib.Store<T>;M0:Load`0(0:T)|int;";

                    public static global::TUnit.Mocks.MockMethodCall<int> Load<T>(this global::TUnit.Mocks.Mock<global::ExternalLib.Store<T>> mock, global::TUnit.Mocks.Arguments.Arg<T> item)
                    {
                        var matchers = new global::TUnit.Mocks.Arguments.IArgumentMatcher[] { item.Matcher };
                        return new global::TUnit.Mocks.MockMethodCall<int>(global::TUnit.Mocks.MockRegistry.GetEngine(mock), 0, "Load", matchers);
                    }
                }
            }
            """);

        var consumer = """
            using TUnit.Mocks;
            using TUnit.Mocks.Generated;

            public class TestUsage
            {
                public void Run<TItem>() => Mock.Of<ExternalLib.Store<TItem>>().Load(default!).Returns(1);
            }
            """;

        var sources = RunGenerator(consumer, [reference]);

        await Assert.That(FindMemberSurfaceClass(sources)).IsNull();

        // Without the definition-level receiver match the surface would be re-emitted and every
        // setup call ambiguous (CS0121). Every diagnostic in the consumer's own file counts, so an
        // unbound call fails too. The generated files are not held to compile here: an
        // open-generic mock's own implementation cannot bind the type parameter outside the
        // generic context — a generator limitation unrelated to the reuse decision under test.
        var consumerErrors = GetGeneratedCompilationErrors(consumer, [reference])
            .Where(diagnostic => diagnostic.Location.SourceTree?.ToString() == consumer)
            .Select(diagnostic => diagnostic.ToString())
            .ToList();
        await Assert.That(consumerErrors).IsEmpty();
    }

    [Test]
    public async Task Internal_Event_Parameter_Types_Keep_Raiser_Interface_Internal()
    {
        // A raiser interface exposing a raise parameter whose type is internal cannot be public
        // (CS0051). The contract stays internal; cross-assembly reuse is then refused for that
        // surface (RaiserInterfacesAccessible) and the consumer emits its own.
        var consumer = """
            using TUnit.Mocks;

            namespace ConsumerNs;

            internal class InternalPayload { }

            internal delegate void InternalHandler(ref InternalPayload payload);

            internal interface IInternalEvents
            {
                event InternalHandler Happened;
            }

            public class TestUsage
            {
                public void Run() => Mock.Of<IInternalEvents>();
            }
            """;

        var sources = RunGenerator(consumer);

        var raiserSource = sources.Single(source => source.Contains("void Raise(ref global::ConsumerNs.InternalPayload"));
        await Assert.That(raiserSource).Contains("internal interface");
        await Assert.That(raiserSource).DoesNotContain("public interface");
    }

    [Test]
    public async Task Internal_Constraint_Types_Keep_Raiser_Interface_Internal()
    {
        // The raiser interface copies the mocked type's constraint clauses verbatim; a public
        // interface whose constraint names an internal type fails with CS0703. The raise
        // parameters here are all public (the ref-struct payload keeps the typed raise), so the
        // constraint is the only thing forcing the contract internal — cross-assembly reuse is
        // then refused for that surface (RaiserInterfacesAccessible) and the consumer emits its
        // own (#7974 review).
        var consumer = """
            using TUnit.Mocks;

            namespace ConsumerNs;

            internal class InternalConstraint { }

            public ref struct PayloadBuffer
            {
                public byte First;
            }

            public delegate void PublicHandler(PayloadBuffer value);

            public interface IConstrainedEvents<T> where T : InternalConstraint
            {
                event PublicHandler Happened;
            }

            public class TestUsage
            {
                public void Run<TPayload>() where TPayload : InternalConstraint
                    => Mock.Of<IConstrainedEvents<TPayload>>();
            }
            """;

        var sources = RunGenerator(consumer);

        var raiserSource = sources.Single(source => source.Contains("void Raise(") && source.Contains("interface"));
        await Assert.That(raiserSource).Contains("internal interface");
        await Assert.That(raiserSource).DoesNotContain("public interface");
    }

    [Test]
    public async Task Fingerprint_Field_Steps_Aside_From_Colliding_Member_Name()
    {
        // A mocked method named MemberSurfaceFingerprint generates an extension of that name in
        // the same class as the const — CS0102 unless the const takes the next candidate name.
        // The reader tries every candidate, so reuse survives the renamed field.
        var harvestSource = """
            using TUnit.Mocks;

            namespace ExternalLib;

            public interface IService
            {
                int MemberSurfaceFingerprint();
            }

            public class TestUsage
            {
                public void Run() => Mock.Of<IService>().MemberSurfaceFingerprint().Returns(1);
            }
            """;

        var surface = FindMemberSurfaceClass(RunGenerator(harvestSource))
            ?? throw new InvalidOperationException("The consumer run emitted no member surface class.");

        // Candidate 1 is taken by the mocked method's extension, so the const moved to candidate 2.
        await Assert.That(surface).Contains("public const string MemberSurfaceFingerprint2 =");
        await Assert.That(surface).Contains("MemberSurfaceFingerprint(this");

        var fingerprint = Regex.Match(surface, @"MemberSurfaceFingerprint2 = ""(?<fingerprint>.*)"";").Groups["fingerprint"].Value;
        var reference = CreateExternalAssemblyReference($$"""
            namespace ExternalLib
            {
                public interface IService
                {
                    int MemberSurfaceFingerprint();
                }
            }

            namespace TUnit.Mocks.Generated
            {
                public static class ExternalLib_IService_MockMemberExtensions
                {
                    public const string MemberSurfaceFingerprint2 = {{SymbolDisplay.FormatLiteral(fingerprint, quote: true)}};

                    public static global::TUnit.Mocks.MockMethodCall<int> MemberSurfaceFingerprint(this global::TUnit.Mocks.Mock<global::ExternalLib.IService> mock)
                    {
                        var matchers = new global::TUnit.Mocks.Arguments.IArgumentMatcher[] { };
                        return new global::TUnit.Mocks.MockMethodCall<int>(global::TUnit.Mocks.MockRegistry.GetEngine(mock), 0, "MemberSurfaceFingerprint", matchers);
                    }
                }
            }
            """);

        // The type now comes only from the producer reference, mirroring a real consumer.
        var consumer = """
            using TUnit.Mocks;
            using TUnit.Mocks.Generated;

            public class TestUsage
            {
                public void Run() => Mock.Of<ExternalLib.IService>().MemberSurfaceFingerprint().Returns(1);
            }
            """;

        var reusedSources = RunGenerator(consumer, [reference]);

        await Assert.That(FindMemberSurfaceClass(reusedSources)).IsNull();
        AssertNoBindingOrAmbiguityErrors(consumer, [reference]);
    }

    /// <summary>
    /// Compiles the greeter plus a hand-written referenced surface: the class the generator
    /// would emit (same name, same namespace, fingerprint constant, classic extension methods
    /// with a <c>Mock&lt;T&gt;</c> receiver). <paramref name="transformFingerprint"/> rewrites
    /// the extracted constant to model divergent producers.
    /// </summary>
    private MetadataReference CreateProducerReference(Func<string, string>? transformFingerprint = null)
    {
        var fingerprint = ExtractEmittedFingerprint();
        if (transformFingerprint is not null)
        {
            fingerprint = transformFingerprint(fingerprint);
        }

        var producer = $$"""
            namespace ExternalLib
            {
                public interface Greeter
                {
                    string Greet(string name);
                }
            }

            namespace TUnit.Mocks.Generated
            {
                public static class ExternalLib_Greeter_MockMemberExtensions
                {
                    public const string MemberSurfaceFingerprint = {{SymbolDisplay.FormatLiteral(fingerprint, quote: true)}};

                    public static global::TUnit.Mocks.MockMethodCall<string> Greet(this global::TUnit.Mocks.Mock<global::ExternalLib.Greeter> mock, global::TUnit.Mocks.Arguments.Arg<string> name)
                    {
                        var matchers = new global::TUnit.Mocks.Arguments.IArgumentMatcher[] { name.Matcher };
                        return new global::TUnit.Mocks.MockMethodCall<string>(global::TUnit.Mocks.MockRegistry.GetEngine(mock), 0, "Greet", matchers);
                    }
                }
            }
            """;
        return CreateExternalAssemblyReference(producer);
    }

    /// <summary>
    /// Runs the generator against a lone consumer of the greeter and extracts the
    /// <c>MemberSurfaceFingerprint</c> constant it emits — the exact value a real producer
    /// compilation of the same type would carry.
    /// </summary>
    private static string ExtractEmittedFingerprint()
    {
        var surface = FindMemberSurfaceClass(RunGenerator(FingerprintHarvestSource));
        if (surface is null)
        {
            throw new InvalidOperationException("The consumer-only run emitted no member surface class to extract a fingerprint from.");
        }

        return Regex.Match(surface, "MemberSurfaceFingerprint = \"(?<fingerprint>.*)\";").Groups["fingerprint"].Value;
    }

    /// <summary>The generated <c>_MockMemberExtensions</c> class text, if this compilation emits one.</summary>
    private static string? FindMemberSurfaceClass(string[] sources)
        => Array.Find(sources, source => source.Contains("_MockMemberExtensions"));

    /// <summary>
    /// Compiles the consumer source against the generated output and fails on the diagnostics
    /// reuse decisions actually hinge on: ambiguous setups (CS0121), unresolvable ones (CS1061),
    /// missing types (CS0246), duplicate members (CS0111). The generated static-extension bridge
    /// uses C# 14 <c>extension(...)</c> members the test-pinned Roslyn cannot parse — those parse
    /// errors are an infrastructure limitation, not generator output, and are ignored (the same
    /// trade-off <see cref="Issue6634Tests"/> makes).
    /// </summary>
    private static void AssertNoBindingOrAmbiguityErrors(string source, MetadataReference[] references)
    {
        var relevantErrors = GetGeneratedCompilationErrors(source, references)
            .Where(diagnostic => diagnostic.Id is "CS0121" or "CS1061" or "CS0246" or "CS0111" or "CS0535")
            .Select(diagnostic => diagnostic.ToString())
            .ToList();

        if (relevantErrors.Count > 0)
        {
            throw new InvalidOperationException(
                $"Generated compilation has binding/ambiguity errors:{Environment.NewLine}{string.Join(Environment.NewLine, relevantErrors)}");
        }
    }
}
