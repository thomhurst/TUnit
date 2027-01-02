using TUnit.Engine.Services;

namespace TUnit.UnitTests;

/// <summary>
/// The class-name hint decides whether reflection discovery builds a class at all, so its
/// matching runs for every candidate type. These lock in the shapes it accepts and prove the
/// comparison is ordinal: the culture-sensitive <c>StartsWith</c>/<c>EndsWith</c> overloads it
/// used to call ignore zero-weight characters under ICU, so a name that only differs from the
/// hint by a soft hyphen matched on Linux and macOS but not under NLS on Windows.
/// </summary>
public class FilterHintsNameMatchingTests
{
    private const char SoftHyphen = '\u00ad';

    [Test]
    [Arguments("Outer", "Outer", true)]
    [Arguments("Outer", "Outer`1", true)]
    [Arguments("Outer", "Outer+Inner", true)]
    [Arguments("Outer", "Outer`1+Inner", true)]
    [Arguments("Inner", "Outer+Inner", true)]
    [Arguments("Inner", "Outer`1+Inner", true)]
    [Arguments("Outer", "OuterOther", false)]
    [Arguments("Outer", "NotOuter", false)]
    [Arguments("Inner", "Outer+InnerMost", false)]
    [Arguments("Outer", "", false)]
    public async Task CouldMatch_AcceptsTheNestedAndGenericShapesOfTheHint(
        string className, string testClassName, bool expected)
    {
        var hints = new FilterHints { ClassName = className };

        await Assert.That(hints.CouldMatch(testClassName, "AnyMethod")).IsEqualTo(expected);
    }

    [Test]
    [Arguments("Outer")]
    [Arguments("Outer`1")]
    [Arguments("Outer+Inner")]
    public async Task CouldMatch_RejectsNamesThatOnlyMatchUnderCultureSensitiveComparison(string shape)
    {
        // A soft hyphen has no collation weight, so "Ou<shy>ter" equals "Outer" to a
        // culture-sensitive comparison under ICU. An ordinal comparison must reject it.
        var hints = new FilterHints { ClassName = "Outer" };
        var name = shape.Replace("Outer", "Ou" + SoftHyphen + "ter");

        await Assert.That(hints.CouldMatch(name, "AnyMethod")).IsFalse();
    }

    [Test]
    public async Task CouldMatch_IgnoresTheClassNameWhenTheHintHasNone()
    {
        var hints = new FilterHints { MethodName = "Run" };

        await Assert.That(hints.CouldMatch("AnyClass", "Run")).IsTrue();
        await Assert.That(hints.CouldMatch("AnyClass", "Other")).IsFalse();
    }

    [Test]
    public async Task CouldTypeMatch_MatchesTheDeclaringAssemblyAndNamespaceOfTheType()
    {
        var type = typeof(FilterHintsNameMatchingTests);
        var assemblyName = type.Assembly.GetName().Name!;

        await Assert.That(new FilterHints
        {
            AssemblyName = assemblyName,
            Namespace = type.Namespace,
            ClassName = type.Name
        }.CouldTypeMatch(type)).IsTrue();

        await Assert.That(new FilterHints { AssemblyName = assemblyName + ".Other" }.CouldTypeMatch(type)).IsFalse();
        await Assert.That(new FilterHints { Namespace = "Some.Other.Namespace" }.CouldTypeMatch(type)).IsFalse();
        await Assert.That(new FilterHints { ClassName = "SomeOtherClass" }.CouldTypeMatch(type)).IsFalse();
    }

    [Test]
    public async Task CouldTypeMatch_MatchesANestedTypeByItsOwnNameAndByItsNestedPath()
    {
        var type = typeof(FilterHintsOuter.Inner);

        await Assert.That(new FilterHints { ClassName = "Inner" }.CouldTypeMatch(type)).IsTrue();
        await Assert.That(new FilterHints { ClassName = "FilterHintsOuter+Inner" }.CouldTypeMatch(type)).IsTrue();
        await Assert.That(new FilterHints { ClassName = "FilterHintsOuter" }.CouldTypeMatch(type)).IsTrue();
        await Assert.That(new FilterHints { ClassName = "Inner+FilterHintsOuter" }.CouldTypeMatch(type)).IsFalse();
    }
}

internal class FilterHintsOuter
{
    internal class Inner;
}
