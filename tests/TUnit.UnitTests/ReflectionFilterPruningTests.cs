using TUnit.Engine.Discovery;
using TUnit.Engine.Services;
using TUnit.UnitTests.ReflectionFilterPruningFixtures;

namespace TUnit.UnitTests;

/// <summary>
/// https://github.com/thomhurst/TUnit/issues/7969: reflection discovery builds only the classes a tree-node filter
/// can match, plus the classes they depend on through [DependsOn].
/// </summary>
public class ReflectionFilterPruningTests
{
    private const string FixtureNamespace = "TUnit.UnitTests.ReflectionFilterPruningFixtures";

    private static readonly System.Reflection.Assembly[] Assemblies = [typeof(PruningDependent).Assembly];

    [Test]
    public async Task Selects_Only_The_Classes_The_Filter_Names()
    {
        var selected = ReflectionTestDataCollector.SelectTypesForFilter(Assemblies,
            new FilterHints { Namespace = FixtureNamespace, ClassName = nameof(PruningUnrelated) });

        await Assert.That(selected).IsNotNull();
        await Assert.That(selected!).Contains(typeof(PruningUnrelated));
        await Assert.That(selected!).DoesNotContain(typeof(PruningDependent));
        await Assert.That(selected!).DoesNotContain(typeof(PruningMiddle));
    }

    [Test]
    public async Task Selects_Dependency_Classes_Transitively_With_Their_Subclasses()
    {
        var selected = ReflectionTestDataCollector.SelectTypesForFilter(Assemblies,
            new FilterHints { Namespace = FixtureNamespace, ClassName = nameof(PruningDependent) });

        await Assert.That(selected).IsNotNull();
        await Assert.That(selected!).Contains(typeof(PruningDependent));
        // [DependsOn] on a method of PruningDependent.
        await Assert.That(selected!).Contains(typeof(PruningMiddle));
        // [DependsOn] on PruningMiddle itself, naming a generic class definition.
        await Assert.That(selected!).Contains(typeof(PruningGenericRoot<>));
        // A dependency also matches the subclasses of its class.
        await Assert.That(selected!).Contains(typeof(PruningClosedGenericChild));
        await Assert.That(selected!).DoesNotContain(typeof(PruningUnrelated));
    }

    [Test]
    public async Task Selects_Nothing_When_The_Assembly_Does_Not_Match()
    {
        var selected = ReflectionTestDataCollector.SelectTypesForFilter(Assemblies,
            new FilterHints { AssemblyName = "Some.Other.Assembly", ClassName = nameof(PruningDependent) });

        await Assert.That(selected).IsNotNull();
        await Assert.That(selected!).IsEmpty();
    }

    [Test]
    public async Task Matches_The_Assembly_Name_Case_Insensitively()
    {
        // The authoritative TreeNodeFilter matches case-insensitively, so pruning must not drop a differently-cased assembly name.
        var assemblyName = typeof(PruningUnrelated).Assembly.GetName().Name!;
        var selected = ReflectionTestDataCollector.SelectTypesForFilter(Assemblies,
            new FilterHints { AssemblyName = assemblyName.ToLowerInvariant(), ClassName = nameof(PruningUnrelated) });

        await Assert.That(assemblyName.ToLowerInvariant()).IsNotEqualTo(assemblyName);
        await Assert.That(selected).IsNotNull();
        await Assert.That(selected!).Contains(typeof(PruningUnrelated));
        await Assert.That(selected!).DoesNotContain(typeof(PruningDependent));
    }

    [Test]
    public async Task Selects_Nothing_When_The_Assembly_Name_Only_Shares_A_Prefix()
    {
        var assemblyName = typeof(PruningUnrelated).Assembly.GetName().Name!;
        var selected = ReflectionTestDataCollector.SelectTypesForFilter(Assemblies,
            new FilterHints { AssemblyName = assemblyName.ToLowerInvariant() + ".other", ClassName = nameof(PruningUnrelated) });

        await Assert.That(selected).IsNotNull();
        await Assert.That(selected!).IsEmpty();
    }

    [Test]
    public async Task Selects_A_Class_Nested_In_A_Generic_Class_By_Its_Filter_Name()
    {
        // The filter path names the class "PruningGenericOuter+Inner"; its reflected name is "PruningGenericOuter`1+Inner".
        var selected = ReflectionTestDataCollector.SelectTypesForFilter(Assemblies,
            new FilterHints { Namespace = FixtureNamespace, ClassName = "PruningGenericOuter+Inner" });

        await Assert.That(selected).IsNotNull();
        await Assert.That(selected!).Contains(typeof(PruningGenericOuter<>.Inner));
    }

    [Test]
    public async Task Selects_Classes_That_Collected_Tests_Depend_On()
    {
        // Dynamic tests can carry a [DependsOn] supplied at run time, which no declared attribute shows.
        var selected = ReflectionTestDataCollector.SelectTypesForFilter(Assemblies,
            new FilterHints { Namespace = FixtureNamespace, ClassName = nameof(PruningUnrelated) },
            [typeof(PruningRuntimeDependency)]);

        await Assert.That(selected).IsNotNull();
        await Assert.That(selected!).Contains(typeof(PruningUnrelated));
        await Assert.That(selected!).Contains(typeof(PruningRuntimeDependency));
        await Assert.That(selected!).DoesNotContain(typeof(PruningDependent));
    }
}
