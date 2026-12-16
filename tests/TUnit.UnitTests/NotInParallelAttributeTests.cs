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
}
