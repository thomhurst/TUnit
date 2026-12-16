namespace TUnit.Assertions.Tests;

/// <summary>
/// <c>ContainsKey(key).And.Value</c>: when <c>ContainsKey</c> fails inside <c>Assert.Multiple</c>, the check after
/// <c>.Value</c> is skipped, so the missing key is reported once.
/// </summary>
public class DictionaryValueAfterFailedContainsKeyTests
{
    [Test]
    public async Task Missing_Key_Is_Reported_Once()
    {
        var dictionary = new Dictionary<string, int>();

        var exception = await CaptureMultipleFailureAsync(
            async () => await Assert.That(dictionary).ContainsKey("k").And.Value.IsEqualTo(0));

        await Assert.That(exception.Message).Contains("to contain key k");
        await Assert.That(exception.Message).DoesNotContain("KeyNotFoundException");
        await Assert.That(exception.Message).DoesNotContain("to be 0");
    }

    [Test]
    public async Task Null_Dictionary_Is_Reported_Once()
    {
        Dictionary<string, int>? dictionary = null;

        var exception = await CaptureMultipleFailureAsync(
            async () => await Assert.That(dictionary).ContainsKey("k").And.Value.IsEqualTo(0));

        await Assert.That(exception.Message).DoesNotContain("InvalidOperationException");
        await Assert.That(exception.Message).DoesNotContain("to be 0");
    }

    [Test]
    public async Task Missing_Key_In_A_Mutable_Dictionary_Is_Reported_Once()
    {
        IDictionary<string, int> dictionary = new Dictionary<string, int>();

        var exception = await CaptureMultipleFailureAsync(
            async () => await Assert.That(dictionary).ContainsKey("k").And.Value.IsEqualTo(0));

        await Assert.That(exception.Message).Contains("to contain key k");
        await Assert.That(exception.Message).DoesNotContain("KeyNotFoundException");
        await Assert.That(exception.Message).DoesNotContain("to be 0");
    }

    private static async Task<AssertionException> CaptureMultipleFailureAsync(Func<Task> assertion)
    {
        try
        {
            using (Assert.Multiple())
            {
                await assertion();
            }
        }
        catch (AssertionException exception)
        {
            return exception;
        }

        throw new InvalidOperationException("Assert.Multiple did not fail.");
    }
}
