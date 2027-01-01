namespace TUnit.Assertions.Tests;

/// <summary>
/// Structural equivalency over types where a derived declaration hides a base one, either with
/// `new` or through a covariant override. Reflection reports both declarations for such a name,
/// which used to make member lookup ambiguous and throw out of the assertion. The comparison
/// uses the most derived declaration — the one C# binds for a reference of the runtime type —
/// and ignores the hidden base declaration. When that declaration cannot be compared, the most
/// derived one that can is used, so the name is still compared, once.
/// </summary>
public class ShadowedMemberEquivalencyTests
{
    public class BaseWithStringName
    {
        public string Name { get; set; } = "";
        public int Id { get; set; }
    }

    public class DerivedWithIntName : BaseWithStringName
    {
        public new int Name { get; set; }
    }

    public class BaseWithStringField
    {
        public string Name = "";
    }

    public class DerivedWithIntField : BaseWithStringField
    {
        public new int Name;
    }

    public class DerivedWithPropertyOverField : BaseWithStringField
    {
        public new int Name { get; set; }
    }

    public class BaseWithVirtualObject
    {
        public virtual object Value => "base";
    }

    public class DerivedWithCovariantOverride : BaseWithVirtualObject
    {
        public override string Value => "derived";
    }

    private static DerivedWithIntName Derived(int name, string baseName, int id = 1)
    {
        var instance = new DerivedWithIntName { Name = name, Id = id };
        ((BaseWithStringName)instance).Name = baseName;
        return instance;
    }

    [Test]
    public async Task ShadowedProperty_WithEqualValues_Passes()
    {
        var actual = new DerivedWithIntName { Name = 1 };
        var expected = new DerivedWithIntName { Name = 1 };

        await Assert.That(actual).IsEquivalentTo(expected);
    }

    [Test]
    public async Task ShadowedProperty_WithDifferentValues_FailsWithTheDerivedValues()
    {
        var actual = new DerivedWithIntName { Name = 1 };
        var expected = new DerivedWithIntName { Name = 2 };

        var exception = await Assert.ThrowsAsync<TUnitAssertionException>(
            async () => await Assert.That(actual).IsEquivalentTo(expected));

        await Assert.That(exception!.Message).Contains("Property Name did not match");
        await Assert.That(exception.Message).Contains("Expected: 2");
        await Assert.That(exception.Message).Contains("Received: 1");
    }

    /// <summary>
    /// The hidden base declaration is not compared at all: it is unreachable from a reference of
    /// the derived type, and reporting the same name twice with different values in one failure
    /// message would be unreadable.
    /// </summary>
    [Test]
    public async Task ShadowedProperty_HiddenBaseValues_AreNotCompared()
    {
        var actual = Derived(name: 1, baseName: "left");
        var expected = Derived(name: 1, baseName: "right");

        await Assert.That(actual).IsEquivalentTo(expected);
    }

    [Test]
    public async Task ShadowedProperty_ReportsTheMemberOnlyOnce_WhenAnotherMemberDiffers()
    {
        var actual = Derived(name: 1, baseName: "left", id: 10);
        var expected = Derived(name: 1, baseName: "right", id: 20);

        var exception = await Assert.ThrowsAsync<TUnitAssertionException>(
            async () => await Assert.That(actual).IsEquivalentTo(expected));

        await Assert.That(exception!.Message).Contains("Property Id did not match");
        await Assert.That(exception.Message).DoesNotContain("left");
        await Assert.That(exception.Message).DoesNotContain("right");
    }

    /// <summary>
    /// The expected side is the template. A derived actual is read through the expected side's
    /// own declaration, so when the actual's type hides that member - even with another type, as
    /// here from string to int - the hidden base value is what is compared, as it is for an item
    /// in a collection. The hiding declaration is not reported as an extra member either: the
    /// name was compared.
    /// </summary>
    [Test]
    public async Task ShadowingChangesMemberType_ComparedAgainstBaseTypedExpected_ComparesTheBaseDeclaration()
    {
        var actual = Derived(name: 1, baseName: "expected");
        var expected = new BaseWithStringName { Name = "expected", Id = 1 };

        await Assert.That(actual).IsEquivalentTo(expected);
        await Assert.That(actual).IsEquivalentTo(expected).WithPartialEquivalency();
    }

    [Test]
    public async Task ShadowingChangesMemberType_ComparedAgainstBaseTypedExpected_FailsWithTheBaseValues()
    {
        var actual = Derived(name: 1, baseName: "shadowed");
        var expected = new BaseWithStringName { Name = "expected", Id = 1 };

        var exception = await Assert.ThrowsAsync<TUnitAssertionException>(
            async () => await Assert.That(actual).IsEquivalentTo(expected));
        var partialException = await Assert.ThrowsAsync<TUnitAssertionException>(
            async () => await Assert.That(actual).IsEquivalentTo(expected).WithPartialEquivalency());

        await Assert.That(exception!.Message).Contains("Property Name did not match");
        await Assert.That(exception.Message).Contains("Expected: \"expected\"");
        await Assert.That(exception.Message).Contains("Received: \"shadowed\"");
        await Assert.That(partialException!.Message).Contains("Received: \"shadowed\"");
    }

    /// <summary>
    /// The other way around the base actual does not derive from the type that declares the
    /// expected side's hiding member, so that member is still matched by name and the values of
    /// the two declarations are compared, in a collection as at the top level.
    /// </summary>
    [Test]
    public async Task DerivedTypedExpected_AgainstBaseActual_StillMatchesTheMemberByName()
    {
        var actual = new BaseWithStringName { Name = "a", Id = 1 };
        var expected = Derived(name: 1, baseName: "a");

        var exception = await Assert.ThrowsAsync<TUnitAssertionException>(
            async () => await Assert.That(actual).IsEquivalentTo(expected));

        await Assert.That(exception!.Message).Contains("Property Name did not match");
        await Assert.That(exception.Message).Contains("Expected: 1");
        await Assert.That(exception.Message).Contains("Received: \"a\"");
        await Assert.That(new List<BaseWithStringName> { actual })
            .IsNotEquivalentTo(new List<BaseWithStringName> { expected });
    }

    [Test]
    public async Task ShadowedField_WithEqualValues_Passes()
    {
        var actual = new DerivedWithIntField { Name = 1 };
        var expected = new DerivedWithIntField { Name = 1 };

        await Assert.That(actual).IsEquivalentTo(expected);
    }

    [Test]
    public async Task ShadowedField_WithDifferentValues_FailsWithTheDerivedValues()
    {
        var actual = new DerivedWithIntField { Name = 1 };
        var expected = new DerivedWithIntField { Name = 2 };

        var exception = await Assert.ThrowsAsync<TUnitAssertionException>(
            async () => await Assert.That(actual).IsEquivalentTo(expected));

        await Assert.That(exception!.Message).Contains("Property Name did not match");
        await Assert.That(exception.Message).Contains("Expected: 2");
        await Assert.That(exception.Message).Contains("Received: 1");
    }

    [Test]
    public async Task PropertyShadowingAField_WithDifferentValues_FailsWithTheDerivedValues()
    {
        var actual = new DerivedWithPropertyOverField { Name = 1 };
        var expected = new DerivedWithPropertyOverField { Name = 2 };

        var exception = await Assert.ThrowsAsync<TUnitAssertionException>(
            async () => await Assert.That(actual).IsEquivalentTo(expected));

        await Assert.That(exception!.Message).Contains("Property Name did not match");
        await Assert.That(exception.Message).Contains("Expected: 2");
        await Assert.That(exception.Message).Contains("Received: 1");
    }

    [Test]
    public async Task CovariantOverride_WithEqualValues_Passes()
    {
        await Assert.That(new DerivedWithCovariantOverride())
            .IsEquivalentTo(new DerivedWithCovariantOverride());
    }

    [Test]
    public async Task ShadowedProperty_InACollection_ComparesOnlyTheDerivedDeclaration()
    {
        var actual = new List<DerivedWithIntName> { Derived(name: 1, baseName: "left") };
        var expected = new List<DerivedWithIntName> { Derived(name: 1, baseName: "right") };

        await Assert.That(actual).IsEquivalentTo(expected);
    }

    [Test]
    public async Task ShadowedProperty_InACollection_WithDifferentDerivedValues_Fails()
    {
        var actual = new List<DerivedWithIntName> { Derived(name: 1, baseName: "same") };
        var expected = new List<DerivedWithIntName> { Derived(name: 2, baseName: "same") };

        var exception = await Assert.ThrowsAsync<TUnitAssertionException>(
            async () => await Assert.That(actual).IsEquivalentTo(expected));

        await Assert.That(exception!.Message).Contains("differs at member Name");
        await Assert.That(exception.Message).Contains("expected 2 but found 1");
    }

    /// <summary>
    /// Nothing changes for a type that hides no member: the same members are compared, in the
    /// same order, with the same message.
    /// </summary>
    [Test]
    public async Task NonShadowingDerivedType_IsUnaffected()
    {
        var actual = new PlainDerived { Name = "a", Extra = 1 };
        var expected = new PlainDerived { Name = "b", Extra = 1 };

        var exception = await Assert.ThrowsAsync<TUnitAssertionException>(
            async () => await Assert.That(actual).IsEquivalentTo(expected));

        await Assert.That(exception!.Message).Contains("Property Name did not match");
        await Assert.That(exception.Message).Contains("Expected: \"b\"");
        await Assert.That(exception.Message).Contains("Received: \"a\"");
    }

    public class PlainBase
    {
        public string Name { get; set; } = "";
    }

    public class PlainDerived : PlainBase
    {
        public int Extra { get; set; }
    }

    public class BaseWithStringProperty
    {
        public string Name { get; set; } = "";
    }

    public class DerivedWithFieldOverProperty : BaseWithStringProperty
    {
        public new int Name;
    }

    public class BaseWithReadableSpanName
    {
        public string Name { get; set; } = "";
        public int Id { get; set; }
    }

    public class DerivedWithSpanOverProperty : BaseWithReadableSpanName
    {
        public new ReadOnlySpan<char> Name => "derived".AsSpan();
    }

    /// <summary>
    /// A field hiding a base property: the candidate list collects properties before fields, so
    /// here the later field candidate has to replace the earlier property candidate, the reverse
    /// of the property-over-field case above.
    /// </summary>
    [Test]
    public async Task FieldHidingAProperty_ComparesTheField_AndIgnoresTheHiddenProperty()
    {
        var actual = new DerivedWithFieldOverProperty { Name = 1 };
        var expected = new DerivedWithFieldOverProperty { Name = 1 };
        ((BaseWithStringProperty)actual).Name = "only actual";
        ((BaseWithStringProperty)expected).Name = "only expected";

        await Assert.That(actual).IsEquivalentTo(expected);
    }

    [Test]
    public async Task FieldHidingAProperty_WithDifferentFieldValues_FailsWithTheFieldValues()
    {
        var actual = new DerivedWithFieldOverProperty { Name = 1 };
        var expected = new DerivedWithFieldOverProperty { Name = 2 };

        var exception = await Assert.ThrowsAsync<TUnitAssertionException>(
            async () => await Assert.That(actual).IsEquivalentTo(expected));

        await Assert.That(exception!.Message).Contains("Property Name did not match");
        await Assert.That(exception.Message).Contains("Expected: 2");
        await Assert.That(exception.Message).Contains("Received: 1");
    }

    /// <summary>
    /// A derived ReadOnlySpan property cannot be compared, because a ref struct cannot be boxed.
    /// The name is then compared through the most derived declaration that can be read - here
    /// the hidden base property - as it was before hidden members were resolved, rather than
    /// dropping the name and letting a difference pass silently.
    /// </summary>
    [Test]
    public async Task SpanPropertyHidingAReadableProperty_ComparesTheReadableBaseDeclaration()
    {
        var actual = new DerivedWithSpanOverProperty { Id = 1 };
        var expected = new DerivedWithSpanOverProperty { Id = 1 };
        ((BaseWithReadableSpanName)actual).Name = "only actual";
        ((BaseWithReadableSpanName)expected).Name = "only expected";

        var exception = await Assert.ThrowsAsync<TUnitAssertionException>(
            async () => await Assert.That(actual).IsEquivalentTo(expected));

        await Assert.That(exception!.Message).Contains("Property Name did not match");
        await Assert.That(exception.Message).Contains("Expected: \"only expected\"");
        await Assert.That(exception.Message).Contains("Received: \"only actual\"");
    }

    [Test]
    public async Task SpanPropertyHidingAReadableProperty_WithEqualBaseValues_Passes()
    {
        var actual = new DerivedWithSpanOverProperty { Id = 1 };
        var expected = new DerivedWithSpanOverProperty { Id = 1 };
        ((BaseWithReadableSpanName)actual).Name = "same";
        ((BaseWithReadableSpanName)expected).Name = "same";

        await Assert.That(actual).IsEquivalentTo(expected);
    }

    [Test]
    public async Task SpanPropertyHidingAReadableProperty_StillComparesTheOtherMembers()
    {
        var actual = new DerivedWithSpanOverProperty { Id = 1 };
        var expected = new DerivedWithSpanOverProperty { Id = 2 };

        var exception = await Assert.ThrowsAsync<TUnitAssertionException>(
            async () => await Assert.That(actual).IsEquivalentTo(expected));

        await Assert.That(exception!.Message).Contains("Property Id did not match");
    }
    /// <summary>
    /// When the two sides have different runtime types, a member resolved on the actual side may
    /// not exist on the expected side's type at all: here the actual element's field hides a base
    /// property that is all the expected element has. Reading the actual side's FieldInfo from the
    /// base instance would throw, so the comparison resolves the member by name on each side's own
    /// runtime type and reports a mismatch instead of crashing.
    /// </summary>
    [Test]
    public async Task MixedRuntimeTypes_InACollection_ReportAMismatch_InsteadOfThrowing()
    {
        var actual = new List<BaseWithStringProperty> { new DerivedWithFieldOverProperty { Name = 1 } };
        var expected = new List<BaseWithStringProperty> { new() { Name = "expected" } };
        ((BaseWithStringProperty)actual[0]).Name = "different base value";

        await Assert.That(actual).IsNotEquivalentTo(expected);
    }

    [Test]
    public async Task MixedRuntimeTypes_TheOtherWayAround_AlsoReportAMismatch()
    {
        var actual = new List<BaseWithStringProperty> { new() { Name = "expected" } };
        var expected = new List<BaseWithStringProperty> { new DerivedWithFieldOverProperty { Name = 1 } };

        await Assert.That(actual).IsNotEquivalentTo(expected);
    }

    /// <summary>
    /// Resolving members by name across different runtime types must not match a collection
    /// against an object that merely shares its property names: the list's contents are never
    /// compared, so the two are not equivalent.
    /// </summary>
    [Test]
    public async Task CollectionAgainstAnObjectWithTheSameMemberNames_IsNotEquivalent()
    {
        var actual = new object[] { new { Count = 2, Capacity = 2 } };
        var expected = new object[] { new List<int>(2) { 10, 20 } };

        await Assert.That(actual).IsNotEquivalentTo(expected);
        await Assert.ThrowsAsync<TUnitAssertionException>(
            async () => await Assert.That(actual).IsEquivalentTo(expected));
    }

    /// <summary>
    /// A string is compared by value, so an object that only shares its Length is not equivalent
    /// to it.
    /// </summary>
    [Test]
    public async Task StringAgainstAnObjectWithTheSameLength_IsNotEquivalent()
    {
        var actual = new object[] { "abc" };
        var expected = new object[] { new { Length = 3 } };

        await Assert.That(actual).IsNotEquivalentTo(expected);
        await Assert.ThrowsAsync<TUnitAssertionException>(
            async () => await Assert.That(actual).IsEquivalentTo(expected));
    }

    /// <summary>
    /// A base-typed expected element still matches a derived actual element with extra members:
    /// only the expected side's members are compared.
    /// </summary>
    [Test]
    public async Task BaseExpected_AgainstDerivedActualWithExtraMembers_InACollection_IsEquivalent()
    {
        var actual = new List<PlainBase> { new PlainDerived { Name = "a", Extra = 1 } };
        var expected = new List<PlainBase> { new() { Name = "a" } };

        await Assert.That(actual).IsEquivalentTo(expected);
    }

    public class WithNonPublicGetter
    {
        public int Id { internal get; set; }
    }

    public class WithSetOnlyId
    {
        private int _id;

        public int Id { set => _id = value; }

        public int Stored => _id;
    }

    public class BaseWithPublicId
    {
        public int Id { get; set; }
    }

    public class DerivedHidingIdWithNonPublicGetter : BaseWithPublicId
    {
        public new int Id { internal get; set; }
    }

    /// <summary>
    /// A public property with a non-public getter is not one of the members a type contributes to
    /// the comparison, but the other side can still name it, and it is read through its getter.
    /// Treating it as missing would let partial equivalency skip a value that differs.
    /// </summary>
    [Test]
    public async Task NonPublicGetterOnActual_WithPartialEquivalency_ComparesItsValue()
    {
        var actual = new WithNonPublicGetter { Id = 6 };
        var expected = new { Id = 5 };

        var exception = await Assert.ThrowsAsync<TUnitAssertionException>(
            async () => await Assert.That(actual).IsEquivalentTo(expected).WithPartialEquivalency());

        await Assert.That(exception!.Message).Contains("Property Id did not match");
        await Assert.That(exception.Message).Contains("Expected: 5");
        await Assert.That(exception.Message).Contains("Received: 6");
    }

    [Test]
    public async Task NonPublicGetterOnActual_ReportsTheValueItReads()
    {
        var actual = new WithNonPublicGetter { Id = 6 };
        var expected = new { Id = 5 };

        var exception = await Assert.ThrowsAsync<TUnitAssertionException>(
            async () => await Assert.That(actual).IsEquivalentTo(expected));

        await Assert.That(exception!.Message).Contains("Property Id did not match");
        await Assert.That(exception.Message).Contains("Expected: 5");
        await Assert.That(exception.Message).Contains("Received: 6");
    }

    [Test]
    public async Task NonPublicGetterOnActual_WithEqualValue_Passes()
    {
        var actual = new WithNonPublicGetter { Id = 5 };
        var expected = new { Id = 5 };

        await Assert.That(actual).IsEquivalentTo(expected);
        await Assert.That(actual).IsEquivalentTo(expected).WithPartialEquivalency();
    }

    /// <summary>
    /// Collection items are compared by the expected item's members, each resolved by name on the
    /// actual item's own runtime type, so a non-public getter there is read as well.
    /// </summary>
    [Test]
    public async Task NonPublicGetterOnActualElement_InACollection_ComparesItsValue()
    {
        var expected = new object[] { new { Id = 5 } };

        await Assert.That(new object[] { new WithNonPublicGetter { Id = 5 } }).IsEquivalentTo(expected);
        await Assert.That(new object[] { new WithNonPublicGetter { Id = 6 } }).IsNotEquivalentTo(expected);
    }

    /// <summary>
    /// A derived property with a non-public getter that hides a public base property of the same
    /// type is the only declaration reflection reports for the name, so it is read, as it was
    /// before hidden members were resolved: the hidden base value is never compared.
    /// </summary>
    [Test]
    public async Task NonPublicGetterHidingAPublicBaseProperty_ReadsTheDerivedValue()
    {
        var actual = new DerivedHidingIdWithNonPublicGetter { Id = 6 };
        ((BaseWithPublicId)actual).Id = 5;
        var expected = new { Id = 5 };

        var exception = await Assert.ThrowsAsync<TUnitAssertionException>(
            async () => await Assert.That(actual).IsEquivalentTo(expected));
        var partialException = await Assert.ThrowsAsync<TUnitAssertionException>(
            async () => await Assert.That(actual).IsEquivalentTo(expected).WithPartialEquivalency());

        await Assert.That(exception!.Message).Contains("Received: 6");
        await Assert.That(partialException!.Message).Contains("Received: 6");
    }
    /// <summary>
    /// A set-only property cannot be read, so it is still treated as a member the actual side
    /// does not have, rather than being read and throwing.
    /// </summary>
    [Test]
    public async Task SetOnlyPropertyOnActual_IsTreatedAsMissing()
    {
        var actual = new WithSetOnlyId { Id = 6 };
        var expected = new { Id = 5, Stored = 6 };

        var exception = await Assert.ThrowsAsync<TUnitAssertionException>(
            async () => await Assert.That(actual).IsEquivalentTo(expected));

        await Assert.That(exception!.Message).Contains("Property Id did not match");
        await Assert.That(exception.Message).Contains("Received: null");
        await Assert.That(actual).IsEquivalentTo(expected).WithPartialEquivalency();
    }

    public class DerivedWithSetOnlyName : BaseWithStringName
    {
        public new int Name { set { } }
    }

    public class DerivedWithNonPublicGetterName : BaseWithStringName
    {
        public new int Name { internal get; set; }
    }

    public class DerivedWithSpanName : BaseWithStringName
    {
        public new ReadOnlySpan<char> Name => "derived".AsSpan();
    }

    public class WithSpanData
    {
        public ReadOnlySpan<char> Data => "abc".AsSpan();
    }

    public class WithIndexer
    {
        public int this[int index] => index;
    }

    private static T WithBaseName<T>(T instance, string baseName, int id = 1)
        where T : BaseWithStringName
    {
        instance.Name = baseName;
        instance.Id = id;
        return instance;
    }

    /// <summary>
    /// A derived declaration that cannot be compared (set-only here) does not take the name away:
    /// the readable base declaration it hides is compared instead, once.
    /// </summary>
    [Test]
    public async Task SetOnlyPropertyHidingAReadableProperty_ComparesTheReadableBaseDeclaration()
    {
        var actual = WithBaseName(new DerivedWithSetOnlyName(), "x");
        var expected = WithBaseName(new DerivedWithSetOnlyName(), "y");

        var exception = await Assert.ThrowsAsync<TUnitAssertionException>(
            async () => await Assert.That(actual).IsEquivalentTo(expected));

        await Assert.That(exception!.Message).Contains("Property Name did not match");
        await Assert.That(exception.Message).Contains("Expected: \"y\"");
        await Assert.That(exception.Message).Contains("Received: \"x\"");
        await Assert.That(actual).IsNotEquivalentTo(expected);
        await Assert.That(actual).IsEquivalentTo(WithBaseName(new DerivedWithSetOnlyName(), "x"));
    }

    [Test]
    public async Task NonPublicGetterHidingAReadablePropertyOfAnotherType_ComparesTheReadableBaseDeclaration()
    {
        var actual = WithBaseName(new DerivedWithNonPublicGetterName { Name = 1 }, "x");
        var expected = WithBaseName(new DerivedWithNonPublicGetterName { Name = 1 }, "y");

        var exception = await Assert.ThrowsAsync<TUnitAssertionException>(
            async () => await Assert.That(actual).IsEquivalentTo(expected));

        await Assert.That(exception!.Message).Contains("Property Name did not match");
        await Assert.That(exception.Message).Contains("Received: \"x\"");
    }

    /// <summary>
    /// The readable base declaration the name falls back to is also what the collection failure
    /// message walks, so the name is reported once, with the values that were compared.
    /// </summary>
    [Test]
    public async Task SetOnlyPropertyHidingAReadableProperty_InACollection_ReportsTheBaseValues()
    {
        var actual = new List<DerivedWithSetOnlyName> { WithBaseName(new DerivedWithSetOnlyName(), "x") };
        var expected = new List<DerivedWithSetOnlyName> { WithBaseName(new DerivedWithSetOnlyName(), "y") };

        var exception = await Assert.ThrowsAsync<TUnitAssertionException>(
            async () => await Assert.That(actual).IsEquivalentTo(expected));

        await Assert.That(exception!.Message).Contains("differs at member Name");
        await Assert.That(exception.Message).Contains("expected \"y\" but found \"x\"");
    }

    /// <summary>
    /// A member that cannot be compared on its own - a ref struct property, or an indexer - is
    /// not read when the other side names it: it is treated as missing, not read and thrown from.
    /// </summary>
    [Test]
    public async Task SpanPropertyOnActual_IsTreatedAsMissing()
    {
        var actual = new WithSpanData();
        var expected = new { Data = "abc" };

        var exception = await Assert.ThrowsAsync<TUnitAssertionException>(
            async () => await Assert.That(actual).IsEquivalentTo(expected));

        await Assert.That(exception!.Message).Contains("Property Data did not match");
        await Assert.That(exception.Message).Contains("Received: null");
        await Assert.That(new object[] { actual }).IsNotEquivalentTo(new object[] { expected });
    }

    [Test]
    public async Task IndexerOnActual_IsTreatedAsMissing()
    {
        var actual = new WithIndexer();
        var expected = new { Item = 1 };

        var exception = await Assert.ThrowsAsync<TUnitAssertionException>(
            async () => await Assert.That(actual).IsEquivalentTo(expected));

        await Assert.That(exception!.Message).Contains("Property Item did not match");
        await Assert.That(exception.Message).Contains("Received: null");
        await Assert.That(new object[] { actual }).IsNotEquivalentTo(new object[] { expected });
    }

    /// <summary>
    /// A base-typed expected element is compared through its own members, read from a derived
    /// actual element, whatever the derived type hides: the hidden base value is what the
    /// expected side declares.
    /// </summary>
    [Test]
    public async Task BaseExpected_AgainstDerivedActualHidingAMember_InACollection_ComparesTheBaseMember()
    {
        var expected = new List<BaseWithStringName> { new() { Name = "a", Id = 1 } };

        BaseWithStringName[] actuals =
        [
            Derived(name: 5, baseName: "a"),
            WithBaseName(new DerivedWithSetOnlyName(), "a"),
            WithBaseName(new DerivedWithNonPublicGetterName { Name = 5 }, "a"),
            WithBaseName(new DerivedWithSpanName(), "a"),
        ];

        foreach (var actual in actuals)
        {
            await Assert.That(new List<BaseWithStringName> { actual }).IsEquivalentTo(expected);
        }
    }

    [Test]
    public async Task BaseExpected_AgainstDerivedActualHidingAMember_InACollection_WithADifferentBaseValue_IsNotEquivalent()
    {
        var expected = new List<BaseWithStringName> { new() { Name = "a", Id = 1 } };

        BaseWithStringName[] actuals =
        [
            Derived(name: 5, baseName: "b"),
            WithBaseName(new DerivedWithSetOnlyName(), "b"),
            WithBaseName(new DerivedWithNonPublicGetterName { Name = 5 }, "b"),
            WithBaseName(new DerivedWithSpanName(), "b"),
        ];

        foreach (var actual in actuals)
        {
            await Assert.That(new List<BaseWithStringName> { actual }).IsNotEquivalentTo(expected);
        }
    }
}
