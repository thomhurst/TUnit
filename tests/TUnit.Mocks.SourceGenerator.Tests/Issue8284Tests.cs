using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace TUnit.Mocks.SourceGenerator.Tests;

/// <summary>
/// Interfaces that declare members with the same name each have a slot to implement (#8284). All slots of
/// one mocked member have to share its id, including when the setups come from a referenced assembly.
/// CollidingInterfaceSlotTests in TUnit.Mocks.Tests runs the generated mocks.
/// </summary>
public class Issue8284Tests : SnapshotTestBase
{
    [Test]
    [Arguments("T Echo<T>(T value);", "U Echo<U>(U value);", "")]
    [Arguments("string Get();", "int Get();", "int Get();")]
    [Arguments("string Get();", "int Get();", "")]
    [Arguments("string Tag { get; }", "int Tag { get; }", "")]
    [Arguments("string this[int i] { get; }", "int this[int i] { get; }", "")]
    [Arguments("string Tag { get; init; }", "string Tag { get; set; }", "")]
    [Arguments("static abstract string Get();", "static abstract string Get();", "")]
    [Arguments("void Fill(out Buffer buffer);", "int Fill(out Buffer buffer);", "int Fill(out Buffer buffer);")]
    [Arguments("void Fill(out Buffer first);", "int Fill(out Buffer second);", "int Fill(out Buffer third);")]
    public void Colliding_Slots_Compile(string first, string second, string third)
        => Issue8217Tests.AssertMockCodeCompiles($$"""
            [assembly: TUnit.Mocks.GenerateMock(typeof(IAll))]
            public ref struct Buffer { public int Length; }
            public interface IFirst { {{first}} }
            public interface ISecond { {{second}} }
            public interface IThird { {{third}} }
            public interface IAll : IFirst, ISecond, IThird;
            """);

    [Test]
    public void Mocks_Sharing_A_Pair_Of_Interfaces_Compile()
        => Issue8217Tests.AssertMockCodeCompiles("""
            public interface IRoot { int Id(); }
            public interface ILists { System.Collections.Generic.List<int> All(); }
            public interface ISequences { System.Collections.IEnumerable All(); int Count(); }
            class Usage
            {
                void Mocks()
                {
                    _ = TUnit.Mocks.Mock.Of<IRoot, ISequences>();
                    _ = TUnit.Mocks.Mock.Of<IRoot, ILists, ISequences>();
                }
            }
            """);

    [Test]
    public async Task Getter_Of_A_Slot_Beside_An_Init_Only_One_Has_A_Setup()
    {
        var sources = RunGenerator("""
            [assembly: TUnit.Mocks.GenerateMock(typeof(IAll))]
            public interface IInit { string Tag { init; } }
            public interface ISettable { string Tag { get; set; } }
            public interface IAll : IInit, ISettable;
            """);

        // The last two arguments say whether the setup has a getter and a setter.
        await Assert.That(Surface(sources, "IAll")).Contains("\"Tag\", true, true)");
    }

    [Test]
    public async Task Slots_Of_One_Member_Keep_Sharing_Its_Id_When_The_Primary_Surface_Is_Reused()
    {
        const string library = "public interface IText { string Get(); string Name(); }";
        var reference = CreateProducer(library, "IText", "ExternalLib.IText", static id => id + 3);

        var impl = RunGenerator("""
            public interface INumber { int Get(); int Get(int id); }
            public interface INumberAgain { int Get(); }
            class Usage { void M() => TUnit.Mocks.Mock.Of<ExternalLib.IText, INumber, INumberAgain>(); }
            """, [reference]).Single(source => source.Contains("MockImpl :") && source.Contains("INumberAgain.Get"));

        var ids = Regex.Matches(impl, """int global::(?<slot>INumber\w*)\.Get\(\)\s*\{[^}]*?HandleCallWithReturn<int>\((?<id>\d+)""")
            .Select(match => match.Groups["id"].Value).ToList();
        await Assert.That(ids.Count).IsEqualTo(2).Because(impl);
        await Assert.That(ids[0]).IsEqualTo(ids[1]);
        await Assert.That(impl).Contains("HandleCallWithReturn<string>(3, \"Get\"");
        await Assert.That(impl).Contains("HandleCallWithReturn<string>(4, \"Name\"");

        // The other members keep out of the ids of the referenced setups and of each other.
        var overload = Regex.Match(impl, """Get\(int id\)\s*\{[^}]*?HandleCallWithReturn<int, int>\((?<id>\d+)""").Groups["id"].Value;
        await Assert.That(overload).IsNotEmpty().Because(impl);
        await Assert.That(new[] { "3", "4", ids[0], overload }.Distinct().Count()).IsEqualTo(4).Because(impl);
    }

    [Test]
    public async Task Slots_With_Different_Constraints_Stay_Separate_When_The_Primary_Surface_Is_Reused()
    {
        const string library = """
            public interface IReference { string Name<T>() where T : class; }
            public interface IValue { string Name<T>() where T : struct; }
            public interface IBoth : IReference, IValue;
            """;
        var reference = CreateProducer(library, "IBoth", "ExternalLib.IBoth", static id => id + 3);

        var impl = RunGenerator("""
            public interface IOther { int Count(); }
            class Usage { void M() => TUnit.Mocks.Mock.Of<ExternalLib.IBoth, IOther>(); }
            """, [reference]).Single(source => source.Contains("MockImpl :") && source.Contains("IOther"));

        var ids = Regex.Matches(impl, """\((?<id>\d+), "Name",""").Select(match => match.Groups["id"].Value).Distinct().ToList();
        await Assert.That(ids.Count).IsEqualTo(2).Because(impl);
    }

    [Test]
    public async Task Overloads_Added_To_A_Reused_Pre_Net9_Surface_Keep_The_Type_Parameter_Attributes()
    {
        const string library = """
            public interface IConverter<[System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicMethods)] T>
            {
                TResult Map<TResult>(T value, System.ReadOnlySpan<char> format);
            }
            """;
        var sources = RunGenerator("class Usage { void M() => TUnit.Mocks.Mock.Of<ExternalLib.IConverter<string>>(); }",
            [CreateProducer(library, "IConverter<string>", "ExternalLib.IConverter<T>", static id => id, isNet8: true)]);

        var polyfills = sources.Single(source => source.Contains("_MockMemberPolyfills"));
        await Assert.That(polyfills).Contains("RefStructArg<");
        await Assert.That(polyfills).Contains("extension<[global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(");
        await Assert.That(polyfills).DoesNotContain("extension<T>(");
    }

    /// <summary>
    /// An assembly that declares <paramref name="library"/> and the setup class the generator emits for
    /// <paramref name="mockedType"/>, reduced to the parts that decide about reuse.
    /// </summary>
    private static MetadataReference CreateProducer(string library, string mockedType, string receiver, Func<int, int> moveId, bool isNet8 = false)
    {
        var declaration = $"namespace ExternalLib {{ {library} }}";
        var surface = Surface(RunGenerator($"{declaration} class Usage {{ void M() => TUnit.Mocks.Mock.Of<ExternalLib.{mockedType}>(); }}"), "");
        var name = Regex.Match(surface, @"static class (?<name>\w+_MockMemberExtensions)").Groups["name"].Value;
        var fingerprint = Regex.Replace(
            Regex.Match(surface, "MemberSurfaceFingerprint = \"(?<value>.*)\";").Groups["value"].Value,
            @"(?<=;[MPS])\d+(?=:)", match => moveId(int.Parse(match.Value)).ToString());
        // The typed setup classes that the implementation's wrapper names.
        var wrappers = string.Concat(Regex.Matches(surface, @"sealed class (?<name>\w+_MockCall)(?<parameters><[^>]*>)?")
            .Select(match => $"public sealed class {match.Groups["name"].Value}{(match.Groups["parameters"].Length > 0 ? "<T, TResult>" : "")} {{ }} "));
        var typeParameters = receiver.EndsWith('>') ? "<T>" : "";
        var framework = isNet8 ? "[assembly: System.Runtime.Versioning.TargetFramework(\".NETCoreApp,Version=v8.0\")]" : "";

        return CreateExternalAssemblyReference($$"""
            {{framework}}
            {{declaration}}
            namespace TUnit.Mocks.Generated
            {
                public static class {{name}}
                {
                    public const string MemberSurfaceFingerprint = {{SymbolDisplay.FormatLiteral(fingerprint, quote: true)}};
                    public static void Touch{{typeParameters}}(this global::TUnit.Mocks.Mock<global::{{receiver}}> mock) { }
                }
                {{wrappers}}
            }
            """);
    }

    private static string Surface(string[] sources, string type)
        => sources.Single(source => Regex.IsMatch(source, $@"static class \w*{type}\w*_MockMemberExtensions"));
}
