using System.Runtime.InteropServices;

namespace WheelWizard.Recomp;

/// <summary>
/// Which platforms the WiiCompiled integration runs on, and which setup asset each of them downloads.
/// Windows drives <c>WiiCompiled-Setup.exe</c> through the v1 command-line contract. Linux drives the
/// AppImage through its own subcommand interface (see <see cref="RecompLinuxInstallService"/>), and macOS
/// drives the self-extracting <c>.run</c> with that same interface. Every other platform is unsupported, so
/// <c>ISettingsManager.IsRecompModeActive()</c> is false elsewhere and nothing recomp-related is ever
/// registered or shown.
/// </summary>
public static class RecompPlatform
{
    private static readonly System.IO.Abstractions.IPath NativePath = new Testably.Abstractions.RealFileSystem().Path;

    /// <summary>
    /// Whether this is a Linux build on an architecture the recomp publishes an AppImage for. The AppImage
    /// is always run unpacked (see <see cref="RecompProcessRunner"/>), so this holds inside a Flatpak
    /// sandbox too: the AppImage then installs into the sandbox's own XDG data directory.
    /// </summary>
    public static bool IsLinux { get; } = OperatingSystem.IsLinux() && LinuxReleaseAssetName(RuntimeInformation.OSArchitecture) is not null;

    /// <summary>
    /// Whether this is a macOS build. macOS downloads <see cref="MacReleaseAssetName"/>, a self-extracting
    /// setup for both architectures that speaks the same subcommand interface as the Linux AppImage.
    /// </summary>
    public static bool IsMacOS { get; } = OperatingSystem.IsMacOS();

    /// <summary>Whether this platform drives the setup through its subcommand interface (Linux and macOS).</summary>
    public static bool UsesSubcommandSetup => IsLinux || IsMacOS;

    public static bool IsSupported => (OperatingSystem.IsWindows() && !IsWindowsTooOld) || UsesSubcommandSetup;

    /// <summary>The oldest Windows the setup runs on, Windows 10 version 1903. It refuses anything older.</summary>
    public static readonly Version MinimumWindowsVersion = new(10, 0, 18362);

    /// <summary>
    /// Whether this is a Windows the setup refuses to run on. WiiCompiled is then unsupported here, but unlike on
    /// other platforms the settings and the onboarding still show it, to say why it cannot be used.
    /// </summary>
    public static bool IsWindowsTooOld { get; } = OperatingSystem.IsWindows() && IsTooOldWindows(Environment.OSVersion.Version);

    public static bool IsTooOldWindows(Version version) => version < MinimumWindowsVersion;

    /// <summary>The macOS release asset, fixed by the recomp's packaging workflow. It is also the installed host's name.</summary>
    public const string MacReleaseAssetName = "WiiCompiled-Setup-macos.run";

    /// <summary>The name of the installed host copy inside Wheel Wizard's recomp install directory.</summary>
    public static string SetupFileName =>
        IsLinux ? "WiiCompiled-Setup.AppImage"
        : IsMacOS ? MacReleaseAssetName
        : RecompSetupCommandBuilder.SetupFileName;

    /// <summary>The release asset to download on this machine.</summary>
    public static string ReleaseAssetName => IsLinux ? LinuxReleaseAssetName(RuntimeInformation.OSArchitecture)! : SetupFileName;

    /// <summary>
    /// The AppImage the recomp publishes for a Linux architecture, or <see langword="null"/> when it
    /// publishes none. The names are fixed by the recomp's packaging workflow.
    /// </summary>
    public static string? LinuxReleaseAssetName(Architecture architecture) =>
        architecture switch
        {
            Architecture.X64 => "WiiCompiled-Setup-x86_64.AppImage",
            Architecture.Arm64 => "WiiCompiled-Setup-aarch64.AppImage",
            _ => null,
        };

    /// <summary>The file name a downloaded release is cached under; the tag keeps releases apart.</summary>
    public static string CachedSetupFileName(string tagName)
    {
        var sanitized = new string(tagName.Select(character => char.IsLetterOrDigit(character) ? character : '-').ToArray());
        return $"WiiCompiled-Setup-{sanitized}{NativePath.GetExtension(SetupFileName)}";
    }

    /// <summary>The pattern that matches every cached setup of this platform, for pruning superseded ones.</summary>
    public static string CachedSetupSearchPattern => $"WiiCompiled-Setup-*{NativePath.GetExtension(SetupFileName)}";
}
