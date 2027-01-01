namespace TUnit.Mocks.SourceGenerator.Tests;

public class Issue8331Tests : SnapshotTestBase
{
    [Test]
    [Arguments("BaseAct")]
    [Arguments("BaseAct?")]
    [Arguments("BaseAct, IDisposable, new()")]
    [Arguments("Delegate")]
    [Arguments("class")]
    [Arguments("class?")]
    [Arguments("IDisposable")]
    [Arguments("notnull")]
    [Arguments("struct")]
    [Arguments("unmanaged")]
    [Arguments("new()")]
    [Arguments("")]
    public void Nullable_Generic_Method_Overrides_Compile(string constraints)
    {
        var clause = constraints.Length == 0 ? "" : $"where T : {constraints}";
        var source = $$"""
            #nullable enable
            using System;
            using System.Threading.Tasks;
            using TUnit.Mocks;

            public class BaseAct : IDisposable { public void Dispose() { } }

            public abstract class AbstractService
            {
                public abstract T? FindAbstract<T>() {{clause}};
                protected abstract void AcceptAbstract<T>(T? value) {{clause}};
            }

            public class Service
            {
                public virtual T? Find<T>(params object?[]? keyValues) {{clause}} => default;
                public virtual Task<(T? act, string error)> FindAsync<T>() {{clause}} => throw new NotImplementedException();
                public virtual T?[] FindAll<T>() {{clause}} => [];
                public virtual void Accept<T>(T? value) {{clause}} { }
                public virtual void Exchange<T>(ref T? value, out T? previous) {{clause}} => previous = value;
                public virtual void NotAnnotated<T>(T value) {{clause}} { }
            }

            public class Usage
            {
                public object Partial() => Mock.Of<Service>();
                public object Abstract() => Mock.Of<AbstractService>();
                public object Wrap() => Mock.Wrap(new Service());
            }
            """;

        AssertMockImplementationsCompile(source);
        AssertGeneratedCodeHasNoNullableWarnings(source);
    }

    [Test]
    public void Multiple_Type_Parameters_Preserve_Their_Own_Constraint_Kind()
    {
        const string source = """
            #nullable enable
            using TUnit.Mocks;

            public class BaseAct { }

            public class Service
            {
                public virtual T? Echo<T, U, V>(U? value, V? other) where T : BaseAct where U : struct => default;
                public virtual T? Find<T, U>() where T : U where U : BaseAct => default;
            }

            public class Usage
            {
                public object Partial() => Mock.Of<Service>();
                public object Wrap() => Mock.Wrap(new Service());
            }
            """;

        AssertMockImplementationsCompile(source);
        AssertGeneratedCodeHasNoNullableWarnings(source);
    }

    private static void AssertMockImplementationsCompile(string source)
    {
        // The pinned test Roslyn predates C# 14 extension blocks. Runtime regressions compile
        // the complete output with the SDK; every other generated file must compile here.
        var errors = GetGeneratedCompilationErrors(source)
            .Where(error => error.Location.SourceTree?.FilePath.EndsWith("_MockStaticExtension.g.cs", StringComparison.Ordinal) != true)
            .ToList();

        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"Generated compilation failed:{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
        }
    }
}
