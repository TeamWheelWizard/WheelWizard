namespace WheelWizard.CrashReporting;

/// <summary>The crash dialog: the green "Upload crash log" button, "Create issue" and OK.</summary>
public interface ICrashReportDialog
{
    /// <summary>Shows a game crash (WiiCompiled or Dolphin) and waits until the user closes it.</summary>
    Task ShowCrashAsync(CrashReport report);

    /// <summary>Shows a failed WiiCompiled install or update with the same report options.</summary>
    void ShowSetupError(OperationError error, CrashReport report);

    /// <summary>"Report a problem": asks what went wrong, uploads it with the setup details and thanks the user.</summary>
    Task ShowProblemReportAsync();
}
