using TUnit.Assertions.Extensions;
using TUnit.Core.Exceptions;

namespace TUnit.UnitTests;

public class CoreNameCompatibilityTests
{
    [Test]
    public async Task Existing_Timeout_Can_Be_Caught_By_The_New_Name()
    {
        var exception = await Assert.That(() => RunHelpers.RunWithTimeoutAsync(
            _ => new TaskCompletionSource<bool>().Task, TimeSpan.FromSeconds(1), CancellationToken.None))
            .Throws<TestTimeoutException>();

#pragma warning disable CS0618 // Preserve the exact type for 1.x callers.
        await Assert.That(exception).IsTypeOf<Core.Exceptions.TimeoutException>();
#pragma warning restore CS0618
    }

    [Test]
    public async Task Reference_Comparers_Ignore_Value_Equality()
    {
        var first = new string('x', 1);
        var second = new string('x', 1);
#pragma warning disable CS0618 // Verify the public 1.x comparer remains usable.
        var legacy = Core.Helpers.ReferenceEqualityComparer.Instance;
#pragma warning restore CS0618
        var current = Core.Helpers.ReferenceEqualityComparer<object>.Instance;
        await Assert.That(legacy.Equals(first, second)).IsFalse();
        await Assert.That(current.Equals(first, second)).IsFalse();
        await Assert.That(current.Equals(first, first)).IsTrue();
        await Assert.That(current.GetHashCode(first)).IsEqualTo(legacy.GetHashCode(first));
    }
}
