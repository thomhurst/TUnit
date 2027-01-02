using System.Collections;
using System.Collections.Immutable;

namespace TUnit.Assertions.Tests;

/// <summary>
/// Tests for per-type comparers on <c>IsEquivalentTo</c>: <c>.Using&lt;T&gt;(...)</c> and the
/// <c>.WithTolerance(TimeSpan)</c> shorthand for <see cref="DateTime"/>.
/// </summary>
public class EquivalencyComparerTests
{
    private static readonly DateTime Noon = new(2024, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    [Test]
    public async Task WithTolerance_Covers_Every_DateTime_In_The_Graph()
    {
        var actual = BuildReport(Noon);
        var expected = BuildReport(Noon.AddMilliseconds(250));

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .WithTolerance(TimeSpan.FromSeconds(1));
    }

    [Test]
    public async Task The_Same_Graph_Without_A_Tolerance_Still_Fails()
    {
        var actual = BuildReport(Noon);
        var expected = BuildReport(Noon.AddMilliseconds(250));

        var action = async () => await TUnitAssert.That(actual).IsEquivalentTo(expected);

        await TUnitAssert.That(action).Throws<AssertionException>();
    }

    [Test]
    public async Task WithTolerance_Fails_And_Names_The_Member_Outside_The_Tolerance()
    {
        var actual = BuildReport(Noon);
        var expected = BuildReport(Noon);
        expected = expected with { Entry = expected.Entry with { OccurredAt = Noon.AddMinutes(5) } };

        var action = async () => await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .WithTolerance(TimeSpan.FromSeconds(1));

        var exception = await TUnitAssert.That(action).Throws<AssertionException>();

        await TUnitAssert.That(exception!.Message).Contains("Entry.OccurredAt");
    }

    [Test]
    public async Task WithTolerance_Fails_And_Names_The_Collection_Item_Outside_The_Tolerance()
    {
        var actual = BuildReport(Noon);
        var expected = BuildReport(Noon);
        expected.Deadlines[1] = Noon.AddHours(3);

        var action = async () => await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .WithTolerance(TimeSpan.FromSeconds(1));

        var exception = await TUnitAssert.That(action).Throws<AssertionException>();

        await TUnitAssert.That(exception!.Message).Contains("Deadlines.[1]");
    }

    [Test]
    public async Task WithTolerance_Rejects_A_Negative_Tolerance()
    {
        var action = async () => await TUnitAssert.That(BuildReport(Noon))
            .IsEquivalentTo(BuildReport(Noon))
            .WithTolerance(TimeSpan.FromSeconds(-1));

        await TUnitAssert.That(action).Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    public async Task A_Null_DateTime_On_One_Side_Is_Not_Rescued_By_A_Tolerance()
    {
        var actual = BuildReport(Noon);
        var expected = BuildReport(Noon) with { ApprovedAt = null };

        var action = async () => await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .WithTolerance(TimeSpan.FromDays(3650));

        await TUnitAssert.That(action).Throws<AssertionException>();
    }

    [Test]
    public async Task Using_Double_Comparer_Accepts_Accumulated_Floating_Point_Error()
    {
        // 0.1 + 0.2 is not 0.3, so exact equality is the wrong comparison for this member.
        var actual = new Batch
        {
            Label = "run-1",
            Readings = [new Reading { Sensor = "a", Value = 0.1 + 0.2 }]
        };
        var expected = new Batch
        {
            Label = "run-1",
            Readings = [new Reading { Sensor = "a", Value = 0.3 }]
        };

        var withoutComparer = async () => await TUnitAssert.That(actual).IsEquivalentTo(expected);
        await TUnitAssert.That(withoutComparer).Throws<AssertionException>();

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .Using(new ApproximateDoubleComparer(1e-9));
    }

    [Test]
    public async Task Using_Accepts_A_Predicate_In_Place_Of_A_Comparer()
    {
        var actual = new Batch
        {
            Label = "run-1",
            Readings = [new Reading { Sensor = "a", Value = 0.1 + 0.2 }]
        };
        var expected = new Batch
        {
            Label = "run-1",
            Readings = [new Reading { Sensor = "a", Value = 0.3 }]
        };

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .Using<double>((a, b) => Math.Abs(a - b) <= 1e-9);
    }

    [Test]
    public async Task Using_Rejects_A_Null_Comparer()
    {
        var action = async () => await TUnitAssert.That(BuildReport(Noon))
            .IsEquivalentTo(BuildReport(Noon))
            .Using<DateTime>((IEqualityComparer<DateTime>)null!);

        await TUnitAssert.That(action).Throws<ArgumentNullException>();
    }

    [Test]
    public async Task A_Type_With_A_Comparer_Is_A_Leaf_And_Its_Members_Are_Never_Read()
    {
        // Money.Receipt throws when read, so the assertion only passes if the walk stopped at
        // Money and asked the comparer.
        var actual = new Invoice { Reference = "INV-1", Total = new Money { Amount = 10m, Currency = "EUR" } };
        var expected = new Invoice { Reference = "INV-1", Total = new Money { Amount = 10m, Currency = "EUR" } };

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .Using(MoneyComparer.Instance);
    }

    [Test]
    public async Task A_Type_With_A_Comparer_Fails_When_The_Comparer_Says_So()
    {
        var actual = new Invoice { Reference = "INV-1", Total = new Money { Amount = 10m, Currency = "EUR" } };
        var expected = new Invoice { Reference = "INV-1", Total = new Money { Amount = 11m, Currency = "EUR" } };

        var action = async () => await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .Using(MoneyComparer.Instance);

        var exception = await TUnitAssert.That(action).Throws<AssertionException>();

        await TUnitAssert.That(exception!.Message).Contains("Total");
    }

    [Test]
    public async Task IgnoringMember_Wins_Over_A_Registered_Comparer()
    {
        var comparer = new RecordingComparer<DateTime>((_, _) => false);
        var actual = new Snapshot { Name = "s", TakenAt = Noon };
        var expected = new Snapshot { Name = "s", TakenAt = Noon.AddYears(5) };

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .IgnoringMember(nameof(Snapshot.TakenAt))
            .Using(comparer);

        await TUnitAssert.That(comparer.CallCount).IsEqualTo(0);
    }

    [Test]
    public async Task IgnoringType_Wins_Over_A_Registered_Comparer()
    {
        var comparer = new RecordingComparer<DateTime>((_, _) => false);
        var actual = new Snapshot { Name = "s", TakenAt = Noon };
        var expected = new Snapshot { Name = "s", TakenAt = Noon.AddYears(5) };

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .IgnoringType<DateTime>()
            .Using(comparer);

        await TUnitAssert.That(comparer.CallCount).IsEqualTo(0);
    }

    [Test]
    public async Task Without_The_Exclusion_The_Same_Comparer_Decides_And_Fails()
    {
        var comparer = new RecordingComparer<DateTime>((_, _) => false);
        var actual = new Snapshot { Name = "s", TakenAt = Noon };
        var expected = new Snapshot { Name = "s", TakenAt = Noon.AddYears(5) };

        var action = async () => await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .Using(comparer);

        await TUnitAssert.That(action).Throws<AssertionException>();
        await TUnitAssert.That(comparer.CallCount).IsEqualTo(1);
    }

    [Test]
    public async Task A_Comparer_Is_Matched_On_The_Declared_Type_Not_The_Runtime_Type()
    {
        var actual = new Pen { Occupant = new Dog { Name = "Rex", Breed = "Collie" } };
        var expected = new Pen { Occupant = new Dog { Name = "Rex", Breed = "Beagle" } };

        // Pen.Occupant is declared as Animal, so the Animal comparer runs and Breed is never
        // compared.
        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .Using<Animal>((a, b) => a!.Name == b!.Name);
    }

    [Test]
    public async Task A_Comparer_For_A_Derived_Type_Does_Not_Run_For_A_Base_Typed_Member()
    {
        var actual = new Pen { Occupant = new Dog { Name = "Rex", Breed = "Collie" } };
        var expected = new Pen { Occupant = new Dog { Name = "Rex", Breed = "Beagle" } };

        // Registering for Dog does not reach a member declared as Animal, so the walk descends
        // and finds Breed.
        var action = async () => await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .Using<Dog>((a, b) => a!.Name == b!.Name);

        var exception = await TUnitAssert.That(action).Throws<AssertionException>();

        await TUnitAssert.That(exception!.Message).Contains("Breed");
    }

    [Test]
    public async Task A_Comparer_Registered_For_An_Interface_Runs_For_An_Interface_Typed_Member()
    {
        var actual = new Document { Id = new Slug { Value = "intro", Debug = "a" } };
        var expected = new Document { Id = new Slug { Value = "intro", Debug = "b" } };

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .Using<IIdentifier>((a, b) => a!.Value == b!.Value);
    }

    [Test]
    public async Task A_Null_On_One_Side_Does_Not_Reach_The_Comparer()
    {
        // The comparer would call these equal, but a leaf that is present on one side only is a
        // mismatch and the comparer is never handed the null.
        var comparer = new RecordingComparer<Money>((_, _) => true);
        var actual = new Invoice { Reference = "INV-1", Total = new Money { Amount = 10m, Currency = "EUR" } };
        var expected = new Invoice { Reference = "INV-1", Total = null };

        var action = async () => await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .Using(comparer);

        await TUnitAssert.That(action).Throws<AssertionException>();
        await TUnitAssert.That(comparer.CallCount).IsEqualTo(0);
    }

    [Test]
    public async Task Nulls_On_Both_Sides_Are_Equal_Without_Reaching_The_Comparer()
    {
        var comparer = new RecordingComparer<Money>((_, _) => false);
        var actual = new Invoice { Reference = "INV-1", Total = null };
        var expected = new Invoice { Reference = "INV-1", Total = null };

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .Using(comparer);

        await TUnitAssert.That(comparer.CallCount).IsEqualTo(0);
    }

    [Test]
    public async Task The_Last_Comparer_Registered_For_A_Type_Wins()
    {
        var actual = new Snapshot { Name = "s", TakenAt = Noon };
        var expected = new Snapshot { Name = "s", TakenAt = Noon.AddYears(5) };

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .Using<DateTime>((_, _) => false)
            .Using<DateTime>((_, _) => true);
    }

    [Test]
    public async Task The_Last_Comparer_Registered_For_A_Type_Wins_When_It_Rejects()
    {
        var actual = new Snapshot { Name = "s", TakenAt = Noon };
        var expected = new Snapshot { Name = "s", TakenAt = Noon };

        var action = async () => await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .Using<DateTime>((_, _) => true)
            .Using<DateTime>((_, _) => false);

        await TUnitAssert.That(action).Throws<AssertionException>();
    }

    [Test]
    public async Task WithTolerance_Replaces_An_Earlier_DateTime_Comparer()
    {
        var actual = new Snapshot { Name = "s", TakenAt = Noon };
        var expected = new Snapshot { Name = "s", TakenAt = Noon.AddMilliseconds(100) };

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .Using<DateTime>((_, _) => false)
            .WithTolerance(TimeSpan.FromSeconds(1));
    }

    [Test]
    public async Task Cycle_Detection_Still_Terminates_When_A_Comparer_Is_Registered()
    {
        var actual = new Node { Name = "root", StampedAt = Noon };
        actual.Next = actual;

        var expected = new Node { Name = "root", StampedAt = Noon.AddMilliseconds(100) };
        expected.Next = expected;

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .WithTolerance(TimeSpan.FromSeconds(1));
    }

    [Test]
    public async Task Partial_Equivalency_Still_Applies_When_A_Comparer_Is_Registered()
    {
        var actual = new Snapshot { Name = "s", TakenAt = Noon };
        var expected = new { TakenAt = Noon.AddMilliseconds(100) };

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .WithPartialEquivalency()
            .WithTolerance(TimeSpan.FromSeconds(1));
    }

    // ---------------------------------------------------------------------------------------
    // A comparer registered for a nullable value type.
    //
    // Registration normalises the key the same way the lookup does, so Using<DateTime?> and
    // Using<DateTime> register the same comparer and both reach a DateTime? member. Without the
    // normalisation the nullable registration was a silent no-op: the comparer never ran and the
    // walk fell back to Equals.
    // ---------------------------------------------------------------------------------------

    [Test]
    public async Task A_Comparer_Registered_For_A_Nullable_Type_Reaches_A_Nullable_Member()
    {
        var actual = new Window { Name = "w", ClosesAt = Noon };
        var expected = new Window { Name = "w", ClosesAt = Noon.AddYears(5) };

        // Equals says these differ by five years, so the assertion can only pass if the nullable
        // comparer actually ran.
        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .Using<DateTime?>((a, b) => a!.Value.TimeOfDay == b!.Value.TimeOfDay);
    }

    [Test]
    public async Task A_Comparer_Registered_For_A_Nullable_Type_Can_Reject_Values_Equals_Accepts()
    {
        var actual = new Window { Name = "w", ClosesAt = Noon };
        var expected = new Window { Name = "w", ClosesAt = Noon };

        // Equals says these are the same instant, so a failure can only come from the comparer.
        var action = async () => await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .Using<DateTime?>((_, _) => false);

        var exception = await TUnitAssert.That(action).Throws<AssertionException>();

        await TUnitAssert.That(exception!.Message).Contains("ClosesAt");
    }

    [Test]
    public async Task A_Comparer_Registered_For_A_Nullable_Type_Reaches_A_Non_Nullable_Member()
    {
        var actual = new Snapshot { Name = "s", TakenAt = Noon };
        var expected = new Snapshot { Name = "s", TakenAt = Noon.AddYears(5) };

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .Using<DateTime?>((a, b) => a!.Value.TimeOfDay == b!.Value.TimeOfDay);
    }

    [Test]
    public async Task A_Comparer_Registered_For_The_Underlying_Type_Reaches_A_Nullable_Member()
    {
        var actual = new Window { Name = "w", ClosesAt = Noon };
        var expected = new Window { Name = "w", ClosesAt = Noon.AddYears(5) };

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .Using<DateTime>((a, b) => a.TimeOfDay == b.TimeOfDay);
    }

    [Test]
    public async Task A_Null_Nullable_Member_On_One_Side_Does_Not_Reach_A_Nullable_Comparer()
    {
        var comparer = new RecordingComparer<DateTime?>((_, _) => true);
        var actual = new Window { Name = "w", ClosesAt = Noon };
        var expected = new Window { Name = "w", ClosesAt = null };

        var action = async () => await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .Using(comparer);

        await TUnitAssert.That(action).Throws<AssertionException>();
        await TUnitAssert.That(comparer.CallCount).IsEqualTo(0);
    }

    [Test]
    public async Task Two_Null_Nullable_Members_Are_Equal_Without_Reaching_A_Nullable_Comparer()
    {
        var comparer = new RecordingComparer<DateTime?>((_, _) => false);
        var actual = new Window { Name = "w", ClosesAt = null };
        var expected = new Window { Name = "w", ClosesAt = null };

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .Using(comparer);

        await TUnitAssert.That(comparer.CallCount).IsEqualTo(0);
    }

    // ---------------------------------------------------------------------------------------
    // A value that is not of the comparer's type.
    //
    // The declared type resolves the comparer but does not guarantee that both values are of it:
    // at the root it describes the asserted value only, and for a member it is read from the
    // expected type while the actual value comes from a same-named member that may be typed
    // differently. Such a value is not the comparer's to judge, so the walk falls through to the
    // ordinary comparison and reports a mismatch, which is what these inputs did before comparers
    // existed. Invoking the comparer would throw InvalidCastException out of its unboxing cast,
    // and an exception that is not an AssertionException also escapes .Or chains.
    // ---------------------------------------------------------------------------------------

    [Test]
    public async Task A_Root_Expected_Value_Of_Another_Type_Falls_Through_To_The_Ordinary_Comparison()
    {
        // The declared type is int, so the comparer is found, but the expected side is a long.
        var action = async () => await TUnitAssert.That(1)
            .IsEquivalentTo(1L)
            .Using<int>((a, b) => a == b);

        await TUnitAssert.That(action).Throws<AssertionException>();
    }

    [Test]
    public async Task A_Root_Comparer_Still_Decides_When_Both_Sides_Are_Of_Its_Type()
    {
        await TUnitAssert.That(1)
            .IsEquivalentTo(2)
            .Using<int>((_, _) => true);
    }

    [Test]
    public async Task A_Root_IEqualityComparer_Is_Never_Handed_A_Value_Of_Another_Type()
    {
        var action = async () => await TUnitAssert.That(1.0d)
            .IsEquivalentTo(1)
            .Using(new ApproximateDoubleComparer(1e-9));

        await TUnitAssert.That(action).Throws<AssertionException>();
    }

    [Test]
    public async Task WithTolerance_Is_Never_Handed_A_Value_That_Is_Not_A_DateTime()
    {
        var action = async () => await TUnitAssert.That(Noon)
            .IsEquivalentTo(new DateTimeOffset(Noon))
            .WithTolerance(TimeSpan.FromDays(3650));

        await TUnitAssert.That(action).Throws<AssertionException>();
    }

    [Test]
    public async Task A_Member_Typed_Differently_On_Each_Side_Falls_Through_To_The_Ordinary_Comparison()
    {
        // The member loop walks the expected type, so the declared type is long while the value
        // read from actual is an int.
        var actual = new { Value = 1 };
        var expected = new { Value = 1L };

        var action = async () => await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .Using<long>((a, b) => a == b);

        var exception = await TUnitAssert.That(action).Throws<AssertionException>();

        await TUnitAssert.That(exception!.Message).Contains("Value");
    }

    [Test]
    public async Task A_Member_Typed_Differently_Under_Partial_Equivalency_Falls_Through_As_Well()
    {
        var actual = new Measurement { Value = 1, Note = "first" };
        var expected = new { Value = 1L };

        var action = async () => await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .WithPartialEquivalency()
            .Using<long>((a, b) => a == b);

        var exception = await TUnitAssert.That(action).Throws<AssertionException>();

        await TUnitAssert.That(exception!.Message).Contains("Value");
    }

    // ---------------------------------------------------------------------------------------
    // Collection items take the collection's declared element type.
    // ---------------------------------------------------------------------------------------

    [Test]
    public async Task Collection_Items_Resolve_A_Comparer_From_The_Declared_Element_Type()
    {
        var actual = new Shelter { Residents = new List<Dog> { new() { Name = "Rex", Breed = "Collie" } } };
        var expected = new Shelter { Residents = new List<Dog> { new() { Name = "Rex", Breed = "Beagle" } } };

        // Shelter.Residents is declared IEnumerable<Animal>, so its items are Animal whatever the
        // runtime list holds, and the Animal comparer stops the walk before it reads Breed.
        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .Using<Animal>((a, b) => a!.Name == b!.Name);
    }

    [Test]
    public async Task A_Comparer_For_The_Runtime_Element_Type_Does_Not_Run_For_Collection_Items()
    {
        var actual = new Shelter { Residents = new List<Dog> { new() { Name = "Rex", Breed = "Collie" } } };
        var expected = new Shelter { Residents = new List<Dog> { new() { Name = "Rex", Breed = "Beagle" } } };

        // The list is a List<Dog>, but the declared element type is Animal, so a Dog comparer is
        // no more applicable here than it is to a member declared Animal.
        var action = async () => await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .Using<Dog>((a, b) => a!.Name == b!.Name);

        var exception = await TUnitAssert.That(action).Throws<AssertionException>();

        await TUnitAssert.That(exception!.Message).Contains("Breed");
    }

    [Test]
    public async Task An_Interface_Typed_Collection_Member_Resolves_Its_Declared_Element_Type()
    {
        var actual = new Kennel { Occupants = new List<Dog> { new() { Name = "Rex", Breed = "Collie" } } };
        var expected = new Kennel { Occupants = new List<Dog> { new() { Name = "Rex", Breed = "Beagle" } } };

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .Using<Animal>((a, b) => a!.Name == b!.Name);
    }

    [Test]
    public async Task A_Comparer_For_The_Runtime_Element_Type_Does_Not_Run_For_An_Interface_Typed_Member()
    {
        var actual = new Kennel { Occupants = new List<Dog> { new() { Name = "Rex", Breed = "Collie" } } };
        var expected = new Kennel { Occupants = new List<Dog> { new() { Name = "Rex", Breed = "Beagle" } } };

        var action = async () => await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .Using<Dog>((a, b) => a!.Name == b!.Name);

        var exception = await TUnitAssert.That(action).Throws<AssertionException>();

        await TUnitAssert.That(exception!.Message).Contains("Breed");
    }

    [Test]
    public async Task A_Comparer_Is_Not_Consulted_For_The_Same_Instance_On_Both_Sides()
    {
        // An equality comparer must treat a value as equal to itself, so a shared instance is
        // equivalent by identity and its comparer never runs.
        var money = new Money { Amount = 10m, Currency = "EUR" };
        var comparer = new RecordingComparer<Money>((_, _) => false);

        await TUnitAssert.That(new Invoice { Reference = "INV-1", Total = money })
            .IsEquivalentTo(new Invoice { Reference = "INV-1", Total = money })
            .Using(comparer);

        await TUnitAssert.That(comparer.CallCount).IsEqualTo(0);
    }

    [Test]
    public async Task A_Shared_Instance_Is_Never_Read_When_A_Comparer_Is_Registered()
    {
        var value = new Unstable();
        var actual = new { Items = Enumerable.Repeat(value, 100).ToList() };
        var expected = new { Items = Enumerable.Repeat(value, 100).ToList() };

        await TUnitAssert.That(actual).IsEquivalentTo(expected).Using<string>((a, b) => a == b);

        await TUnitAssert.That(value.GetReads()).IsEqualTo(0);
    }

    [Test]
    public async Task A_Shared_Instance_Is_Never_Read_When_No_Comparer_Is_Registered()
    {
        var value = new Unstable();

        await TUnitAssert.That(value).IsEquivalentTo(value);

        await TUnitAssert.That(value.GetReads()).IsEqualTo(0);
    }

    [Test]
    public async Task A_Shared_Instance_With_A_Getter_That_Returns_A_New_Object_Completes()
    {
        // Walking this instance would never end: every read of Next is a new object to walk.
        var endless = new Endless();

        await TUnitAssert.That(new { Item = endless })
            .IsEquivalentTo(new { Item = endless })
            .Using<string>((a, b) => !string.IsNullOrWhiteSpace(a) && a == b);
    }

    [Test]
    public async Task Walking_A_Shared_Member_Does_Not_Hide_A_Later_Mismatch_With_That_Instance()
    {
        var shared = new Measurement { Value = 1, Note = "a" };
        var actual = new Pair { First = shared, Second = shared };
        var expected = new Pair { First = shared, Second = new Measurement { Value = 1, Note = "b" } };

        var action = async () => await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .Using<int>((a, b) => a == b);

        var exception = await TUnitAssert.That(action).Throws<AssertionException>();
        await TUnitAssert.That(exception!.Message).Contains("Second.Note");
    }

    [Test]
    public async Task Walking_A_Shared_Item_Does_Not_Hide_A_Later_Mismatch_With_That_Instance()
    {
        var shared = new Measurement { Value = 1 };
        var actual = new { Items = new[] { shared, shared } };
        var expected = new { Items = new[] { shared, new Measurement { Value = 2 } } };

        var action = async () => await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .WithTolerance(TimeSpan.FromSeconds(1));

        var exception = await TUnitAssert.That(action).Throws<AssertionException>();
        await TUnitAssert.That(exception!.Message).Contains("Items.[1].Value");
    }

    [Test]
    public async Task Ignoring_A_Path_Under_A_Shared_Instance_Still_Compares_Another_Path_To_It()
    {
        // Separate string instances, so the predicate has to judge Second.Note rather than the
        // pair passing by identity.
        var shared = new Measurement { Value = 1, Note = new string(' ', 1) };
        var actual = new Pair { First = shared, Second = shared };
        var expected = new Pair { First = shared, Second = new Measurement { Value = 1, Note = new string(' ', 1) } };

        var action = async () => await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .IgnoringMember("First.Note")
            .Using<string>((a, b) => !string.IsNullOrWhiteSpace(a) && a == b);

        var exception = await TUnitAssert.That(action).Throws<AssertionException>();
        await TUnitAssert.That(exception!.Message).Contains("Second.Note");
    }

    // ---------------------------------------------------------------------------------------
    // IgnoringType wins over a comparer for items and the root too. A member of an ignored type
    // is skipped; an item or the root is compared as it would be with no comparer registered.
    // ---------------------------------------------------------------------------------------

    [Test]
    public async Task IgnoringType_Wins_Over_A_Registered_Comparer_For_Collection_Items()
    {
        var comparer = new RecordingComparer<DateTime>((_, _) => false);
        var actual = new Timeline { Times = [Noon, Noon.AddHours(1)] };
        var expected = new Timeline { Times = [Noon, Noon.AddHours(1)] };

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .IgnoringType<DateTime>()
            .Using(comparer);

        await TUnitAssert.That(comparer.CallCount).IsEqualTo(0);
    }

    [Test]
    public async Task IgnoringType_Wins_Over_A_Registered_Comparer_At_The_Root()
    {
        var comparer = new RecordingComparer<DateTime>((_, _) => false);

        await TUnitAssert.That(Noon)
            .IsEquivalentTo(Noon)
            .IgnoringType<DateTime>()
            .Using(comparer);

        await TUnitAssert.That(comparer.CallCount).IsEqualTo(0);
    }

    [Test]
    public async Task Collection_Items_Of_An_Ignored_Type_Are_Still_Compared_As_Without_A_Comparer()
    {
        // IgnoringType has never skipped collection items, and a comparer it overrides does not
        // change that: the items fall back to Equals and the difference is reported.
        var actual = new Timeline { Times = [Noon] };
        var expected = new Timeline { Times = [Noon.AddMilliseconds(250)] };

        var action = async () => await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .IgnoringType<DateTime>()
            .WithTolerance(TimeSpan.FromSeconds(1));

        var exception = await TUnitAssert.That(action).Throws<AssertionException>();
        await TUnitAssert.That(exception!.Message).Contains("Times.[0]");
    }

    [Test]
    public async Task Without_IgnoringType_The_Comparer_Decides_For_Collection_Items()
    {
        var comparer = new RecordingComparer<DateTime>((_, _) => false);
        var actual = new Timeline { Times = [Noon] };
        var expected = new Timeline { Times = [Noon] };

        var action = async () => await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .Using(comparer);

        var exception = await TUnitAssert.That(action).Throws<AssertionException>();
        await TUnitAssert.That(exception!.Message).Contains("Times.[0]");
        await TUnitAssert.That(comparer.CallCount).IsEqualTo(1);
    }

    // ---------------------------------------------------------------------------------------
    // Where the declared type is object, or a collection declares no element type, the runtime
    // type resolves the comparer when both sides share it.
    // ---------------------------------------------------------------------------------------

    [Test]
    public async Task WithTolerance_Reaches_The_Items_Of_A_List_Held_In_An_Object_Member()
    {
        var actual = new Envelope { Meta = new List<DateTime> { Noon } };
        var expected = new Envelope { Meta = new List<DateTime> { Noon.AddMilliseconds(250) } };

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .WithTolerance(TimeSpan.FromSeconds(1));
    }

    [Test]
    public async Task WithTolerance_Reaches_A_DateTime_Held_In_An_Object_Member()
    {
        var actual = new Envelope { Meta = Noon };
        var expected = new Envelope { Meta = Noon.AddMilliseconds(250) };

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .WithTolerance(TimeSpan.FromSeconds(1));
    }

    [Test]
    public async Task WithTolerance_Reaches_The_Values_Of_A_Dictionary_Of_Objects()
    {
        var actual = new Payload { Fields = new Dictionary<string, object> { ["at"] = Noon, ["by"] = "alice" } };
        var expected = new Payload { Fields = new Dictionary<string, object> { ["at"] = Noon.AddMilliseconds(250), ["by"] = "alice" } };

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .WithTolerance(TimeSpan.FromSeconds(1));
    }

    [Test]
    public async Task WithTolerance_Reaches_The_Items_Of_A_Non_Generic_Enumerable_Member()
    {
        var actual = new Ledger { Entries = new ArrayList { Noon } };
        var expected = new Ledger { Entries = new ArrayList { Noon.AddMilliseconds(250) } };

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .WithTolerance(TimeSpan.FromSeconds(1));
    }

    [Test]
    public async Task WithTolerance_Still_Fails_An_Object_Typed_Item_Outside_The_Tolerance()
    {
        var actual = new Envelope { Meta = new List<object> { "first", Noon } };
        var expected = new Envelope { Meta = new List<object> { "first", Noon.AddMinutes(5) } };

        var action = async () => await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .WithTolerance(TimeSpan.FromSeconds(1));

        var exception = await TUnitAssert.That(action).Throws<AssertionException>();
        await TUnitAssert.That(exception!.Message).Contains("Meta.[1]");
    }

    [Test]
    public async Task An_Object_Typed_Item_Of_Another_Type_On_Each_Side_Falls_Through_To_The_Ordinary_Comparison()
    {
        // Mixed runtime types: no comparer is chosen, so nothing is cast to the wrong type and the
        // mismatch is reported as before.
        var actual = new Envelope { Meta = new List<object> { Noon } };
        var expected = new Envelope { Meta = new List<object> { new DateTimeOffset(Noon) } };

        var action = async () => await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .WithTolerance(TimeSpan.FromDays(3650));

        var exception = await TUnitAssert.That(action).Throws<AssertionException>();
        await TUnitAssert.That(exception!.Message).Contains("Meta.[0]");
    }

    [Test]
    public async Task Without_A_Comparer_An_Object_Typed_List_Of_DateTimes_Is_Compared_By_Equals()
    {
        var actual = new Envelope { Meta = new List<DateTime> { Noon } };
        var expected = new Envelope { Meta = new List<DateTime> { Noon.AddMilliseconds(250) } };

        var action = async () => await TUnitAssert.That(actual).IsEquivalentTo(expected);

        var exception = await TUnitAssert.That(action).Throws<AssertionException>();
        await TUnitAssert.That(exception!.Message).Contains("Meta.[0]");
    }

    [Test]
    public async Task Without_A_Comparer_An_Equal_Object_Typed_List_Of_DateTimes_Passes()
    {
        var actual = new Envelope { Meta = new List<DateTime> { Noon } };
        var expected = new Envelope { Meta = new List<DateTime> { Noon } };

        await TUnitAssert.That(actual).IsEquivalentTo(expected);
    }

    // ---------------------------------------------------------------------------------------
    // A nullable struct collection has the element type of its underlying type.
    // ---------------------------------------------------------------------------------------

    [Test]
    public async Task WithTolerance_Reaches_The_Items_Of_A_Nullable_ImmutableArray()
    {
        var actual = new Stamps { Values = ImmutableArray.Create(Noon) };
        var expected = new Stamps { Values = ImmutableArray.Create(Noon.AddMilliseconds(250)) };

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .WithTolerance(TimeSpan.FromSeconds(1));
    }

    [Test]
    public async Task A_Nullable_ImmutableArray_Outside_The_Tolerance_Still_Fails()
    {
        var actual = new Stamps { Values = ImmutableArray.Create(Noon) };
        var expected = new Stamps { Values = ImmutableArray.Create(Noon.AddMinutes(5)) };

        var action = async () => await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .WithTolerance(TimeSpan.FromSeconds(1));

        var exception = await TUnitAssert.That(action).Throws<AssertionException>();
        await TUnitAssert.That(exception!.Message).Contains("Values.[0]");
    }

    [Test]
    public async Task A_Null_Nullable_ImmutableArray_On_One_Side_Still_Fails()
    {
        var actual = new Stamps { Values = null };
        var expected = new Stamps { Values = ImmutableArray.Create(Noon) };

        var action = async () => await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .WithTolerance(TimeSpan.FromSeconds(1));

        await TUnitAssert.That(action).Throws<AssertionException>();
    }

    private static Report BuildReport(DateTime at) => new()
    {
        Name = "quarterly",
        GeneratedAt = at,
        ApprovedAt = at.AddHours(1),
        Entry = new AuditEntry { Action = "created", OccurredAt = at },
        History =
        [
            new AuditEntry { Action = "drafted", OccurredAt = at.AddMinutes(-10) },
            new AuditEntry { Action = "reviewed", OccurredAt = at.AddMinutes(-5) }
        ],
        Milestones = new Dictionary<string, DateTime>
        {
            ["opened"] = at.AddDays(-1),
            ["closed"] = at.AddDays(1)
        },
        Deadlines = [at.AddDays(2), at.AddDays(3)],
        Rounds =
        [
            [at.AddMinutes(1), at.AddMinutes(2)],
            [at.AddMinutes(3)]
        ]
    };

    private record Report
    {
        public string Name { get; init; } = string.Empty;
        public DateTime GeneratedAt { get; init; }
        public DateTime? ApprovedAt { get; init; }
        public AuditEntry Entry { get; init; } = new();
        public List<AuditEntry> History { get; init; } = [];
        public Dictionary<string, DateTime> Milestones { get; init; } = new();
        public List<DateTime> Deadlines { get; init; } = [];
        public List<List<DateTime>> Rounds { get; init; } = [];
    }

    private record AuditEntry
    {
        public string Action { get; init; } = string.Empty;
        public DateTime OccurredAt { get; init; }
    }

    private class Snapshot
    {
        public string Name { get; init; } = string.Empty;
        public DateTime TakenAt { get; init; }
    }

    private class Node
    {
        public string Name { get; init; } = string.Empty;
        public DateTime StampedAt { get; init; }
        public Node? Next { get; set; }
    }

    private class Batch
    {
        public string Label { get; init; } = string.Empty;
        public List<Reading> Readings { get; init; } = [];
    }

    private class Reading
    {
        public string Sensor { get; init; } = string.Empty;
        public double Value { get; init; }
    }

    private class Invoice
    {
        public string Reference { get; init; } = string.Empty;
        public Money? Total { get; init; }
    }

    private class Money
    {
        public decimal Amount { get; init; }
        public string Currency { get; init; } = string.Empty;

        /// <summary>
        /// Reading this means the walk descended into <see cref="Money"/> rather than handing it
        /// to the registered comparer.
        /// </summary>
        public string Receipt => throw new InvalidOperationException("The walk descended into Money.");
    }

    private sealed class MoneyComparer : IEqualityComparer<Money>
    {
        public static readonly MoneyComparer Instance = new();

        public bool Equals(Money? x, Money? y) => x!.Amount == y!.Amount && x.Currency == y.Currency;

        public int GetHashCode(Money obj) => obj.Amount.GetHashCode();
    }

    private sealed class ApproximateDoubleComparer : IEqualityComparer<double>
    {
        private readonly double _tolerance;

        public ApproximateDoubleComparer(double tolerance) => _tolerance = tolerance;

        public bool Equals(double x, double y) => Math.Abs(x - y) <= _tolerance;

        public int GetHashCode(double obj) => 0;
    }

    /// <summary>
    /// Counts calls and refuses a null, so a test can prove both that a comparer ran and that it
    /// was never handed a value the caller should have rejected first.
    /// </summary>
    private sealed class RecordingComparer<T> : IEqualityComparer<T>
    {
        private readonly Func<T, T, bool> _equals;
        private int _callCount;

        public RecordingComparer(Func<T, T, bool> equals) => _equals = equals;

        public int CallCount => _callCount;

        public bool Equals(T? x, T? y)
        {
            Interlocked.Increment(ref _callCount);

            if (x is null || y is null)
            {
                throw new InvalidOperationException("The comparer was handed a null it did not ask for.");
            }

            return _equals(x, y);
        }

        public int GetHashCode(T obj) => 0;
    }

    private class Animal
    {
        public string Name { get; init; } = string.Empty;
    }

    private sealed class Dog : Animal
    {
        public string Breed { get; init; } = string.Empty;
    }

    private class Pen
    {
        public Animal Occupant { get; init; } = new();
    }

    private interface IIdentifier
    {
        string Value { get; }
    }

    private sealed class Slug : IIdentifier
    {
        public string Value { get; init; } = string.Empty;
        public string Debug { get; init; } = string.Empty;
    }

    private class Document
    {
        public IIdentifier Id { get; init; } = new Slug();
    }

    private class Window
    {
        public string Name { get; init; } = string.Empty;
        public DateTime? ClosesAt { get; init; }
    }

    private class Measurement
    {
        public int Value { get; init; }
        public string Note { get; init; } = string.Empty;
    }

    private class Pair
    {
        public Measurement? First { get; init; }
        public Measurement? Second { get; init; }
    }

    private sealed class Unstable
    {
        private int _reads;
        private int _enumerations;

        // A method, so that the walk does not compare it.
        public int GetReads() => _reads;

        public int Next => ++_reads;

        public IEnumerable<int> Sequence
        {
            get
            {
                yield return ++_enumerations;
            }
        }
    }

    private sealed class Endless
    {
        public Endless Next => new();
    }

    private class Shelter
    {
        public IEnumerable<Animal> Residents { get; init; } = [];
    }

    private class Kennel
    {
        public IReadOnlyList<Animal> Occupants { get; init; } = [];
    }

    private class Timeline
    {
        public List<DateTime> Times { get; init; } = [];
    }

    private class Envelope
    {
        public object? Meta { get; init; }
    }

    private class Payload
    {
        public Dictionary<string, object> Fields { get; init; } = new();
    }

    private class Ledger
    {
        public IEnumerable Entries { get; init; } = new ArrayList();
    }

    private class Stamps
    {
        public ImmutableArray<DateTime>? Values { get; init; }
    }
}
