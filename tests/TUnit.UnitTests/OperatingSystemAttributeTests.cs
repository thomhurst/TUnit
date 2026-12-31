using System.Runtime.InteropServices;
using TUnit.Assertions.Extensions;
using TUnit.Core.Enums;

namespace TUnit.UnitTests;

public class OperatingSystemAttributeTests
{
    private static OS? CurrentOS =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? OS.Windows
        : RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? OS.Linux
        : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? OS.MacOS
        : null;

    private static OS OtherDesktopOSes(OS current) => (OS.Windows | OS.Linux | OS.MacOS) & ~current;

    [Test]
    public async Task RunOn_Current_OS_Does_Not_Skip()
    {
        Skip.When(CurrentOS is null, "Not running on Windows, Linux or macOS.");

        var skip = await new RunOnAttribute(CurrentOS!.Value).ShouldSkip(null!);

        await Assert.That(skip).IsFalse();
    }

    [Test]
    public async Task RunOn_Other_OSes_Skips()
    {
        Skip.When(CurrentOS is null, "Not running on Windows, Linux or macOS.");

        var skip = await new RunOnAttribute(OtherDesktopOSes(CurrentOS!.Value)).ShouldSkip(null!);

        await Assert.That(skip).IsTrue();
    }

    [Test]
    public async Task ExcludeOn_Current_OS_Skips()
    {
        Skip.When(CurrentOS is null, "Not running on Windows, Linux or macOS.");

        var skip = await new ExcludeOnAttribute(CurrentOS!.Value).ShouldSkip(null!);

        await Assert.That(skip).IsTrue();
    }

    [Test]
    public async Task ExcludeOn_Other_OSes_Does_Not_Skip()
    {
        Skip.When(CurrentOS is null, "Not running on Windows, Linux or macOS.");

        var skip = await new ExcludeOnAttribute(OtherDesktopOSes(CurrentOS!.Value)).ShouldSkip(null!);

        await Assert.That(skip).IsFalse();
    }

    [Test]
    [Arguments(OS.Android, "ANDROID")]
    [Arguments(OS.iOS, "IOS")]
    [Arguments(OS.tvOS, "TVOS")]
    [Arguments(OS.MacCatalyst, "MACCATALYST")]
    public async Task Mobile_Flags_Match_Only_Their_Platform(OS flag, string name)
    {
        var matches = RuntimeInformation.IsOSPlatform(OSPlatform.Create(name))
            && (flag != OS.iOS || !OperatingSystem.IsMacCatalyst());

        await Assert.That(await new RunOnAttribute(flag).ShouldSkip(null!)).IsEqualTo(!matches);
        await Assert.That(await new ExcludeOnAttribute(flag).ShouldSkip(null!)).IsEqualTo(matches);
    }

    [Test]
    public async Task Mobile_Flags_Combine_Without_Overlapping_Desktop_Or_Browser()
    {
        var mobile = OS.Android | OS.iOS | OS.tvOS | OS.MacCatalyst;
        var desktop = OS.Windows | OS.Linux | OS.MacOS;
        await Assert.That((int)mobile).IsEqualTo(240);
        await Assert.That((int)(mobile & (desktop | OS.Browser))).IsEqualTo(0);
        var matches = OperatingSystem.IsAndroid() || OperatingSystem.IsIOS()
            || OperatingSystem.IsTvOS() || OperatingSystem.IsMacCatalyst();
        await Assert.That(await new RunOnAttribute(mobile).ShouldSkip(null!)).IsEqualTo(!matches);
        await Assert.That(await new ExcludeOnAttribute(mobile).ShouldSkip(null!)).IsEqualTo(matches);
    }

    [Test]
    public async Task Legacy_MacOs_Uses_The_Same_Flag()
    {
#pragma warning disable CS0618 // Verify compatibility with 1.x callers.
        var legacy = OS.MacOs;
#pragma warning restore CS0618
        await Assert.That(legacy).IsEqualTo(OS.MacOS);
        await Assert.That((int)legacy).IsEqualTo(4);
    }
}
