using TUnit.Assertions.Extensions;

namespace TUnit.Assertions.Tests;

/// <summary>
/// Tests for string assertions that accept null values (IsNullOrEmpty, IsNullOrWhiteSpace)
/// </summary>
public class StringNullabilityAssertionTests
{
    [Test]
    public async Task IsNullOrEmpty_WithNullString_Passes()
    {
        string? nullString = null;
        await Assert.That(nullString).IsNullOrEmpty();
    }

    [Test]
    public async Task IsNullOrEmpty_WithEmptyString_Passes()
    {
        var emptyString = "";
        await Assert.That(emptyString).IsNullOrEmpty();
    }

    [Test]
    public async Task IsNullOrEmpty_WithNonEmptyString_Fails()
    {
        var value = "Hello";
        await Assert.That(async () => await Assert.That(value).IsNullOrEmpty())
            .Throws<AssertionException>();
    }

    [Test]
    public async Task IsNullOrEmpty_WithWhitespace_Fails()
    {
        var value = " ";
        await Assert.That(async () => await Assert.That(value).IsNullOrEmpty())
            .Throws<AssertionException>();
    }

    [Test]
    public async Task IsNullOrWhiteSpace_WithNullString_Passes()
    {
        string? nullString = null;
        await Assert.That(nullString).IsNullOrWhiteSpace();
    }

    [Test]
    public async Task IsNullOrWhiteSpace_WithEmptyString_Passes()
    {
        var emptyString = "";
        await Assert.That(emptyString).IsNullOrWhiteSpace();
    }

    [Test]
    public async Task IsNullOrWhiteSpace_WithWhitespace_Passes()
    {
        var whitespace = "   ";
        await Assert.That(whitespace).IsNullOrWhiteSpace();
    }

    [Test]
    public async Task IsNullOrWhiteSpace_WithNonEmptyString_Fails()
    {
        var value = "Hello";
        await Assert.That(async () => await Assert.That(value).IsNullOrWhiteSpace())
            .Throws<AssertionException>();
    }

    [Test]
    public async Task IsNotNullOrEmpty_WithNullString_Fails()
    {
        string? nullString = null;
        await Assert.That(async () => await Assert.That(nullString).IsNotNullOrEmpty())
            .Throws<AssertionException>();
    }

    [Test]
    public async Task IsNotNullOrEmpty_WithEmptyString_Fails()
    {
        var emptyString = "";
        await Assert.That(async () => await Assert.That(emptyString).IsNotNullOrEmpty())
            .Throws<AssertionException>();
    }

    [Test]
    public async Task IsNullOrEmpty_Failure_Messages_Read_As_Sentences()
    {
        // [AssertionFrom] expectation messages omit the leading "to"; the generated assertion adds it.
        var value = "Foo";
        var emptyString = "";

        await Assert.That(async () => await Assert.That(value).IsNullOrEmpty())
            .Throws<AssertionException>()
            .And.WithMessageContaining("Expected to be null or empty");

        await Assert.That(async () => await Assert.That(emptyString).IsNotNullOrEmpty())
            .Throws<AssertionException>()
            .And.WithMessageContaining("Expected to not be null or empty");
    }

    [Test]
    public async Task IsNotNullOrEmpty_WithNonEmptyString_Passes()
    {
        var value = "Hello";
        await Assert.That(value).IsNotNullOrEmpty();
    }

    [Test]
    public async Task IsNotNullOrWhiteSpace_WithNullString_Fails()
    {
        string? nullString = null;
        await Assert.That(async () => await Assert.That(nullString).IsNotNullOrWhiteSpace())
            .Throws<AssertionException>();
    }

    [Test]
    public async Task IsNotNullOrWhiteSpace_WithEmptyString_Fails()
    {
        var emptyString = "";
        await Assert.That(async () => await Assert.That(emptyString).IsNotNullOrWhiteSpace())
            .Throws<AssertionException>();
    }

    [Test]
    public async Task IsNotNullOrWhiteSpace_WithWhitespace_Fails()
    {
        var whitespace = "   ";
        await Assert.That(async () => await Assert.That(whitespace).IsNotNullOrWhiteSpace())
            .Throws<AssertionException>();
    }

    [Test]
    public async Task IsNotNullOrWhiteSpace_WithNonEmptyString_Passes()
    {
        var value = "Hello";
        await Assert.That(value).IsNotNullOrWhiteSpace();
    }

    [Test]
    public async Task IsNotNullOrWhiteSpace_WithStringContainingWhitespace_Passes()
    {
        var value = "Hello World";
        await Assert.That(value).IsNotNullOrWhiteSpace();
    }
}
