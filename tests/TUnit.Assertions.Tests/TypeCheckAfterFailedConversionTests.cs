namespace TUnit.Assertions.Tests;

/// <summary>
/// A type check or message check chained after a failed <c>IsTypeOf&lt;T&gt;()</c> or <c>IsAssignableTo&lt;T&gt;()</c>
/// (after <c>.Or</c>) has no converted value to check. It fails with the failed conversion; it does not check the exception of that
/// conversion as it checks an exception that a delegate threw.
/// </summary>
public class TypeCheckAfterFailedConversionTests
{
    private const string NotAssignableToString =
        "but the value could not be converted: Value is of type Int32, not assignable to String";

    private const string NotString = "but the value could not be converted: Value is of type Int32, not String";

    [Test]
    public async Task IsAssignableTo_After_A_Failed_IsAssignableTo_Does_Not_Pass_On_The_Cast_Exception()
    {
        var exception = await Assert.That(async () =>
                await Assert.That((object) 5).IsAssignableTo<string>().Or.IsAssignableTo<Exception>())
            .Throws<AssertionException>();

        await Assert.That(exception!.Message).Contains(NotAssignableToString);
    }

    [Test]
    public async Task IsAssignableTo_After_A_Failed_IsTypeOf_Does_Not_Pass_On_The_Cast_Exception()
    {
        var exception = await Assert.That(async () =>
                await Assert.That((object) 5).IsTypeOf<string>().Or.IsAssignableTo<Exception>())
            .Throws<AssertionException>();

        await Assert.That(exception!.Message).Contains(NotString);
    }

    [Test]
    public async Task IsAssignableFrom_After_A_Failed_IsAssignableTo_Does_Not_Pass_On_The_Cast_Exception()
    {
        var exception = await Assert.That(async () =>
                await Assert.That((object) 5).IsAssignableTo<string>().Or.IsAssignableFrom<InvalidCastException>())
            .Throws<AssertionException>();

        await Assert.That(exception!.Message).Contains(NotAssignableToString);
    }

    [Test]
    public async Task IsNotAssignableFrom_After_A_Failed_IsTypeOf_Does_Not_Pass_On_The_Cast_Exception()
    {
        var exception = await Assert.That(async () =>
                await Assert.That((object) 5).IsTypeOf<string>().Or.IsNotAssignableFrom<string>())
            .Throws<AssertionException>();

        await Assert.That(exception!.Message).Contains(NotString);
    }

    [Test]
    public async Task IsNotAssignableTo_After_A_Failed_IsAssignableTo_Fails_With_The_Failed_Conversion()
    {
        var exception = await Assert.That(async () =>
                await Assert.That((object) "a").IsAssignableTo<int>().Or.IsNotAssignableTo<int>())
            .Throws<AssertionException>();

        await Assert.That(exception!.Message)
            .Contains("but the value could not be converted: Value is of type String, not assignable to Int32");
    }

    [Test]
    public async Task IsAssignableTo_After_A_Failed_IsAssignableTo_Reports_The_Failed_Conversion_Not_The_Cast_Exception()
    {
        // Int32 is IComparable, so the second check fails only because there is no converted value to check.
        var exception = await Assert.That(async () =>
                await Assert.That((object) 5).IsAssignableTo<string>().Or.IsAssignableTo<IComparable>())
            .Throws<AssertionException>();

        await Assert.That(exception!.Message).Contains(NotAssignableToString);
        await Assert.That(exception.Message).DoesNotContain("InvalidCastException");
    }

    [Test]
    public async Task IsNotTypeOf_And_IsOfType_After_A_Failed_Conversion_Report_It()
    {
        var notTypeOf = await Assert.That(async () =>
                await Assert.That((object) 5).IsAssignableTo<string>().Or.IsNotTypeOf<int>())
            .Throws<AssertionException>();
        var ofType = await Assert.That(async () =>
                await Assert.That((object) 5).IsTypeOf<string>().Or.IsOfType(typeof(string)))
            .Throws<AssertionException>();

        await Assert.That(notTypeOf!.Message).Contains(NotAssignableToString);
        await Assert.That(ofType!.Message).Contains(NotString);
    }

    [Test]
    public async Task IsTypeOf_After_A_Failed_IsAssignableTo_Fails_With_The_Failed_Conversion()
    {
        var exception = await Assert.That(async () =>
                await Assert.That((object) 5).IsAssignableTo<string>().Or.IsTypeOf<int>())
            .Throws<AssertionException>();

        await Assert.That(exception!.Message).Contains("but Value is of type Int32, not assignable to String");
    }

    [Test]
    public async Task Message_Checks_After_A_Failed_Conversion_Do_Not_Pass_On_The_Message_Of_The_Cast_Exception()
    {
        var equalTo = await Assert.That(async () =>
                await Assert.That((object) 5).IsAssignableTo<string>().Or
                    .HasMessageEqualTo("Value is of type Int32, not assignable to String"))
            .Throws<AssertionException>();
        var startingWith = await Assert.That(async () =>
                await Assert.That((object) 5).IsTypeOf<string>().Or.HasMessageStartingWith("Value is"))
            .Throws<AssertionException>();

        await Assert.That(equalTo!.Message).Contains(NotAssignableToString);
        await Assert.That(startingWith!.Message).Contains(NotString);
    }

    [Test]
    public async Task Message_Checks_On_A_Thrown_InvalidCastException_Still_Check_Its_Message()
    {
        static string ThrowInvalidCast() => throw new InvalidCastException("boom");

        await Assert.That(ThrowInvalidCast).IsTypeOf<string>().Or.HasMessageEqualTo("boom");
        await Assert.That(ThrowInvalidCast).IsAssignableTo<string>().Or.HasMessageStartingWith("bo");
    }

    [Test]
    public async Task Inside_Assert_Multiple_Each_Chain_Fails_Once()
    {
        var exception = await Assert.That(async () =>
        {
            using (Assert.Multiple())
            {
                await Assert.That((object) 5).IsAssignableTo<string>().Or.IsAssignableTo<Exception>();
                await Assert.That((object) 5).IsTypeOf<string>().Or.IsAssignableTo<Exception>();
            }
        }).Throws<AssertionException>();

        var collected = await Assert.That(exception!.InnerException).IsTypeOf<AggregateException>();
        await Assert.That(collected!.InnerExceptions).Count().IsEqualTo(2);
        await Assert.That(collected.InnerExceptions[0].Message).Contains(NotAssignableToString);
        await Assert.That(collected.InnerExceptions[1].Message).Contains(NotString);
    }

    [Test]
    public async Task A_Thrown_Exception_Is_Still_The_Value_A_Type_Check_Checks()
    {
        static void ThrowArgument() => throw new ArgumentException("boom");
        static void ThrowInvalidCast() => throw new InvalidCastException("boom");

        await Assert.That(ThrowArgument).IsAssignableTo<ArgumentException>();
        await Assert.That(ThrowArgument).IsAssignableFrom<ArgumentException>();
        await Assert.That(ThrowArgument).IsNotAssignableTo<InvalidCastException>();
        await Assert.That(ThrowInvalidCast).IsAssignableTo<InvalidCastException>();
        await Assert.That(ThrowArgument).ThrowsExactly<ArgumentException>().And.IsAssignableTo<Exception>();
    }

    [Test]
    public async Task A_Thrown_Exception_After_A_Type_Check_Is_Still_The_Value_A_Type_Check_Checks()
    {
        // The delegate threw, so IsTypeOf<string>() did not convert anything: its mapping passed the exception on.
        static void ThrowArgument() => throw new ArgumentException("boom");

        await Assert.That(ThrowArgument).IsTypeOf<string>().Or.IsAssignableTo<ArgumentException>();
        await Assert.That(ThrowArgument).IsAssignableTo<string>().Or.IsAssignableTo<ArgumentException>();
    }

    [Test]
    public async Task A_Null_Value_After_A_Failed_IsAssignableTo_Is_Still_Null()
    {
        object? value = null;

        // IsAssignableTo fails on null, but null is a value of these types, so what follows Or checks it.
        await Assert.That(value).IsAssignableTo<string>().Or.IsNull();
        await Assert.That(value).IsAssignableTo<int?>().Or.IsNull();
        await Assert.That(value).IsAssignableTo<Version>().Or.IsEqualTo(null);

        await Assert.That(async () => await Assert.That(value).IsAssignableTo<string>())
            .Throws<AssertionException>()
            .And.HasMessageContaining("but value was null");
    }

    [Test]
    public async Task A_Value_That_Is_Not_Assignable_Is_Not_The_Default_Of_The_Type()
    {
        object? none = null;

        var notNull = await Assert.That(async () =>
                await Assert.That((object) 5).IsAssignableTo<string>().Or.IsNull())
            .Throws<AssertionException>();
        var notZero = await Assert.That(async () =>
                await Assert.That(none).IsAssignableTo<int>().Or.IsEqualTo(0))
            .Throws<AssertionException>();

        await Assert.That(notNull!.Message).Contains("threw");
        await Assert.That(notZero!.Message).Contains("threw");
    }

    [Test]
    public async Task Type_Checks_On_A_Value_That_Converts_Are_Unchanged()
    {
        var assignable = await Assert.That((object) 5).IsAssignableTo<int>();

        await Assert.That(assignable).IsEqualTo(5);
        await Assert.That((object) 5).IsTypeOf<int>().Or.IsAssignableTo<string>();
        await Assert.That((object) 5).IsTypeOf<int>().And.IsAssignableTo<IComparable>();
        await Assert.That((object) 5).IsAssignableTo<IComparable>().And.IsNotAssignableTo<string>();
    }
}
