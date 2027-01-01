namespace TUnit.Assertions.Tests;

/// <summary>
/// Structural equivalency over types where a derived declaration hides a base one, either with
/// `new` or through a covariant override. Reflection reports both declarations for such a name,
/// which used to make member lookup ambiguous and throw out of the assertion. The comparison
/// uses the most derived declaration — the one C# binds for a reference of the runtime type —
/// and ignores the hidden base declaration. When that declaration cannot be compared, the most
/// derived one that can is used, so the name is still compared, once.
/// <para>
/// The expected side is the template: a member of it is read from an actual whose type derives
/// from the type that declares the member through that same declaration, and matched by name
/// only on an unrelated actual type. Each behaviour is checked at the top level and for an item
/// in a collection, which take different code paths and must agree.
/// </para>
/// </summary>
public class ShadowedMemberEquivalencyTests
{
    public enum Placement
    {
        TopLevel,
        InACollection,
    }

    public class Base
    {
        public string Name { get; set; } = "";
        public int Id { get; set; }
    }

    public class PropertyOverProperty : Base
    {
        public new int Name { get; set; }
    }

    public class FieldOverProperty : Base
    {
        public new int Name;
    }

    public class SetOnlyOverProperty : Base
    {
        public new int Name { set { } }
    }

    public class NonPublicGetterOverProperty : Base
    {
        public new int Name { internal get; set; }
    }

    public class SpanOverProperty : Base
    {
        public new ReadOnlySpan<char> Name => "derived".AsSpan();
    }

    public class WithExtra : Base
    {
        public int Extra { get; set; }
    }

    public class FieldBase
    {
        public string Name = "";
        public int Id;
    }

    public class FieldOverField : FieldBase
    {
        public new int Name;
    }

    public class PropertyOverField : FieldBase
    {
        public new int Name { get; set; }
    }

    public class CovariantBase
    {
        public virtual object Value => "base";
    }

    public class CovariantOverride : CovariantBase
    {
        public override string Value => "derived";
    }

    public class WithId
    {
        public int Id { get; set; }
    }

    public class NonPublicGetterId
    {
        public int Id { internal get; set; }
    }

    public class NonPublicGetterOverPublicId : WithId
    {
        public new int Id { internal get; set; }
    }

    public class SetOnlyId
    {
        public int Id { set { } }
    }

    public class SpanData
    {
        public ReadOnlySpan<char> Data => "abc".AsSpan();
    }

    public class WithIndexer
    {
        public int this[int index] => index;
    }

    private static readonly Placement[] Placements = [Placement.TopLevel, Placement.InACollection];

    private static T WithBase<T>(T instance, string baseName, int id = 1)
        where T : Base
    {
        instance.Name = baseName;
        instance.Id = id;
        return instance;
    }

    private static T WithFieldBase<T>(T instance, string baseName, int id)
        where T : FieldBase
    {
        instance.Name = baseName;
        instance.Id = id;
        return instance;
    }

    /// <summary>Hiding declarations that can be compared, created from (hiding value, hidden base value, Id).</summary>
    public static IEnumerable<Func<(string Kind, Func<int, string, int, object> Create, Placement Placement)>> ComparableHidingDeclarations()
    {
        foreach (var placement in Placements)
        {
            yield return () => ("property over property", (name, baseName, id) => WithBase(new PropertyOverProperty { Name = name }, baseName, id), placement);
            yield return () => ("field over property", (name, baseName, id) => WithBase(new FieldOverProperty { Name = name }, baseName, id), placement);
            yield return () => ("field over field", (name, baseName, id) => WithFieldBase(new FieldOverField { Name = name }, baseName, id), placement);
            yield return () => ("property over field", (name, baseName, id) => WithFieldBase(new PropertyOverField { Name = name }, baseName, id), placement);
        }
    }

    /// <summary>Hiding declarations that cannot be compared, created from (hidden base value, Id).</summary>
    public static IEnumerable<Func<(string Kind, Func<string, int, object> Create, Placement Placement)>> UncomparableHidingDeclarations()
    {
        foreach (var placement in Placements)
        {
            yield return () => ("set-only", (baseName, id) => WithBase(new SetOnlyOverProperty(), baseName, id), placement);
            yield return () => ("non-public getter", (baseName, id) => WithBase(new NonPublicGetterOverProperty { Name = 5 }, baseName, id), placement);
            yield return () => ("ref struct", (baseName, id) => WithBase(new SpanOverProperty(), baseName, id), placement);
        }
    }

    /// <summary>Every kind of declaration hiding <see cref="Base.Name"/>, created from the hidden base value.</summary>
    public static IEnumerable<Func<(string Kind, Func<string, Base> Create, Placement Placement)>> DerivedActualsHidingTheBaseName()
    {
        foreach (var placement in Placements)
        {
            yield return () => ("property over property", baseName => WithBase(new PropertyOverProperty { Name = 5 }, baseName), placement);
            yield return () => ("field over property", baseName => WithBase(new FieldOverProperty { Name = 5 }, baseName), placement);
            yield return () => ("set-only", baseName => WithBase(new SetOnlyOverProperty(), baseName), placement);
            yield return () => ("non-public getter", baseName => WithBase(new NonPublicGetterOverProperty { Name = 5 }, baseName), placement);
            yield return () => ("ref struct", baseName => WithBase(new SpanOverProperty(), baseName), placement);
        }
    }

    /// <summary>Comparable declarations hiding <see cref="Base.Name"/> with an int, created from (hiding value, hidden base value).</summary>
    public static IEnumerable<Func<(string Kind, Func<int, string, Base> Create, Placement Placement)>> DerivedExpectedsHidingTheBaseName()
    {
        foreach (var placement in Placements)
        {
            yield return () => ("property over property", (name, baseName) => WithBase(new PropertyOverProperty { Name = name }, baseName), placement);
            yield return () => ("field over property", (name, baseName) => WithBase(new FieldOverProperty { Name = name }, baseName), placement);
        }
    }

    /// <summary>Public properties with a non-public getter, on a type unrelated to the expected side, created from Id.</summary>
    public static IEnumerable<Func<(string Kind, Func<int, object> Create, Placement Placement)>> NonPublicGetters()
    {
        foreach (var placement in Placements)
        {
            yield return () => ("non-public getter", id => new NonPublicGetterId { Id = id }, placement);

            // Hiding a base property of the same type, it is the only declaration reflection
            // reports for the name, so it is read, and the hidden base value (99) never is.
            yield return () => ("non-public getter hiding a public property", id =>
            {
                var instance = new NonPublicGetterOverPublicId { Id = id };
                ((WithId)instance).Id = 99;
                return instance;
            }, placement);
        }
    }

    /// <summary>Members the expected side names but that cannot be read from the actual.</summary>
    public static IEnumerable<Func<(string Kind, object Actual, object Expected, string Member, string ExpectedValue, Placement Placement)>> UnreadableMembers()
    {
        foreach (var placement in Placements)
        {
            yield return () => ("set-only property", new SetOnlyId { Id = 5 }, new { Id = 5 }, "Id", "5", placement);
            yield return () => ("ref struct property", new SpanData(), new { Data = "abc" }, "Data", "\"abc\"", placement);
            yield return () => ("indexer", new WithIndexer(), new { Item = 1 }, "Item", "1", placement);
        }
    }

    /// <summary>
    /// A hiding declaration that can be compared is compared, once; the hidden base declaration is
    /// not compared or reported at all: it is unreachable from a reference of the derived type.
    /// </summary>
    [Test]
    [MethodDataSource(nameof(ComparableHidingDeclarations))]
    [DisplayName("$kind, $placement")]
    public async Task HidingDeclaration_IsCompared_AndTheHiddenOneIsNot(string kind, Func<int, string, int, object> create, Placement placement)
    {
        await AssertEquivalent(create(1, "left", 1), create(1, "right", 1), placement);

        var message = await AssertNotEquivalent(create(1, "left", 1), create(2, "right", 1), placement, "Name", "2", "1");
        await Assert.That(message).DoesNotContain("left").And.DoesNotContain("right");

        message = await AssertNotEquivalent(create(1, "left", 10), create(1, "right", 20), placement, "Id", "20", "10");
        await Assert.That(message).DoesNotContain("left").And.DoesNotContain("right");
    }

    /// <summary>
    /// A hiding declaration that cannot be compared (set-only, a non-public getter, a ref struct)
    /// does not take the name away: the readable base declaration it hides is compared instead,
    /// once, rather than the name being dropped and a difference passing silently.
    /// </summary>
    [Test]
    [MethodDataSource(nameof(UncomparableHidingDeclarations))]
    [DisplayName("$kind, $placement")]
    public async Task UncomparableHidingDeclaration_LeavesTheNameToTheHiddenReadableOne(string kind, Func<string, int, object> create, Placement placement)
    {
        await AssertEquivalent(create("x", 1), create("x", 1), placement);
        await AssertNotEquivalent(create("x", 1), create("y", 1), placement, "Name", "\"y\"", "\"x\"");
        await AssertNotEquivalent(create("x", 10), create("x", 20), placement, "Id", "20", "10");
    }

    /// <summary>
    /// A base-typed expected is read through its own declarations from a derived actual, whatever
    /// the derived type hides: the hidden base value is what the expected side declares. The hiding
    /// declaration is not an extra member of the actual either, because the name was compared.
    /// </summary>
    [Test]
    [MethodDataSource(nameof(DerivedActualsHidingTheBaseName))]
    [DisplayName("$kind, $placement")]
    public async Task BaseTypedExpected_ReadsItsOwnDeclaration_FromADerivedActualThatHidesIt(string kind, Func<string, Base> create, Placement placement)
    {
        var expected = new Base { Name = "a", Id = 1 };

        await AssertEquivalent(create("a"), expected, placement);
        await AssertNotEquivalent(create("b"), expected, placement, "Name", "\"a\"", "\"b\"");

        if (placement == Placement.TopLevel)
        {
            await Assert.That(create("a")).IsEquivalentTo(expected).WithPartialEquivalency();
            var exception = await Assert.ThrowsAsync<TUnitAssertionException>(
                async () => await Assert.That(create("b")).IsEquivalentTo(expected).WithPartialEquivalency());
            await Assert.That(exception!.Message).Contains("Received: \"b\"");
        }
    }

    /// <summary>
    /// The other way around, the base actual does not derive from the type that declares the
    /// expected side's hiding member, so that member is matched by name and the values of the two
    /// declarations are compared: a mismatch is reported, not a crash reading a derived field from
    /// a base instance.
    /// </summary>
    [Test]
    [MethodDataSource(nameof(DerivedExpectedsHidingTheBaseName))]
    [DisplayName("$kind, $placement")]
    public async Task DerivedTypedExpected_MatchesItsHidingMemberByName_OnABaseActual(string kind, Func<int, string, Base> create, Placement placement)
    {
        var actual = new Base { Name = "a", Id = 1 };

        await AssertNotEquivalent(actual, create(1, "a"), placement, "Name", "1", "\"a\"");
    }

    [Test]
    [Arguments(Placement.TopLevel)]
    [Arguments(Placement.InACollection)]
    public async Task CovariantOverride_IsComparedOnce(Placement placement)
    {
        await AssertEquivalent(new CovariantOverride(), new CovariantOverride(), placement);
    }

    /// <summary>
    /// A public property with a non-public getter is not one of the members a type contributes to
    /// the comparison, but the expected side can still name it, and it is read through its getter.
    /// Treating it as missing would let partial equivalency skip a value that differs.
    /// </summary>
    [Test]
    [MethodDataSource(nameof(NonPublicGetters))]
    [DisplayName("$kind, $placement")]
    public async Task NonPublicGetter_IsReadByName(string kind, Func<int, object> create, Placement placement)
    {
        var expected = new { Id = 5 };

        await AssertEquivalent(create(5), expected, placement);
        await AssertNotEquivalent(create(6), expected, placement, "Id", "5", "6");

        if (placement == Placement.TopLevel)
        {
            await Assert.That(create(5)).IsEquivalentTo(expected).WithPartialEquivalency();
            var exception = await Assert.ThrowsAsync<TUnitAssertionException>(
                async () => await Assert.That(create(6)).IsEquivalentTo(expected).WithPartialEquivalency());
            await Assert.That(exception!.Message).Contains("Received: 6");
        }
    }

    /// <summary>
    /// A member that cannot be read - set-only, a ref struct that cannot be boxed, or an indexer
    /// that needs arguments - is treated as missing when the expected side names it, rather than
    /// being read and throwing.
    /// </summary>
    [Test]
    [MethodDataSource(nameof(UnreadableMembers))]
    [DisplayName("$kind, $placement")]
    public async Task UnreadableMember_IsTreatedAsMissing(string kind, object actual, object expected, string member, string expectedValue, Placement placement)
    {
        await AssertNotEquivalent(actual, expected, placement, member, expectedValue, "null");

        if (placement == Placement.TopLevel)
        {
            await Assert.That(actual).IsEquivalentTo(expected).WithPartialEquivalency();
        }
    }

    public static IEnumerable<Func<(string Kind, object Actual, object Expected)>> UnrelatedShapes()
    {
        yield return () => ("a collection against an object with its member names", new { Count = 2, Capacity = 2 }, new List<int>(2) { 10, 20 });
        yield return () => ("a string against an object with its length", "abc", new { Length = 3 });
    }

    /// <summary>
    /// Matching members by name across unrelated runtime types must not match shapes that merely
    /// share member names: a collection's items, or a string's value, are never compared that way.
    /// </summary>
    [Test]
    [MethodDataSource(nameof(UnrelatedShapes))]
    [DisplayName("$kind")]
    public async Task UnrelatedShapesWithTheSameMemberNames_InACollection_AreNotEquivalent(string kind, object actual, object expected)
    {
        await AssertNotEquivalent(actual, expected, Placement.InACollection);
    }

    /// <summary>
    /// Nothing changes for types that hide no member: the same members are compared with the same
    /// message, and a base-typed expected item still matches a derived actual item with extra
    /// members, as only the expected side's members are compared in a collection.
    /// </summary>
    [Test]
    public async Task TypesThatHideNothing_AreUnaffected()
    {
        await AssertNotEquivalent(
            new WithExtra { Name = "a", Extra = 1 },
            new WithExtra { Name = "b", Extra = 1 },
            Placement.TopLevel,
            "Name",
            "\"b\"",
            "\"a\"");

        await Assert.That(new List<Base> { new WithExtra { Name = "a", Extra = 1 } })
            .IsEquivalentTo(new List<Base> { new() { Name = "a" } });
    }

    private static async Task AssertEquivalent(object actual, object expected, Placement placement)
    {
        if (placement == Placement.TopLevel)
        {
            await Assert.That(actual).IsEquivalentTo(expected);
        }
        else
        {
            await Assert.That(new[] { actual }).IsEquivalentTo(new[] { expected });
        }
    }

    /// <summary>
    /// Asserts that IsEquivalentTo fails and IsNotEquivalentTo passes, and returns the failure
    /// message. Where a member is given, the message must name it and the values it compared.
    /// </summary>
    private static async Task<string> AssertNotEquivalent(
        object actual,
        object expected,
        Placement placement,
        string? member = null,
        string? expectedValue = null,
        string? receivedValue = null)
    {
        var exception = await Assert.ThrowsAsync<TUnitAssertionException>(
            async () => await AssertEquivalent(actual, expected, placement));
        var message = exception!.Message;

        if (placement == Placement.TopLevel)
        {
            await Assert.That(actual).IsNotEquivalentTo(expected);

            if (member is not null)
            {
                await Assert.That(message).Contains($"Property {member} did not match");
                await Assert.That(message).Contains($"Expected: {expectedValue}");
                await Assert.That(message).Contains($"Received: {receivedValue}");
            }
        }
        else
        {
            await Assert.That(new[] { actual }).IsNotEquivalentTo(new[] { expected });

            // The collection message walks the members of a pair of items of the same type only.
            if (member is not null && actual.GetType() == expected.GetType())
            {
                await Assert.That(message).Contains($"differs at member {member}");
                await Assert.That(message).Contains($"expected {expectedValue} but found {receivedValue}");
            }
        }

        return message;
    }
}
