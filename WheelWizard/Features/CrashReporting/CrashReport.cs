namespace WheelWizard.CrashReporting;

public enum CrashReportSource
{
    /// <summary>The WiiCompiled game process crashed.</summary>
    WiiCompiled,

    /// <summary>Retro Rewind crashed in Dolphin and Pulsar wrote a new <c>Crash.pul</c>.</summary>
    Dolphin,

    /// <summary>A WiiCompiled install or update failed.</summary>
    Setup,

    /// <summary>The user reported a problem that is not a crash, from "Report a problem".</summary>
    Problem,
}

/// <summary>What a "Report a problem" report is about. The slug is the report's reason, which the intake checks.</summary>
public enum ProblemCategory
{
    VrBr,
    Miis,
    Friends,
    Mods,
    Launching,
    Other,
}

public static class ProblemCategories
{
    public static string Slug(this ProblemCategory category) =>
        category switch
        {
            ProblemCategory.VrBr => "vr_br",
            ProblemCategory.Miis => "miis",
            ProblemCategory.Friends => "friends",
            ProblemCategory.Mods => "mods",
            ProblemCategory.Launching => "launching",
            _ => "other",
        };
}

/// <summary>Which onboarding install failed. The slug is the report's reason.</summary>
public enum OnboardingFailure
{
    Dolphin,
    RetroRewind,
    WiiCompiled,
}

public static class OnboardingFailures
{
    public static string Slug(this OnboardingFailure failure) =>
        failure switch
        {
            OnboardingFailure.Dolphin => "onboarding_dolphin",
            OnboardingFailure.RetroRewind => "onboarding_retro_rewind",
            _ => "onboarding_wiicompiled",
        };
}

/// <summary>One file of a crash report. Text files are sent as UTF-8, binary files (Crash.pul) as base64.</summary>
public sealed record CrashReportFile(string Name, byte[] Content, bool IsBinary);

public enum PatchStatus
{
    Unknown,
    Disabled,
    None,
    Present,
    Indexed,
}

/// <summary>Everything one crash report sends. Only diagnostic text and Crash.pul, never memory dumps or save data.</summary>
public sealed record CrashReport(
    CrashReportSource Source,
    string Reason,
    string Category,
    string? Details,
    string? LocalFolderPath,
    IReadOnlyList<CrashReportFile> Files,
    PatchStatus Patches = PatchStatus.Unknown,
    string? Contact = null
);

/// <summary>
/// The WiiCompiled run folders that existed before a launch; only a folder that is not in here can hold its crash.
/// When the folders could not be listed, <see cref="IsAvailable"/> is false: then every folder would look new, so no
/// crash is attributed to the launch at all.
/// </summary>
public sealed record WiiCompiledRunSnapshot(
    IReadOnlySet<string> RunFolders,
    bool IsAvailable = true,
    PatchStatus Patches = PatchStatus.Unknown,
    string? PatchesFolder = null
)
{
    /// <summary>No run folders yet, e.g. before the first run ever.</summary>
    public static WiiCompiledRunSnapshot Empty { get; } = new(new HashSet<string>());

    /// <summary>Listing the run folders failed, so it is unknown which ones are new.</summary>
    public static WiiCompiledRunSnapshot Unavailable { get; } = new(new HashSet<string>(), IsAvailable: false);
}
