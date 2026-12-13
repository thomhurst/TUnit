namespace TUnit.Core.SourceGenerator.Tests;

internal class Tests7365 : TestsBase
{
    [Test]
    public Task Test() => RunTest(Path.Combine(
        Git.TestsDirectory.FullName,
        "TUnit.TestProject",
        "Bugs",
        "_7365",
        "ClassRowConstructorSelectionTests.cs"),
        async generatedFiles =>
        {
            var generated = string.Join("\n", generatedFiles);
            // Each row infers its class through the constructor it fits (#7365)
            await Assert.That(generated).Contains("RowsChooseTheirOwnConstructor<int[]>");
            await Assert.That(generated).Contains("RowsChooseTheirOwnConstructor<int>");
            // Every class row is known at generation time, so each factory calls the constructor its rows selected
            await Assert.That(generated).Contains("new global::TUnit.TestProject.Bugs._7365.RowsChooseTheirOwnConstructor<int>((args[0] switch { int[] __array0 => __array0, global::System.Array { Rank: 1 } __arraySource0 when !global::TUnit.Core.Converters.AotConverterRegistry.TryGetConverter(__arraySource0.GetType(), typeof(int[]), out _) => global::TUnit.Core.Helpers.CastHelper.ToTrailingArray<int>(__arraySource0), var __arrayOther0 => global::TUnit.Core.Helpers.CastHelper.Cast<int[]>(__arrayOther0) }), global::TUnit.Core.Helpers.CastHelper.Cast<int>(args[1]))");
            await Assert.That(generated).DoesNotContain("ConstructorSelector.Fits(args");
        });
}
