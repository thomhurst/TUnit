using System.Reflection;
using TUnit.Core.Extensions;

namespace TUnit.UnitTests;

public class AttributeInheritanceTests
{
    [Test]
    [Arguments(typeof(Derived), new[] { "derived", "base" })]
    [Arguments(typeof(ImplicitDerived), new[] { "derived" })]
    public async Task Framework_fallback_matches_runtime_inheritance(Type type, string[] expected)
    {
        // Exercise the NETSTANDARD implementation on every runtime, including CI's net472 leg.
        var fallback = typeof(ReflectionExtensions).GetMethod("GetAttributesViaCustomAttributeData",
            BindingFlags.NonPublic | BindingFlags.Static, null, [typeof(ICustomAttributeProvider), typeof(Type), typeof(bool)], null)!;
        var actual = (Attribute[])fallback.Invoke(null, [type, typeof(Attribute), true])!;
#if NET
        await Assert.That(string.Join(",", type.GetCustomAttributes(true).OfType<LabelAttribute>().Select(x => x.Label)))
            .IsEqualTo(string.Join(",", expected));
#endif
        await Assert.That(string.Join(",", actual.OfType<LabelAttribute>().Select(x => x.Label)))
            .IsEqualTo(string.Join(",", expected));
    }

    [Test]
    [Arguments(typeof(MethodDerived), true, "derived,middle-repeat,base,base-repeat")]
    [Arguments(typeof(MethodDerived), false, "derived")]
    [Arguments(typeof(MethodHidden), true, "hidden")]
    [Arguments(typeof(GenericMethodDerived), true, "generic-derived,generic-base")]
    public async Task Framework_fallback_matches_overridden_method_inheritance(Type type, bool inherit, string expected)
    {
        var method = type.GetMethod("Run", [typeof(int)])!;
        var fallback = typeof(ReflectionExtensions).GetMethod("GetAttributesViaCustomAttributeData",
            BindingFlags.NonPublic | BindingFlags.Static, null, [typeof(ICustomAttributeProvider), typeof(Type), typeof(bool)], null)!;
        var actual = (Attribute[])fallback.Invoke(null, [method, typeof(Attribute), inherit])!;
#if NET
        await Assert.That(string.Join(",", method.GetCustomAttributes(inherit).OfType<LabelAttribute>().Select(x => x.Label)))
            .IsEqualTo(expected);
#endif
        await Assert.That(string.Join(",", actual.OfType<LabelAttribute>().Select(x => x.Label)))
            .IsEqualTo(expected);
    }

    [Test]
    [Arguments(typeof(Derived), "derived,base")]
    [Arguments(typeof(ImplicitDerived), "derived")]
    [Arguments(typeof(Interleaved), "first,second,third,base-second")]
    public async Task Filtered_read_matches_runtime_type_inheritance_and_order(Type type, string expected)
    {
        var actual = type.GetCustomAttributesWhere(static attributeType => attributeType != typeof(ThrowingAttribute));
#if NET
        if (type != typeof(Interleaved))
        {
            await Assert.That(Labels(actual)).IsEqualTo(Labels(type.GetCustomAttributes(true)));
        }
#endif
        await Assert.That(Labels(actual)).IsEqualTo(expected);
    }

    [Test]
    [Arguments(typeof(MethodDerived), "derived,middle-repeat,base,base-repeat")]
    [Arguments(typeof(MethodHidden), "hidden")]
    [Arguments(typeof(GenericMethodDerived), "generic-derived,generic-base")]
    public async Task Filtered_read_matches_runtime_method_inheritance(Type type, string expected)
    {
        var method = type.GetMethod("Run", [typeof(int)])!;
        var actual = method.GetCustomAttributesWhere(static _ => true);
#if NET
        await Assert.That(Labels(actual)).IsEqualTo(Labels(method.GetCustomAttributes(true)));
#endif
        await Assert.That(Labels(actual)).IsEqualTo(expected);
    }

    [Test]
    public async Task Filtered_read_does_not_construct_excluded_attributes()
    {
        // GetCustomAttributes(true) would throw from ThrowingAttribute's constructor.
        var actual = typeof(Interleaved).GetCustomAttributesWhere(static type => type != typeof(ThrowingAttribute));
        await Assert.That(actual.OfType<ThrowingAttribute>().Any()).IsFalse();
        await Assert.That(actual.Length).IsEqualTo(4);
    }

    [Test]
    public async Task Framework_fallback_invokes_the_recorded_constructor_overload()
    {
        // Activator.CreateInstance would bind "x" to the (string) overload instead of the declared (object) one.
        var actual = Fallback(typeof(ObjectOverloadUser), static _ => true);
#if NET
        await Assert.That(Labels(typeof(ObjectOverloadUser).GetCustomAttributes(true))).IsEqualTo("object:x,string:y");
#endif
        await Assert.That(Labels(actual)).IsEqualTo("object:x,string:y");
    }

    [Test]
    public async Task Framework_fallback_keeps_survivors_in_declaration_order_when_a_constructor_throws()
    {
        // The declared MaybeThrowing<int>("bad") is skipped; the inherited "base" must not take its slot.
        var actual = Fallback(typeof(ThrowingDeclared), static _ => true);
        await Assert.That(Labels(actual)).IsEqualTo("derived,base");
#if !NET
        // netstandard2.0 build: the filtered read goes through the fallback.
        await Assert.That(Labels(typeof(ThrowingDeclared).GetCustomAttributesWhere(static _ => true))).IsEqualTo("derived,base");
#endif
    }

    [Test]
    public async Task Filtered_read_constructs_included_subclasses_once()
    {
        // Requesting LabelAttribute also returns CountedLabelAttribute; it must be reused, not constructed again.
        var before = CountedLabelAttribute.Constructions;
        var actual = typeof(CountedSubclassUser).GetCustomAttributesWhere(static _ => true);
        await Assert.That(CountedLabelAttribute.Constructions - before).IsEqualTo(1);
        await Assert.That(Labels(actual)).IsEqualTo("plain,counted,other");
    }

    [Test]
    public async Task Filtered_read_constructs_included_subclasses_declared_before_their_base_once()
    {
        // The subclass is declared first; requesting it on its own and then LabelAttribute would construct it twice.
        var before = SubclassFirstCountedLabelAttribute.Constructions;
        var actual = typeof(SubclassFirstUser).GetCustomAttributesWhere(static _ => true);
        await Assert.That(SubclassFirstCountedLabelAttribute.Constructions - before).IsEqualTo(1);
        await Assert.That(Labels(actual)).IsEqualTo("counted,plain,other");
    }

    [Test]
    public async Task Filtered_read_drops_excluded_subclasses_of_included_types()
    {
        // Known limitation: on .NET the runtime constructs an excluded subclass when its included base type is
        // requested. It is still left out of the result. The netstandard2.0 fallback never constructs it.
        var before = ExcludedCountedLabelAttribute.Constructions;
        var actual = typeof(ExcludedSubclassUser).GetCustomAttributesWhere(
            static type => type != typeof(ExcludedCountedLabelAttribute));
#if NET
        await Assert.That(ExcludedCountedLabelAttribute.Constructions - before).IsEqualTo(1);
#else
        await Assert.That(ExcludedCountedLabelAttribute.Constructions - before).IsEqualTo(0);
#endif
        await Assert.That(Labels(actual)).IsEqualTo("plain");
    }

    private static Attribute[] Fallback(ICustomAttributeProvider provider, Func<Type, bool> include)
    {
        // Exercise the NETSTANDARD implementation on every runtime.
        var fallback = typeof(ReflectionExtensions).GetMethod("GetAttributesViaCustomAttributeData",
            BindingFlags.NonPublic | BindingFlags.Static, null, [typeof(ICustomAttributeProvider), typeof(Func<Type, bool>), typeof(bool)], null)!;
        return (Attribute[])fallback.Invoke(null, [provider, include, true])!;
    }

    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    private sealed class ModeAttribute : LabelAttribute
    {
        public ModeAttribute(object value) : base($"object:{value}") { }
        public ModeAttribute(string value) : base($"string:{value}") { }
    }

    [Mode((object)"x")]
    [Mode("y")]
    public class ObjectOverloadUser;

    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    private sealed class MaybeThrowingAttribute<T> : LabelAttribute
    {
        public MaybeThrowingAttribute(string label) : base(label)
        {
            if (label == "bad")
            {
                throw new InvalidOperationException("Declared attribute constructor throws");
            }
        }
    }

    [MaybeThrowing<int>("base")]
    public class ThrowingDeclaredBase;

    [MaybeThrowing<int>("bad")]
    [MaybeThrowing<string>("derived")]
    public class ThrowingDeclared : ThrowingDeclaredBase;

    // Each counter is read by one test only, so parallel tests cannot disturb it.
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    private sealed class CountedLabelAttribute : LabelAttribute
    {
        private static int _constructions;
        public static int Constructions => Volatile.Read(ref _constructions);
        public CountedLabelAttribute(string label) : base(label) => Interlocked.Increment(ref _constructions);
    }

    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    private sealed class ExcludedCountedLabelAttribute : LabelAttribute
    {
        private static int _constructions;
        public static int Constructions => Volatile.Read(ref _constructions);
        public ExcludedCountedLabelAttribute(string label) : base(label) => Interlocked.Increment(ref _constructions);
    }

    [Label("plain")]
    [CountedLabel("counted")]
    [OtherLabel("other")]
    public class CountedSubclassUser;

    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    private sealed class SubclassFirstCountedLabelAttribute : LabelAttribute
    {
        private static int _constructions;
        public static int Constructions => Volatile.Read(ref _constructions);
        public SubclassFirstCountedLabelAttribute(string label) : base(label) => Interlocked.Increment(ref _constructions);
    }

    [SubclassFirstCountedLabel("counted")]
    [Label("plain")]
    [OtherLabel("other")]
    public class SubclassFirstUser;

    [Label("plain")]
    [ExcludedCountedLabel("excluded")]
    public class ExcludedSubclassUser;

    private static string Labels(IEnumerable<object> attributes) =>
        string.Join(",", attributes.OfType<LabelAttribute>().Select(x => x.Label));

    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    private sealed class ThrowingAttribute : Attribute
    {
        public ThrowingAttribute() => throw new InvalidOperationException("Excluded attribute constructed");
    }

    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    private sealed class OtherLabelAttribute(string label) : LabelAttribute(label);

    [OtherLabel("base-second")]
    public class InterleavedBase;

    [Label("first")]
    [Throwing]
    [OtherLabel("second")]
    [Label("third")]
    public class Interleaved : InterleavedBase;

    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    private sealed class MethodSingleAttribute<T>(string label) : LabelAttribute(label);

    [AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
    private sealed class MethodRepeatAttribute(string label) : LabelAttribute(label);

    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    private sealed class MethodLocalAttribute() : LabelAttribute("excluded");

    public class MethodBase
    {
        [MethodSingle<string>("base"), MethodRepeat("base-repeat"), MethodLocal]
        public virtual void Run(int value) { }

        [MethodRepeat("wrong-overload")]
        public virtual void Run(string value) { }
    }

    public class MethodMiddle : MethodBase
    {
        [MethodSingle<int>("middle"), MethodRepeat("middle-repeat")]
        public override void Run(int value) { }
    }

    public class MethodDerived : MethodMiddle
    {
        [MethodSingle<int>("derived")]
        public override void Run(int value) { }
    }

    public class MethodHidden : MethodBase
    {
        [MethodRepeat("hidden")]
        public new virtual void Run(int value) { }
    }

    public class GenericMethodBase<T>
    {
        [MethodRepeat("generic-base")]
        public virtual void Run(T value) { }
    }

    public class GenericMethodDerived : GenericMethodBase<int>
    {
        [MethodRepeat("generic-derived")]
        public override void Run(int value) { }
    }

    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    public class LabelAttribute(string label) : Attribute
    {
        public string Label { get; } = label;
    }

    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    private sealed class SingleAttribute<T>(string label) : LabelAttribute(label);

    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    private sealed class LocalAttribute() : LabelAttribute("excluded");

    private sealed class ImplicitAttribute(string label) : LabelAttribute(label);

    [Single<string>("base")]
    [Local]
    public class Base;
    [Single<int>("middle")]
    public class Middle : Base;
    [Single<int>("derived")]
    public class Derived : Middle;

    [Implicit("base")]
    public class ImplicitBase;
    [Implicit("derived")]
    public class ImplicitDerived : ImplicitBase;
}
