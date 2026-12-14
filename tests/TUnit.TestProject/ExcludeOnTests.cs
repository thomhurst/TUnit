namespace TUnit.TestProject;

using System.Runtime.InteropServices;
using TUnit.Core.Enums;

public class ExcludeOnTests
{
    [Test]
    [ExcludeOn(OS.Windows)]
    public async Task ExcludeOnWindowsOnlyTest()
    {
        await Assert.That(RuntimeInformation.IsOSPlatform(OSPlatform.Windows)).IsFalse();
    }

    [Test]
    [ExcludeOn(OS.Windows | OS.Linux | OS.MacOS | OS.Browser | OS.Android | OS.iOS | OS.tvOS | OS.MacCatalyst)]
    public void ExcludeOnAllPlatformsTest()
    {
        Assert.Fail("This message should never be seen.");
    }
}
