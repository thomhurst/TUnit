using System.Diagnostics.CodeAnalysis;

namespace TUnit.Assertions.Tests.Assertions.Delegates;

public partial class Throws
{
    public class WithMessageMatchingTests
    {
        [Test]
        [Arguments("some message", "*me me*", true)]
        [Arguments("some message", "*ME ME*", false)]
        [Arguments("some message", "some?message", true)]
        [Arguments("some message", "some*message", true)]
        [Arguments("some message", "some me?age", false)]
        [Arguments("some message", "some me??age", true)]
        public async Task Defaults_To_Case_Sensitive_Wildcard_Pattern(
            string message, string pattern, bool expectMatch)
        {
            Exception exception = CreateCustomException(message);
            Action action = () => throw exception;

            var sut = async ()
                => await Assert.That(action).Throws<CustomException>().And.WithMessageMatching(pattern);

            if (expectMatch)
            {
                await Assert.That(sut).ThrowsNothing();
            }
            else
            {
                await Assert.That(sut).ThrowsException();
            }
        }

        [Test]
        public async Task Fails_For_Different_Messages()
        {
            var message1 = "foo";
            var message2 = "bar";
            var expectedMessage = $"""
                                  Expected to throw exactly CustomException
                                  {"\t"}and exception message to match pattern "bar"
                                  but exception message "foo" does not match pattern "bar"

                                  at Assert.That(action).ThrowsExactly<CustomException>().And.WithMessageMatching(message2)
                                  """.NormalizeLineEndings();
            Exception exception = CreateCustomException(message1);
            Action action = () => throw exception;

            var sut = async ()
                => await Assert.That(action).ThrowsExactly<CustomException>().And.WithMessageMatching(message2);

            var thrownException = await Assert.That(sut).ThrowsException();
            await Assert.That(thrownException.Message.NormalizeLineEndings()).IsEqualTo(expectedMessage);
        }

        [Test]
        [UnconditionalSuppressMessage("Trimming", "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code", Justification = "<Pending>")]
        public async Task Returns_Exception_When_Awaited()
        {
            var matchingMessage = "foo";
            Exception exception = CreateCustomException(matchingMessage);
            Action action = () => throw exception;

            var result = await Assert.That(action).Throws<CustomException>().And.WithMessageMatching(matchingMessage);

            await Assert.That(result).IsSameReferenceAs(exception);
        }

        [Test]
        public async Task Succeeds_For_Matching_Message()
        {
            var matchingMessage = "foo";
            Exception exception = CreateCustomException(matchingMessage);
            Action action = () => throw exception;

            var sut = async ()
                => await Assert.That(action).Throws<CustomException>().And.WithMessageMatching(matchingMessage);

            await Assert.That(sut).ThrowsNothing();
        }

        [Test]
        [Arguments("some message", "*me me*", true)]
        [Arguments("some message", "*ME ME*", true)]
        [Arguments("some message", "Some?message", true)]
        [Arguments("some message", "some*Message", true)]
        [Arguments("some message", "some me?agE", false)]
        [Arguments("some message", "some me??agE", true)]
        public async Task Supports_Case_Insensitive_Wildcard_Pattern(
            string message, string pattern, bool expectMatch)
        {
            var expectedExpression = "*Assert.That(action).ThrowsException().And.WithMessageMatching(*";
            Exception exception = CreateCustomException(message);
            Action action = () => throw exception;

            var sut = async ()
                => await Assert.That(action).ThrowsException()
                .And.WithMessageMatching(StringMatcher.AsWildcard(pattern).IgnoringCase());

            if (expectMatch)
            {
                await Assert.That(sut).ThrowsNothing();
            }
            else
            {
                await Assert.That(sut).ThrowsException().And.WithMessageMatching(expectedExpression);
            }
        }

        [Test]
        [Arguments("A 1st message", ".*", true)]
        [Arguments("A 1st message", "A \\d.*", true)]
        [Arguments("A 1st message", "a \\d.*", false)]
        [Arguments("A 1st message", "\\dst", true)]
        [Arguments("A 1st message", "^\\dst", false)]
        [Arguments("A 1st message", "s{2,}", true)]
        [Arguments("A 1st message", "s{3,}", false)]
        public async Task Supports_Regex_Pattern(
            string message, string pattern, bool expectMatch)
        {
            var expectedExpression = "*Assert.That(action).ThrowsException().And.WithMessageMatching(*";
            Exception exception = CreateCustomException(message);
            Action action = () => throw exception;

            var sut = async ()
                => await Assert.That(action).ThrowsException()
                .And.WithMessageMatching(StringMatcher.AsRegex(pattern));

            if (expectMatch)
            {
                await Assert.That(sut).ThrowsNothing();
            }
            else
            {
                await Assert.That(sut).ThrowsException().And.WithMessageMatching(expectedExpression);
            }
        }

        [Test]
        [Arguments("A 1st message", "a \\d.*", true)]
        [Arguments("A 1st message", "^\\dst", false)]
        public async Task Supports_Case_Insensitive_Regex_Pattern(
            string message, string pattern, bool expectMatch)
        {
            var expectedExpression = "*Assert.That(action).ThrowsException().And.WithMessageMatching(*";
            Exception exception = CreateCustomException(message);
            Action action = () => throw exception;

            var sut = async ()
                => await Assert.That(action).ThrowsException()
                .And.WithMessageMatching(StringMatcher.AsRegex(pattern).IgnoringCase());

            if (expectMatch)
            {
                await Assert.That(sut).ThrowsNothing();
            }
            else
            {
                await Assert.That(sut).ThrowsException().And.WithMessageMatching(expectedExpression);
            }
        }
    }
}
