using TUnit.Core.Enums;

namespace TUnit.Core;

/// <summary>
/// Attribute that excludes a test from running on specific operating systems.
/// </summary>
/// <param name="OperatingSystem">
/// Defines the operating systems on which the test should not run.
/// </param>
/// <remarks>
/// <para>
/// The <see cref="ExcludeOnAttribute"/> is used to specify that a test should not run on certain operating systems.
/// Tests with this attribute will be skipped on operating systems that match the specified criteria.
/// </para>
/// <para>
/// You can specify multiple operating systems by combining the <see cref="OS"/> enum values with the bitwise OR operator.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// // Skip on Windows
/// [Test, ExcludeOn(OS.Windows)]
/// public void NonWindowsOnlyTest()
/// {
///     // This test will run on Linux and macOS, but not on Windows
/// }
///
/// // Skip on both Windows and Linux
/// [Test, ExcludeOn(OS.Windows | OS.Linux)]
/// public void NonWindowsAndNonLinuxTest()
/// {
///     // This test will run on macOS and other non-Windows, non-Linux platforms
/// }
///
/// // Skip on desktop platforms and browsers
/// [Test, ExcludeOn(OS.Windows | OS.Linux | OS.MacOS | OS.Browser)]
/// public void SkipDesktopAndBrowserTest()
/// {
///     // This test will skip desktop platforms and browsers
/// }
/// </code>
/// </example>
/// <seealso cref="SkipAttribute"/>
/// <seealso cref="RunOnAttribute"/>
/// <seealso cref="OS"/>
public sealed class ExcludeOnAttribute(OS OperatingSystem) : SkipAttribute($"This test is excluded on the following operating systems: `{OperatingSystem}`.")
{
    /// <inheritdoc />
    public override Task<bool> ShouldSkip(TestRegisteredContext context)
        => Task.FromResult(OperatingSystem.MatchesCurrentPlatform());
}
