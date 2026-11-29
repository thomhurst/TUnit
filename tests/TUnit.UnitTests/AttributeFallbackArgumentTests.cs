using System.Reflection;
using TUnit.Core.Extensions;

namespace TUnit.UnitTests;

// Regression for #7741: the netstandard2.0 attribute fallback must rebuild constructor and
// named arguments with their declared types, as GetCustomAttributes does.
public class AttributeFallbackArgumentTests
{
    [Test]
    public async Task Fallback_preserves_argument_types_like_runtime_attributes()
    {
        var actual = InvokeFallback(typeof(Target)).OfType<ValuesAttribute>().Single();
        var expected = typeof(Target).GetCustomAttributes(true).OfType<ValuesAttribute>().Single();

        object?[] expectedValues = [1, "two", Colour.Green, null, typeof(string), new[] { Colour.Red, Colour.Green }];
        await AssertValues(expected, expectedValues);
        await AssertValues(actual, expectedValues);
        await Assert.That(actual.Single).IsEqualTo(Colour.Green);
        await Assert.That(actual.Boxed).IsTypeOf<Colour>();
        await Assert.That(actual.Named).IsEquivalentTo([Colour.Red, Colour.Green]);
        await Assert.That(actual.NamedBoxed).IsTypeOf<object[]>();
        await Assert.That(((object[])actual.NamedBoxed!)[0]).IsTypeOf<Colour>();
    }

    private static async Task AssertValues(ValuesAttribute attribute, object?[] expected)
    {
        await Assert.That(attribute.Values.Length).IsEqualTo(expected.Length);
        for (var i = 0; i < expected.Length; i++)
        {
            await Assert.That(attribute.Values[i]?.GetType()).IsEqualTo(expected[i]?.GetType());
        }
        await Assert.That(attribute.Values[2]).IsEqualTo(Colour.Green);
        await Assert.That((Colour[])attribute.Values[5]!).IsEquivalentTo([Colour.Red, Colour.Green]);
    }

    private static Attribute[] InvokeFallback(Type type)
    {
        // Exercise the NETSTANDARD implementation on every runtime, including CI's net472 leg.
        var fallback = typeof(ReflectionExtensions).GetMethod("GetAttributesViaCustomAttributeData",
            BindingFlags.NonPublic | BindingFlags.Static, null, [typeof(ICustomAttributeProvider), typeof(Type), typeof(bool)], null)!;
        return (Attribute[])fallback.Invoke(null, [type, typeof(Attribute), true])!;
    }

    public enum Colour { Red, Green }

    [AttributeUsage(AttributeTargets.Class)]
    public sealed class ValuesAttribute(Colour single, object boxed, params object?[] values) : Attribute
    {
        public Colour Single => single;
        public object Boxed => boxed;
        public object?[] Values => values;
        public Colour[]? Named { get; set; }
        public object? NamedBoxed { get; set; }
    }

    [Values(Colour.Green, Colour.Red, 1, "two", Colour.Green, null, typeof(string), new[] { Colour.Red, Colour.Green },
        Named = [Colour.Red, Colour.Green], NamedBoxed = new object[] { Colour.Green })]
    private sealed class Target;
}
