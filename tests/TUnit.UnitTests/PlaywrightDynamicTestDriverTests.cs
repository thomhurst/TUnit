using TUnit.Core.Extensions;
using TUnit.Playwright;

#pragma warning disable WIP

namespace TUnit.UnitTests;

// No test class in this project derives from PlaywrightTest, so the session hook does not
// start the driver. A PlaywrightTest added with AddDynamicTest after the session started
// must still find the driver started by the time its test body runs.
public class PlaywrightDynamicTestDriverTests
{
    [Test]
    public async Task Dynamically_Added_PlaywrightTest_Starts_The_Driver()
    {
        await TestContext.Current!.AddDynamicTest(new DynamicTest<DynamicPlaywrightConsumer>
        {
            TestMethod = consumer => consumer.Driver_Is_Started(),
            Attributes = []
        });
    }

    // Not a test class: only used as the class of the dynamic test.
    public sealed class DynamicPlaywrightConsumer : PlaywrightTest
    {
        public async Task Driver_Is_Started()
        {
            await Assert.That(Playwright).IsNotNull();
            await Assert.That(BrowserType).IsNotNull();
        }
    }
}
