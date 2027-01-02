using System.Diagnostics.CodeAnalysis;
namespace TUnit.Assertions.Tests.Assertions.Delegates;

public partial class Throws
{
    public class WithParameterName
    {
        [Test]
        public async Task Fails_For_Different_Parameter_Name()
        {
            var paramName1 = "foo";
            var paramName2 = "bar";
            var expectedMessage = $"""
                                  Expected to throw exactly ArgumentException
                                  {"\t"}and ArgumentException to have parameter name "bar"
                                  but ArgumentException parameter name was "foo"

                                  at Assert.That(action).ThrowsExactly<ArgumentException>().And.WithParameterName(paramName2)
                                  """.NormalizeLineEndings();
            ArgumentException exception = new(string.Empty, paramName1);
            Action action = () => throw exception;

            var sut = async ()
                => await Assert.That(action).ThrowsExactly<ArgumentException>().And.WithParameterName(paramName2);

            var thrownException = await Assert.That(sut).ThrowsException();
            await Assert.That(thrownException.Message.NormalizeLineEndings()).IsEqualTo(expectedMessage);
        }

        [Test]
        [UnconditionalSuppressMessage("Trimming", "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code", Justification = "<Pending>")]
        public async Task Returns_Exception_When_Awaited()
        {
            var matchingParamName = "foo";
            ArgumentException exception = new(string.Empty, matchingParamName);
            Action action = () => throw exception;

            var result = await Assert.That(action).Throws<ArgumentException>().And.WithParameterName(matchingParamName);

            await Assert.That(result).IsSameReferenceAs(exception);
        }

        [Test]
        public async Task Succeed_For_Matching_Parameter_Name()
        {
            var matchingParamName = "foo";
            ArgumentException exception = new(string.Empty, matchingParamName);
            Action action = () => throw exception;

            var sut = async ()
                => await Assert.That(action).Throws<ArgumentException>().And.WithParameterName(matchingParamName);

            await Assert.That(sut).ThrowsNothing();
        }
    }
}
