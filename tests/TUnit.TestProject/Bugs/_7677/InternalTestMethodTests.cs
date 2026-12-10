namespace TUnit.TestProject.Bugs._7677;

// Regression fixtures for https://github.com/thomhurst/TUnit/issues/7677: reflection discovery must find the
// internal and protected internal [Test] methods that source generation supports, declared and inherited,
// on generic and non-generic classes, without discovering overridden or hidden methods twice.

public class DeclaredInternalTests
{
    [Test]
    public void PublicTest()
    {
    }

    [Test]
    internal void InternalTest()
    {
    }

    [Test]
    protected internal void ProtectedInternalTest()
    {
    }
}

[GenerateGenericTest(typeof(int))]
[GenerateGenericTest(typeof(string))]
public class DeclaredInternalGenericTests<T>
{
    [Test]
    public void PublicTest()
    {
    }

    [Test]
    internal void InternalTest()
    {
    }

    [Test]
    protected internal void ProtectedInternalTest()
    {
    }
}

public abstract class InternalTestsBase
{
    [Test]
    public void InheritedPublicTest()
    {
    }

    [Test]
    internal void InheritedInternalTest()
    {
    }

    [Test]
    protected internal void InheritedProtectedInternalTest()
    {
    }

    // Derived classes override or hide these, so the base bodies must never run.
    [Test]
    internal virtual void OverriddenInternalTest()
    {
        throw new InvalidOperationException("The override should run instead of the base method.");
    }

    [Test]
    internal void HiddenInternalTest()
    {
        throw new InvalidOperationException("The hiding method should run instead of the base method.");
    }
}

[InheritsTests]
public class InheritedInternalTests : InternalTestsBase
{
    [Test]
    internal override void OverriddenInternalTest()
    {
    }

    [Test]
    internal new void HiddenInternalTest()
    {
    }
}

[InheritsTests]
[GenerateGenericTest(typeof(int))]
public class InheritedInternalGenericTests<T> : InternalTestsBase
{
    [Test]
    internal override void OverriddenInternalTest()
    {
    }

    [Test]
    internal new void HiddenInternalTest()
    {
    }
}
