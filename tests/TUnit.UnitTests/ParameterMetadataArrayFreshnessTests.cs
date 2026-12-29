namespace TUnit.UnitTests;

/// <summary>
/// Pins the invariant that makes the generator's per-signature <c>__SigN()</c> factories safe: they share the
/// expression that builds a <see cref="ParameterMetadata"/> array, never the array itself.
/// <c>ParameterMetadataFactory.Attach</c> stores a resolver and a position in each element it is handed, so the
/// elements belong to exactly one method. These tests show both halves of that: handing the same array to two
/// methods corrupts it, and building it afresh each time does not.
/// </summary>
public class ParameterMetadataArrayFreshnessTests
{
    private static ParameterMetadata[] NewSignature() =>
    [
        ParameterMetadataFactory.Create(typeof(int), "value", new ConcreteType(typeof(int)), false),
        ParameterMetadataFactory.Create(typeof(string), "text", new ConcreteType(typeof(string)), false),
    ];

    [Test]
    public async Task Attaching_one_array_to_two_methods_leaves_the_last_one_owning_it()
    {
        var shared = NewSignature();

        var first = ParameterMetadataFactory.ForMethod(typeof(Target), nameof(Target.First), true, shared);
        var second = ParameterMetadataFactory.ForMethod(typeof(Target), nameof(Target.Second), true, shared);

        // Both calls return the very array they were given, so both "methods" now describe the second one.
        await Assert.That(ReferenceEquals(first, shared)).IsTrue();
        await Assert.That(ReferenceEquals(second, shared)).IsTrue();
        await Assert.That(first[0].ReflectionInfo.Member.Name).IsEqualTo(nameof(Target.Second));
        await Assert.That(first[1].ReflectionInfo.Member.Name).IsEqualTo(nameof(Target.Second));
    }

    [Test]
    public async Task A_fresh_array_per_method_keeps_each_one_pointing_at_itself()
    {
        var first = ParameterMetadataFactory.ForMethod(typeof(Target), nameof(Target.First), true, NewSignature());
        var second = ParameterMetadataFactory.ForMethod(typeof(Target), nameof(Target.Second), true, NewSignature());

        await Assert.That(ReferenceEquals(first, second)).IsFalse();
        await Assert.That(ReferenceEquals(first[0], second[0])).IsFalse();
        await Assert.That(first[0].ReflectionInfo.Member.Name).IsEqualTo(nameof(Target.First));
        await Assert.That(first[1].ReflectionInfo.Member.Name).IsEqualTo(nameof(Target.First));
        await Assert.That(second[0].ReflectionInfo.Member.Name).IsEqualTo(nameof(Target.Second));
        await Assert.That(second[1].ReflectionInfo.Member.Name).IsEqualTo(nameof(Target.Second));
    }

    private static class Target
    {
        public static void First(int value, string text)
        {
        }

        public static void Second(int value, string text)
        {
        }
    }
}
