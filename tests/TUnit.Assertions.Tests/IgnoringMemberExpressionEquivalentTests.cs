using System.Linq.Expressions;

namespace TUnit.Assertions.Tests;

public class IgnoringMemberExpressionEquivalentTests
{
    private static readonly Guid CorrelationId = Guid.Parse("8d0c9c1e-2f3a-4b5c-9d6e-7f8091a2b3c4");

    [Test]
    public async Task Single_Member_Is_Ignored()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();
        expected.Id = 99;

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .IgnoringMember(x => x.Id);
    }

    [Test]
    public async Task Member_Outside_The_Selector_Is_Still_Compared()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();
        expected.Id = 99;
        expected.Name = "Gadget";

        var exception = await TUnitAssert.That(async () =>
                await TUnitAssert.That(actual)
                    .IsEquivalentTo(expected)
                    .IgnoringMember(x => x.Id))
            .Throws<TUnitAssertionException>();

        await TUnitAssert.That(exception!.Message).Contains("Property Name did not match");
    }

    [Test]
    public async Task Nested_Member_Path_Is_Ignored()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();
        expected.Order.Customer.CreatedAt = new DateTime(2030, 12, 31);

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .IgnoringMember(x => x.Order.Customer.CreatedAt);
    }

    [Test]
    public async Task Selectors_Chain_And_Mix_With_The_String_And_Type_Overloads()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();
        expected.Id = 99;
        expected.Amount = 1234.56m;
        expected.Order.Customer.CreatedAt = new DateTime(2030, 12, 31);
        expected.Audit.ModifiedBy = "someone else";

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .IgnoringMember(x => x.Order.Customer.CreatedAt)
            .IgnoringMember(x => x.Audit.ModifiedBy)
            .IgnoringMember("Id")
            .IgnoringType<decimal>();
    }

    [Test]
    public async Task Value_Type_Member_Is_Ignored()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();
        expected.Amount = 1234.56m;

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .IgnoringMember(x => x.Amount);
    }

    [Test]
    public async Task Boxing_Conversion_Does_Not_Reach_The_Member_Path()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();
        expected.Amount = 1234.56m;

        // Selecting a value type as object makes the compiler wrap the member access in a
        // Convert node; the resolver has to see through it to produce "Amount".
        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .IgnoringMember<object>(x => x.Amount);
    }

    [Test]
    public async Task Nullable_Member_Is_Ignored()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();
        expected.DeletedAt = new DateTime(2030, 12, 31);

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .IgnoringMember(x => x.DeletedAt);
    }

    [Test]
    public async Task Reading_A_Nullable_Member_Through_Value_Ignores_That_Member()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();
        expected.DeletedAt = new DateTime(2030, 12, 31);

        // The comparison never sees Nullable<DateTime>: a boxed one arrives as a DateTime, which
        // it compares as a value rather than descending into. So no path it tests ends in
        // ".Value", and resolving this selector to "DeletedAt.Value" would exclude nothing while
        // looking like it excluded the member. The two entities differ only in DeletedAt, so this
        // assertion fails if the exclusion does nothing.
        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .IgnoringMember(x => x.DeletedAt!.Value);
    }

    [Test]
    public async Task Negated_Reading_A_Nullable_Member_Through_Value_Ignores_That_Member()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();
        expected.DeletedAt = new DateTime(2030, 12, 31);

        // DeletedAt is the only difference, so excluding it leaves the two equivalent and the
        // negated assertion has to fail. An exclusion that silently did nothing would leave the
        // difference in place and let this pass - the fail-open case this overload exists to
        // remove.
        var exception = await TUnitAssert.That(async () =>
                await TUnitAssert.That(actual)
                    .IsNotEquivalentTo(expected)
                    .IgnoringMember(x => x.DeletedAt!.Value))
            .Throws<TUnitAssertionException>();

        await TUnitAssert.That(exception).IsNotNull();
    }

    [Test]
    public async Task Reading_A_Nullable_Member_Through_HasValue_Is_Rejected()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();

        var exception = await TUnitAssert.That(async () =>
                await TUnitAssert.That(actual)
                    .IsEquivalentTo(expected)
                    .IgnoringMember(x => x.DeletedAt.HasValue))
            .Throws<ArgumentException>();

        await TUnitAssert.That(exception!.Message).Contains("Nullable<T>.HasValue");
        await TUnitAssert.That(exception.ParamName).IsEqualTo("selector");
    }

    [Test]
    public async Task Negated_Reading_A_Nullable_Member_Through_HasValue_Is_Rejected()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();

        var exception = await TUnitAssert.That(async () =>
                await TUnitAssert.That(actual)
                    .IsNotEquivalentTo(expected)
                    .IgnoringMember(x => x.DeletedAt.HasValue))
            .Throws<ArgumentException>();

        await TUnitAssert.That(exception!.Message).Contains("Nullable<T>.HasValue");
        await TUnitAssert.That(exception.ParamName).IsEqualTo("selector");
    }

    [Test]
    public async Task Member_Read_Through_A_User_Defined_Conversion_Is_Rejected()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();

        // ((EntityView)x).Id is EntityView's Id, not the asserted entity's. Resolving it to "Id"
        // would exclude a member of a different object that happens to share the name.
        var exception = await TUnitAssert.That(async () =>
                await TUnitAssert.That(actual)
                    .IsEquivalentTo(expected)
                    .IgnoringMember(x => ((EntityView)x).Id))
            .Throws<ArgumentException>();

        await TUnitAssert.That(exception!.ParamName).IsEqualTo("selector");
    }

    [Test]
    public async Task Member_Read_Through_A_Reference_Conversion_Is_Ignored()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();
        expected.Name = "Gadget";

        // A cast to an interface the entity implements leaves the object alone, so the member
        // read through it is the entity's own.
        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .IgnoringMember(x => ((IHasName)x).Name);
    }

    [Test]
    public async Task A_User_Defined_Conversion_Of_The_Selected_Value_Does_Not_Reach_The_Member_Path()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();
        expected.Id = 99;

        // int to decimal is a conversion operator, and it converts the value the selector has
        // already read rather than the object it read from, so the path is still "Id".
        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .IgnoringMember<decimal>(x => x.Id);
    }

    [Test]
    public async Task Lifting_A_Member_To_Nullable_Does_Not_Reach_The_Member_Path()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();
        expected.Order.Customer.CreatedAt = new DateTime(2030, 12, 31);

        // DateTime lifted to DateTime? is another Convert node around the member access.
        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .IgnoringMember<DateTime?>(x => x.Order.Customer.CreatedAt);
    }

    [Test]
    public async Task Member_Reached_Through_A_Field_Is_Ignored()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();
        expected.Audit.CorrelationId = Guid.Parse("00000000-0000-0000-0000-0000000000ff");

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .IgnoringMember(x => x.Audit.CorrelationId);
    }

    [Test]
    public async Task Selector_Works_With_Partial_Equivalency()
    {
        var actual = CreateEntity();
        var expected = new EntitySubset
        {
            Name = "Widget",
            Id = 99
        };

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .WithPartialEquivalency()
            .IgnoringMember(x => x.Id);
    }

    [Test]
    public async Task Selector_Is_Written_To_The_Assertion_Expression()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();
        expected.Name = "Gadget";

        var exception = await TUnitAssert.That(async () =>
                await TUnitAssert.That(actual)
                    .IsEquivalentTo(expected)
                    .IgnoringMember(x => x.Order.Customer.CreatedAt))
            .Throws<TUnitAssertionException>();

        await TUnitAssert.That(exception!.Message)
            .Contains(".IgnoringMember(x => x.Order.Customer.CreatedAt)");
    }

    [Test]
    public async Task Method_Call_Is_Rejected()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();

        var exception = await TUnitAssert.That(async () =>
                await TUnitAssert.That(actual)
                    .IsEquivalentTo(expected)
                    .IgnoringMember(x => x.Describe()))
            .Throws<ArgumentException>();

        await TUnitAssert.That(exception!.Message)
            .Contains("The member selector 'x => x.Describe()' is not a chain of property or field accesses.");
        await TUnitAssert.That(exception.Message)
            .Contains("Only member access is supported, for example x => x.Order.Customer.CreatedAt.");
        await TUnitAssert.That(exception.Message)
            .Contains("Pass the path to IgnoringMember(string) when it cannot be written that way.");
        await TUnitAssert.That(exception.ParamName).IsEqualTo("selector");
    }

    [Test]
    public async Task Indexer_Is_Rejected()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();

        var exception = await TUnitAssert.That(async () =>
                await TUnitAssert.That(actual)
                    .IsEquivalentTo(expected)
                    .IgnoringMember(x => x.Tags[0]))
            .Throws<ArgumentException>();

        await TUnitAssert.That(exception!.Message)
            .Contains("is not a chain of property or field accesses.");
        await TUnitAssert.That(exception.Message)
            .Contains("Pass the path to IgnoringMember(string) when it cannot be written that way.");
    }

    [Test]
    public async Task Selector_That_Reads_No_Member_Is_Rejected()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();

        var exception = await TUnitAssert.That(async () =>
                await TUnitAssert.That(actual)
                    .IsEquivalentTo(expected)
                    .IgnoringMember(x => x))
            .Throws<ArgumentException>();

        await TUnitAssert.That(exception!.Message)
            .Contains("The member selector 'x => x' is not a chain of property or field accesses.");
    }

    [Test]
    public async Task Selector_Rooted_Outside_Its_Parameter_Is_Rejected()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();
        var captured = CreateEntity();

        var exception = await TUnitAssert.That(async () =>
                await TUnitAssert.That(actual)
                    .IsEquivalentTo(expected)
                    .IgnoringMember(x => captured.Name))
            .Throws<ArgumentException>();

        await TUnitAssert.That(exception!.Message)
            .Contains("is not a chain of property or field accesses.");
    }

    [Test]
    public async Task Negated_Assertion_Passes_While_The_Only_Difference_Is_Still_Compared()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();
        expected.Id = 99;

        await TUnitAssert.That(actual)
            .IsNotEquivalentTo(expected)
            .IgnoringMember(x => x.Name);
    }

    [Test]
    public async Task Negated_Assertion_Fails_Once_The_Only_Difference_Is_Ignored()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();
        expected.Id = 99;

        // Without the exclusion the objects differ, so the negated assertion passes. Ignoring the
        // one member they differ on makes them equivalent, which has to flip the result.
        var exception = await TUnitAssert.That(async () =>
                await TUnitAssert.That(actual)
                    .IsNotEquivalentTo(expected)
                    .IgnoringMember(x => x.Id))
            .Throws<TUnitAssertionException>();

        await TUnitAssert.That(exception!.Message).Contains("objects are equivalent but should not be");
    }

    [Test]
    public async Task Negated_Assertion_Fails_Once_The_Only_Nested_Difference_Is_Ignored()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();
        expected.Order.Customer.CreatedAt = new DateTime(2030, 12, 31);

        var exception = await TUnitAssert.That(async () =>
                await TUnitAssert.That(actual)
                    .IsNotEquivalentTo(expected)
                    .IgnoringMember(x => x.Order.Customer.CreatedAt))
            .Throws<TUnitAssertionException>();

        await TUnitAssert.That(exception!.Message).Contains("objects are equivalent but should not be");
    }

    [Test]
    public async Task Negated_Selector_Chains_And_Mixes_With_The_String_And_Type_Overloads()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();
        expected.Id = 99;
        expected.Amount = 1234.56m;
        expected.Order.Customer.CreatedAt = new DateTime(2030, 12, 31);
        expected.Audit.ModifiedBy = "someone else";

        // Every member the two differ on is excluded one way or another, so they are equivalent
        // and the negated assertion must fail.
        var exception = await TUnitAssert.That(async () =>
                await TUnitAssert.That(actual)
                    .IsNotEquivalentTo(expected)
                    .IgnoringMember(x => x.Order.Customer.CreatedAt)
                    .IgnoringMember(x => x.Audit.ModifiedBy)
                    .IgnoringMember("Id")
                    .IgnoringType<decimal>())
            .Throws<TUnitAssertionException>();

        await TUnitAssert.That(exception!.Message).Contains("objects are equivalent but should not be");
    }

    [Test]
    public async Task Negated_Selector_Works_With_Partial_Equivalency()
    {
        var actual = CreateEntity();
        var expected = new EntitySubset
        {
            Name = "Widget",
            Id = 99
        };

        // Partially equivalent once Id is excluded, so the negated assertion fails.
        var exception = await TUnitAssert.That(async () =>
                await TUnitAssert.That(actual)
                    .IsNotEquivalentTo(expected)
                    .WithPartialEquivalency()
                    .IgnoringMember(x => x.Id))
            .Throws<TUnitAssertionException>();

        await TUnitAssert.That(exception!.Message).Contains("objects are equivalent but should not be");
    }

    [Test]
    public async Task Negated_Boxing_Conversion_Does_Not_Reach_The_Member_Path()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();
        expected.Amount = 1234.56m;

        var exception = await TUnitAssert.That(async () =>
                await TUnitAssert.That(actual)
                    .IsNotEquivalentTo(expected)
                    .IgnoringMember<object>(x => x.Amount))
            .Throws<TUnitAssertionException>();

        await TUnitAssert.That(exception!.Message).Contains("objects are equivalent but should not be");
    }

    [Test]
    public async Task Negated_Selector_Is_Written_To_The_Assertion_Expression()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();
        expected.Id = 99;

        var exception = await TUnitAssert.That(async () =>
                await TUnitAssert.That(actual)
                    .IsNotEquivalentTo(expected)
                    .IgnoringMember(x => x.Id))
            .Throws<TUnitAssertionException>();

        await TUnitAssert.That(exception!.Message).Contains(".IgnoringMember(x => x.Id)");
    }

    [Test]
    public async Task Negated_Method_Call_Is_Rejected()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();

        var exception = await TUnitAssert.That(async () =>
                await TUnitAssert.That(actual)
                    .IsNotEquivalentTo(expected)
                    .IgnoringMember(x => x.Describe()))
            .Throws<ArgumentException>();

        await TUnitAssert.That(exception!.Message)
            .Contains("The member selector 'x => x.Describe()' is not a chain of property or field accesses.");
        await TUnitAssert.That(exception.ParamName).IsEqualTo("selector");
    }

    [Test]
    public async Task Negated_Selector_That_Reads_No_Member_Is_Rejected()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();

        var exception = await TUnitAssert.That(async () =>
                await TUnitAssert.That(actual)
                    .IsNotEquivalentTo(expected)
                    .IgnoringMember(x => x))
            .Throws<ArgumentException>();

        await TUnitAssert.That(exception!.Message)
            .Contains("The member selector 'x => x' is not a chain of property or field accesses.");
    }

    private static Entity CreateEntity() => new()
    {
        Id = 1,
        Name = "Widget",
        Amount = 9.99m,
        DeletedAt = null,
        Order = new OrderInfo
        {
            Reference = "ORD-1",
            Customer = new CustomerInfo
            {
                Name = "Ada",
                CreatedAt = new DateTime(2024, 1, 1)
            }
        },
        Audit = new AuditInfo
        {
            CorrelationId = CorrelationId,
            ModifiedBy = "ada"
        },
        Tags = ["red", "blue"]
    };

    public interface IHasName
    {
        string? Name { get; }
    }

    public class EntityView
    {
        public int Id { get; set; }

        public static explicit operator EntityView(Entity entity) => new() { Id = entity.Id };
    }

    public class Entity : IHasName
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public decimal Amount { get; set; }
        public DateTime? DeletedAt { get; set; }
        public OrderInfo Order { get; set; } = new();
        public List<string> Tags { get; set; } = [];

        public AuditInfo Audit = new();

        public string Describe() => Name ?? string.Empty;
    }

    public class OrderInfo
    {
        public string Reference { get; set; } = string.Empty;
        public CustomerInfo Customer { get; set; } = new();
    }

    public class CustomerInfo
    {
        public string Name { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
    }

    public class AuditInfo
    {
        public string ModifiedBy { get; set; } = string.Empty;

        public Guid CorrelationId;
    }

    public class EntitySubset
    {
        public int Id { get; set; }
        public string? Name { get; set; }
    }

    public class EntityWithExplicitName : IHasName
    {
        public int Id { get; set; }

        string? IHasName.Name => "explicit";
    }

    public class EntityWithBothNames : IHasName
    {
        public int Id { get; set; }
        public string? Name { get; set; }

        string? IHasName.Name => "explicit";
    }

    /// <summary>
    /// The comparison only reads public members, so no path corresponds to an explicit interface
    /// implementation: accepting the selector would add a path that excludes nothing, which is the
    /// fail-open behaviour the expression overload exists to remove.
    /// </summary>
    [Test]
    public async Task Member_Read_Through_An_Explicitly_Implemented_Interface_Is_Rejected()
    {
        var actual = new EntityWithExplicitName { Id = 1 };
        var expected = new EntityWithExplicitName { Id = 1 };

        var exception = await TUnitAssert.That(async () =>
                await TUnitAssert.That(actual)
                    .IsEquivalentTo(expected)
                    .IgnoringMember(x => ((IHasName)x).Name))
            .Throws<ArgumentException>();

        await TUnitAssert.That(exception!.Message).Contains("implements explicitly");
        await TUnitAssert.That(exception.ParamName).IsEqualTo("selector");
    }

    /// <summary>
    /// The sharper half of the same mistake: when an unrelated public member shares the name, the
    /// selector reads the explicit implementation but the path would exclude the public member.
    /// </summary>
    [Test]
    public async Task An_Interface_Cast_Does_Not_Exclude_An_Unrelated_Public_Member_Of_The_Same_Name()
    {
        var actual = new EntityWithBothNames { Id = 1, Name = "a" };
        var expected = new EntityWithBothNames { Id = 1, Name = "b" };

        await TUnitAssert.That(async () =>
                await TUnitAssert.That(actual)
                    .IsEquivalentTo(expected)
                    .IgnoringMember(x => ((IHasName)x).Name))
            .Throws<ArgumentException>();

        // Named directly, the public member is excluded as always.
        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .IgnoringMember(x => x.Name);
    }

    [Test]
    public async Task Member_Read_Through_An_As_Cast_Is_Ignored()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();
        expected.Name = "Gadget";

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .IgnoringMember(x => (x as IHasName)!.Name);
    }

    [Test]
    public async Task An_As_Cast_Of_The_Selected_Value_Does_Not_Reach_The_Member_Path()
    {
        var actual = CreateEntity();
        var expected = CreateEntity();
        expected.Name = "Gadget";

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .IgnoringMember(x => x.Name as object);
    }

    [Test]
    public async Task Member_Read_Through_An_As_Cast_To_An_Explicitly_Implemented_Interface_Is_Rejected()
    {
        var actual = new EntityWithBothNames { Id = 1, Name = "a" };
        var expected = new EntityWithBothNames { Id = 1, Name = "b" };

        var exception = await TUnitAssert.That(async () =>
                await TUnitAssert.That(actual)
                    .IsEquivalentTo(expected)
                    .IgnoringMember(x => (x as IHasName)!.Name))
            .Throws<ArgumentException>();

        await TUnitAssert.That(exception!.Message).Contains("reads 'Name' through an interface");
        await TUnitAssert.That(exception.Message).Contains("implements explicitly");
        await TUnitAssert.That(exception.ParamName).IsEqualTo("selector");
    }

    /// <summary>
    /// A type implementing IHasContent&lt;string&gt; converts to IHasContent&lt;object&gt; through variance,
    /// without declaring that interface. The explicit-implementation guard must not mistake that for
    /// an explicit implementation.
    /// </summary>
    [Test]
    public async Task Member_Read_Through_A_Variant_Interface_Is_Ignored()
    {
        var actual = new StringHolder { Id = 1, Content = "a" };
        var expected = new StringHolder { Id = 1, Content = "b" };

        await TUnitAssert.That(actual)
            .IsEquivalentTo(expected)
            .IgnoringMember(x => ((IHasContent<object>)x).Content);
    }

    /// <summary>
    /// An array has no interface map for its generic collection interfaces, so this used to
    /// surface the reflection error instead of naming the selector.
    /// </summary>
    [Test]
    public async Task Array_Member_Read_Through_A_Collection_Interface_Is_Rejected_With_Guidance()
    {
        var actual = new Collections();
        var expected = new Collections();

        var exception = await TUnitAssert.That(async () =>
                await TUnitAssert.That(actual)
                    .IsEquivalentTo(expected)
                    .IgnoringMember(x => ((ICollection<int>)x.Numbers).Count))
            .Throws<ArgumentException>();

        await TUnitAssert.That(exception!.Message).Contains("The member selector");
        await TUnitAssert.That(exception.Message).Contains("walks by index");
        await TUnitAssert.That(exception.ParamName).IsEqualTo("selector");
    }

    [Test]
    public async Task Member_Of_A_String_Is_Rejected()
    {
        var exception = await GetRejection(x => x.Name!.Length);

        await TUnitAssert.That(exception.Message).Contains("reads 'Length' from 'x.Name'");
        await TUnitAssert.That(exception.Message).Contains("compares as a single value");
        await TUnitAssert.That(exception.Message).Contains("Select 'x.Name' itself to ignore it.");
        await TUnitAssert.That(exception.ParamName).IsEqualTo("selector");
    }

    [Test]
    public async Task Member_Beneath_The_Value_Of_A_Nullable_Is_Rejected()
    {
        var exception = await GetRejection(x => x.DeletedAt!.Value.Year);

        await TUnitAssert.That(exception.Message).Contains("reads 'Year' from 'x.DeletedAt.Value'");
        await TUnitAssert.That(exception.Message).Contains("compares as a single value");
    }

    [Test]
    public async Task The_Rejection_Names_The_Outermost_Member_The_Comparison_Tests()
    {
        // Selecting x.Order.Customer.CreatedAt.Date instead would only be rejected again.
        var exception = await GetRejection(x => x.Order.Customer.CreatedAt.Date.Year);

        await TUnitAssert.That(exception.Message).Contains("Select 'x.Order.Customer.CreatedAt' itself to ignore it.");
    }

    [Test]
    public async Task Member_Of_A_Collection_Is_Rejected()
    {
        var exception = await GetRejection(x => x.Tags.Count);

        await TUnitAssert.That(exception.Message).Contains("reads 'Count' from 'x.Tags'");
        await TUnitAssert.That(exception.Message).Contains("walks by index");
        await TUnitAssert.That(exception.Message).Contains("IgnoringMember(string)");
        await TUnitAssert.That(exception.ParamName).IsEqualTo("selector");
    }

    [Test]
    public async Task Negated_Member_Of_A_Collection_Is_Rejected()
    {
        var exception = await TUnitAssert.That(async () =>
                await TUnitAssert.That(CreateEntity())
                    .IsNotEquivalentTo(CreateEntity())
                    .IgnoringMember(x => x.Tags.Count))
            .Throws<ArgumentException>();

        await TUnitAssert.That(exception!.Message).Contains("walks by index");
    }

    [Test]
    public async Task Member_Read_Through_A_Cast_To_Or_From_A_Value_Or_Collection_Is_Rejected()
    {
        var actual = new Collections();
        var expected = new Collections();

        // The cast is what reveals the string in the first, and what hides the list in the second.
        var toString = await TUnitAssert.That(async () =>
                await TUnitAssert.That(actual)
                    .IsEquivalentTo(expected)
                    .IgnoringMember(x => ((string)x.Boxed).Length))
            .Throws<ArgumentException>();
        var fromList = await TUnitAssert.That(async () =>
                await TUnitAssert.That(actual)
                    .IsEquivalentTo(expected)
                    .IgnoringMember(x => ((IHasName)x.Named).Name))
            .Throws<ArgumentException>();

        await TUnitAssert.That(toString!.Message).Contains("compares as a single value");
        await TUnitAssert.That(fromList!.Message).Contains("walks by index");
    }

    [Test]
    public async Task Member_Of_A_Method_Result_Is_Still_Rejected_As_Not_A_Member_Chain()
    {
        // Advising to select 'x.Describe()' instead would lead straight to the next rejection.
        var exception = await GetRejection(x => x.Describe().Length);

        await TUnitAssert.That(exception.Message).Contains("is not a chain of property or field accesses.");
    }

    private static async Task<ArgumentException> GetRejection<TMember>(Expression<Func<Entity, TMember>> selector)
    {
        var exception = await TUnitAssert.That(async () =>
                await TUnitAssert.That(CreateEntity())
                    .IsEquivalentTo(CreateEntity())
                    .IgnoringMember(selector))
            .Throws<ArgumentException>();

        return exception!;
    }

    public interface IHasContent<out T>
    {
        T Content { get; }
    }

    public class StringHolder : IHasContent<string>
    {
        public int Id { get; set; }
        public string Content { get; set; } = string.Empty;
    }

    public class NamedList : List<int>, IHasName
    {
        public string? Name { get; set; }
    }

    public class Collections
    {
        public int[] Numbers { get; set; } = [1, 2];
        public object Boxed { get; set; } = "boxed";
        public NamedList Named { get; set; } = [];
    }
}
