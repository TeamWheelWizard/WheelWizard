using WheelWizard.Shared.MessageTranslations;

namespace WheelWizard.Recomp.Domain;

/// <summary>
/// A single line of the NDJSON stream that the recomp setup executable writes when run with <c>--progress-json</c>.
/// </summary>
public abstract record RecompSetupEvent;

/// <summary>
/// <c>{"type":"progress","stage":"...","message":"...","percent":0-100}</c>
/// The percent is monotonic and stays below 100 until the result line arrives.
/// </summary>
public sealed record RecompSetupProgressEvent(string Stage, string Message, int Percent) : RecompSetupEvent;

/// <summary>
/// The terminal line of the stream, guaranteed exactly once on every exit path:
/// <c>{"type":"result","success":true,"version":"...","installDir":"..."}</c> or
/// <c>{"type":"result","success":false,"error":"..."}</c>, optionally with a stable <c>"code"</c>.
/// </summary>
public sealed record RecompSetupResultEvent(bool Success, string? Version, string? InstallDir, string? Error, string? Code = null)
    : RecompSetupEvent
{
    /// <summary>The installed toolkit is missing or modified; only the release's setup repairs it.</summary>
    public const string ToolkitIntegrityCode = "toolkit-integrity";

    /// <summary>The selected disc image could not be read; retrying with the same file fails the same way.</summary>
    public const string DamagedDiscImageCode = "damaged-disc-image";

    public bool NeedsReleaseSetup => !Success && Code == ToolkitIntegrityCode;

    public OperationError ToError()
    {
        if (string.IsNullOrWhiteSpace(Error))
            return Fail("The recomp installer reported a failure.");
        if (
            Error.StartsWith("Mario Kart Wii is still running (", StringComparison.Ordinal)
            || Error.StartsWith("Disc assets are still in use.", StringComparison.Ordinal)
        )
            return Fail(Error, MessageTranslation.Warning_RecompInstallationBusy);
        if (Code == "app-control-blocked")
            return Fail(Error, MessageTranslation.Warning_RecompBlockedByAppControl);
        // Keep the setup's exact drive and GiB totals when its preflight already explains the shortage.
        if (Code == "disk-full" && !RecompSetupHostAcquirer.IsSetupSpaceWarning(Error))
            return Fail(Error, MessageTranslation.Warning_NotEnoughDiskSpace);
        if (Code == DamagedDiscImageCode)
            return Fail(Error, MessageTranslation.Warning_RecompDamagedDisc);

        // The setup host owns the list of supported releases.
        var unsupportedDisc =
            (
                Error.StartsWith("This build supports Mario Kart Wii ", StringComparison.Ordinal)
                && Error.Contains(". The selected image is ", StringComparison.Ordinal)
            )
            || (
                Error.StartsWith("This disc is '", StringComparison.Ordinal)
                && Error.Contains("', which is not a supported Mario Kart Wii release (", StringComparison.Ordinal)
            )
            || (
                Error.StartsWith("The disc is ", StringComparison.Ordinal)
                && Error.Contains(" but its game data does not match the supported clean revision", StringComparison.Ordinal)
            )
            // Older Linux setups word the same rejection like this.
            || (
                Error.Contains(" sha256 mismatch: expected ", StringComparison.Ordinal)
                && Error.Contains("This disc revision does not match what this project's manifest is pinned to.", StringComparison.Ordinal)
            );

        return unsupportedDisc ? Fail(Error, MessageTranslation.Warning_RecompUnsupportedDisc) : Fail(Error);
    }
}

/// <summary>
/// The <c>{"type":"products",...}</c> line emitted by <c>--check-products</c>. It is the authoritative
/// answer about whether the installed products still match their compile inputs and cached payload.
/// </summary>
public sealed record RecompProductsEvent(
    string? SetupVersion,
    string? InstallDir,
    bool RebuildRequired,
    RecompProductStatus Base,
    RecompProductStatus RetroRewind,
    bool ProtocolValid = true
) : RecompSetupEvent
{
    /// <summary>
    /// Whether the report calls for any repair action. Product-level state is included so a malformed
    /// or newer report can never be mistaken for a clean installation merely because
    /// <see cref="RebuildRequired"/> was absent or false.
    /// </summary>
    public bool ActionRequired => !ProtocolValid || RebuildRequired || Base.ActionRequired || RetroRewind.ActionRequired;

    /// <summary>Whether either product is in a state that must not be launched.</summary>
    public bool IsBlocked => !ProtocolValid || Base.IsBlocked || RetroRewind.IsBlocked;
}

/// <summary>The product statuses of the v1 contract. Anything else is <see cref="Unknown"/>.</summary>
public enum RecompProductState
{
    Unknown,
    Absent,
    Current,
    ToolkitChanged,
    CodePulChanged,
    CompileInputsChanged,
    PayloadChanged,
    InputsMissing,
    Blocked,
    Broken,
}

public sealed record RecompProductStatus(RecompProductState State, string Detail, bool ProtocolValid = true)
{
    public static RecompProductStatus Unknown { get; } =
        new(RecompProductState.Unknown, "The setup did not report product status.", ProtocolValid: false);

    public bool IsCurrent => ProtocolValid && State == RecompProductState.Current;
    public bool ActionRequired => !ProtocolValid || State is not (RecompProductState.Absent or RecompProductState.Current);

    public bool RequiresCompile =>
        ProtocolValid
        && State is RecompProductState.ToolkitChanged or RecompProductState.CodePulChanged or RecompProductState.CompileInputsChanged;

    public bool IsBlocked =>
        !ProtocolValid
        || State
            is RecompProductState.Unknown
                or RecompProductState.InputsMissing
                or RecompProductState.Blocked
                or RecompProductState.Broken;

    public static RecompProductState ParseState(string? status) =>
        (status ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "absent" => RecompProductState.Absent,
            "current" => RecompProductState.Current,
            "toolkit-changed" => RecompProductState.ToolkitChanged,
            "code-pul-changed" => RecompProductState.CodePulChanged,
            "compile-inputs-changed" => RecompProductState.CompileInputsChanged,
            "payload-changed" => RecompProductState.PayloadChanged,
            "inputs-missing" => RecompProductState.InputsMissing,
            "blocked" => RecompProductState.Blocked,
            "broken" => RecompProductState.Broken,
            _ => RecompProductState.Unknown,
        };
}
