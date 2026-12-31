using System.Runtime.InteropServices;

namespace TUnit.Core.Enums;

/// <summary>
/// Represents operating systems that can be specified for test execution constraints.
/// </summary>
/// <remarks>
/// <para>
/// This enum is marked with the <see cref="FlagsAttribute"/>, which allows combining multiple operating systems
/// using bitwise operations when used with attributes like <see cref="RunOnAttribute"/>.
/// </para>
/// <para>
/// The primary use case is to restrict test execution to specific operating systems through
/// the <see cref="RunOnAttribute"/>.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// // Specify a test should run only on Windows
/// [RunOn(OS.Windows)]
/// 
/// // Specify a test should run on either Windows or Linux
/// [RunOn(OS.Windows | OS.Linux)]
/// 
/// // Specify a test should run on desktop platforms and browsers
/// [RunOn(OS.Windows | OS.Linux | OS.MacOS | OS.Browser)]
/// </code>
/// </example>
/// <seealso cref="RunOnAttribute"/>
[Flags]
public enum OS
{
    /// <summary>
    /// Represents the Linux operating system.
    /// </summary>
    /// <remarks>
    /// Tests with this flag will be executed on Linux platforms when used with <see cref="RunOnAttribute"/>.
    /// </remarks>
    Linux = 1,

    /// <summary>
    /// Represents the Windows operating system.
    /// </summary>
    /// <remarks>
    /// Tests with this flag will be executed on Windows platforms when used with <see cref="RunOnAttribute"/>.
    /// </remarks>
    Windows = 2,

    /// <summary>
    /// Represents the macOS operating system.
    /// </summary>
    /// <remarks>
    /// Tests with this flag will be executed on macOS platforms when used with <see cref="RunOnAttribute"/>.
    /// </remarks>
    MacOS = 4,

    /// <inheritdoc cref="MacOS"/>
    [Obsolete("Use OS.MacOS instead.")]
    MacOs = MacOS,

    /// <summary>
    /// Represents the Browser platform (WebAssembly).
    /// </summary>
    /// <remarks>
    /// Tests with this flag will be executed on Browser platforms when used with <see cref="RunOnAttribute"/>.
    /// </remarks>
    Browser = 8,

    /// <summary>Android, distinct from Linux.</summary>
    Android = 16,

    /// <summary>iOS, excluding Mac Catalyst.</summary>
    iOS = 32,

    /// <summary>tvOS.</summary>
    tvOS = 64,

    /// <summary>Mac Catalyst.</summary>
    MacCatalyst = 128
}

internal static class OperatingSystemExtensions
{
    internal static bool MatchesCurrentPlatform(this OS platforms)
    {
#if NET
        if (OperatingSystem.IsAndroid()) return platforms.HasFlag(OS.Android);
        // IsIOS also returns true for Mac Catalyst.
        if (OperatingSystem.IsMacCatalyst()) return platforms.HasFlag(OS.MacCatalyst);
        if (OperatingSystem.IsIOS()) return platforms.HasFlag(OS.iOS);
        if (OperatingSystem.IsTvOS()) return platforms.HasFlag(OS.tvOS);
        if (OperatingSystem.IsBrowser()) return platforms.HasFlag(OS.Browser);
#endif
        // Keep these checks available to .NET Framework tests running under Mono.
        return platforms.HasFlag(OS.Windows) && RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            || platforms.HasFlag(OS.Linux) && RuntimeInformation.IsOSPlatform(OSPlatform.Linux)
            || platforms.HasFlag(OS.MacOS) && RuntimeInformation.IsOSPlatform(OSPlatform.OSX);
    }
}
