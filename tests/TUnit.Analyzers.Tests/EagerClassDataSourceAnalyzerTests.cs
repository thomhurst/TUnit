using Verifier = TUnit.Analyzers.Tests.Verifiers.CSharpAnalyzerVerifier<TUnit.Analyzers.EagerClassDataSourceAnalyzer>;

namespace TUnit.Analyzers.Tests;

public class EagerClassDataSourceAnalyzerTests
{
    [Test]
    [Arguments("ClassDataSource<MyData>({|#0:Eager = true|})")]
    [Arguments("ClassDataSource<MyData>(Shared = SharedType.None, {|#0:Eager = true|})")]
    [Arguments("ClassDataSource(typeof(MyData), {|#0:Eager = true|})")]
    [Arguments("ClassDataSource<MyData, MyData>(Shared = [SharedType.None, SharedType.None], {|#0:Eager = true|})")]
    [Arguments("ClassDataSource<MyData, MyData>(Shared = new[] { SharedType.None }, {|#0:Eager = true|})")]
    public async Task Eager_Without_Sharing_Is_Reported(string attribute)
    {
        await Verifier.VerifyAnalyzerAsync(
            Source(attribute),
            Verifier.Diagnostic(Rules.EagerWithoutSharing).WithLocation(0));
    }

    [Test]
    [Arguments("ClassDataSource<MyData>")]
    [Arguments("ClassDataSource<MyData>(Eager = false)")]
    [Arguments("ClassDataSource<MyData>(Shared = SharedType.PerClass, Eager = true)")]
    [Arguments("ClassDataSource<MyData>(Shared = SharedType.Keyed, Key = \"key\", Eager = true)")]
    [Arguments("ClassDataSource(typeof(MyData), Shared = [SharedType.PerTestSession], Eager = true)")]
    [Arguments("ClassDataSource<MyData, MyData>(Shared = [SharedType.None, SharedType.PerAssembly], Eager = true)")]
    public async Task Other_Class_Data_Sources_Are_Not_Reported(string attribute)
    {
        await Verifier.VerifyAnalyzerAsync(Source(attribute));
    }

    private static string Source(string attribute) =>
        $$"""
        using TUnit.Core;

        public class MyClass
        {
            [Test]
            [{{attribute}}]
            public void MyTest(MyData first, MyData second)
            {
            }
        }

        public class MyData;
        """;
}
