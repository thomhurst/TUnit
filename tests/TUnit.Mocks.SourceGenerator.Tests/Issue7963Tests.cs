namespace TUnit.Mocks.SourceGenerator.Tests;

/// <summary>
/// <c>T.Mock()</c> discovery resolves the receiver as a type at its position instead of binding the
/// enclosing member (#7963). These tests pin which receivers still count as a mockable type.
/// </summary>
public class Issue7963Tests : SnapshotTestBase
{
    private const string Contracts = """
        namespace Contracts
        {
            public interface IService { int Get(int value); }
            public interface IRepository<T> { T Find(int id); }
            public class Outer { public interface IInner { void Run(); } }
            public class Other { }
        }
        """;

    [Test]
    [Arguments("IService.Mock()", "global::Contracts.IService")]
    [Arguments("Contracts.IService.Mock()", "global::Contracts.IService")]
    [Arguments("global::Contracts.IService.Mock()", "global::Contracts.IService")]
    [Arguments("Svc.Mock()", "global::Contracts.IService")]
    [Arguments("IRepository<int>.Mock()", "global::Contracts.IRepository<T>")]
    [Arguments("Outer.IInner.Mock()", "global::Contracts.Outer.IInner")]
    [Arguments("Run(() => IService.Mock())", "global::Contracts.IService")]
    public async Task Type_Receiver_Is_Discovered(string expression, string expectedType)
    {
        var generated = Generate($$"""
            var result = {{expression}};
            """);

        await Assert.That(generated).Contains($"Mock<{expectedType}>");
    }

    [Test]
    public async Task Local_Of_Same_Type_And_Name_Is_Color_Color_And_Discovers_The_Type()
    {
        // `IService IService` is the "Color Color" case: a static member access through the name
        // binds to the type, so the generated T.Mock() extension is what the call would use.
        var generated = Generate("""
            IService IService = null!;
            var result = IService.Mock();
            """);

        await Assert.That(generated).Contains("Mock<global::Contracts.IService>");
    }

    [Test]
    [Arguments("Other IService = new Other();")]
    [Arguments("string IService = \"\";")]
    public async Task Local_Of_Other_Type_Shadows_The_Type(string declaration)
    {
        var generated = Generate($$"""
            {{declaration}}
            var result = IService.Mock();
            """);

        await Assert.That(generated).DoesNotContain("Mock<global::Contracts.IService>");
    }

    [Test]
    public async Task Parameter_Of_Other_Type_Shadows_The_Type()
    {
        var generated = RunGenerator(Wrap(
            members: """
                void Shadowed(Other IService)
                {
                    var result = IService.Mock();
                }
                """,
            body: ""));

        await Assert.That(string.Join("\n", generated)).DoesNotContain("Mock<global::Contracts.IService>");
    }

    [Test]
    public async Task Field_Of_Other_Type_Shadows_The_Type()
    {
        var generated = RunGenerator(Wrap(
            members: "private Other IService = new Other();",
            body: "var result = IService.Mock();"));

        await Assert.That(string.Join("\n", generated)).DoesNotContain("Mock<global::Contracts.IService>");
    }

    [Test]
    [Arguments("service.Mock()")]
    [Arguments("this.service.Mock()")]
    [Arguments("Create().Mock()")]
    public async Task Value_Receiver_Is_Not_Discovered(string expression)
    {
        var generated = RunGenerator(Wrap(
            members: """
                private Other service = new Other();
                private static Other Create() => new Other();
                """,
            body: $"var result = {expression};"));

        // Only the always-emitted, empty TUnit.Mocks.Generated namespace file.
        await Assert.That(string.Join("\n", generated)).DoesNotContain("global::TUnit.Mocks.Mock<");
    }

    private static string Generate(string body) => string.Join("\n", RunGenerator(Wrap(members: "", body: body)));

    private static string Wrap(string members, string body) => $$"""
        #nullable enable
        using System;
        using Contracts;
        using TUnit.Mocks;
        using Svc = Contracts.IService;

        {{Contracts}}

        namespace Consumer
        {
            public static class MockReceiverExtensions
            {
                public static object Mock(this Other other) => other;
            }

            public class Usage
            {
                {{members}}

                public void Test()
                {
                    {{body}}
                }

                private static T Run<T>(Func<T> func) => func();
            }
        }
        """;
}
