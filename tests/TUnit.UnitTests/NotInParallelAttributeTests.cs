namespace TUnit.UnitTests;

public class NotInParallelAttributeTests
{
    // A null key would be held but never reported as blocking, so tests sharing it could overlap.
    [Test]
    public async Task NullConstraintKey_InArray_IsRejected()
    {
        await Assert.That(() => new NotInParallelAttribute([null!])).Throws<ArgumentException>();
        await Assert.That(() => new NotInParallelAttribute(["a", null!])).Throws<ArgumentException>();
    }

    // A constraint built directly, not from the attribute, must be checked too: the scheduler
    // would otherwise fail on the null key.
    [Test]
    public async Task NullConstraintKey_InDirectlyBuiltConstraint_IsRejected()
    {
        await Assert.That(() => new NotInParallelConstraint(["a", null!])).Throws<ArgumentException>();
        await Assert.That(() => new NotInParallelConstraint(null!)).Throws<ArgumentNullException>();

        var valid = new NotInParallelConstraint(["a"]);
        await Assert.That(() => valid with { NotInParallelConstraintKeys = [null!] }).Throws<ArgumentException>();
        await Assert.That(valid.NotInParallelConstraintKeys).IsEquivalentTo(["a"]);
    }

    // The scheduler takes and releases the keys it read: a caller changing its array later
    // must not change them.
    [Test]
    public async Task Constraint_CopiesItsKeys()
    {
        var keys = new[] { "a" };
        var constraint = new NotInParallelConstraint(keys);
        keys[0] = "b";

        await Assert.That(constraint.NotInParallelConstraintKeys).IsEquivalentTo(["a"]);
    }
}
