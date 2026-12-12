namespace WheelWizard.CrashReporting;

public enum CrashReportSource
{
    /// <summary>The WiiCompiled game process crashed.</summary>
    WiiCompiled,

    /// <summary>Retro Rewind crashed in Dolphin and Pulsar wrote a new <c>Crash.pul</c>.</summary>
    Dolphin,

    /// <summary>A WiiCompiled install or update failed.</summary>
    Setup,
}

/// <summary>One file of a crash report. Text files are sent as UTF-8, binary files (Crash.pul) as base64.</summary>
public sealed record CrashReportFile(string Name, byte[] Content, bool IsBinary);

/// <summary>Everything one crash report sends. Only diagnostic text and Crash.pul, never memory dumps or save data.</summary>
public sealed record CrashReport(
    CrashReportSource Source,
    string Reason,
    string Category,
    string? Details,
    string? LocalFolderPath,
    IReadOnlyList<CrashReportFile> Files
);

/// <summary>The WiiCompiled run folders that existed before a launch; only a folder that is not in here can hold its crash.</summary>
public sealed record WiiCompiledRunSnapshot(IReadOnlySet<string> RunFolders)
{
    public static WiiCompiledRunSnapshot Empty { get; } = new(new HashSet<string>());
}
