using WheelWizard.Models.Enums;
using WheelWizard.Recomp;
using WheelWizard.Recomp.Domain;
using WheelWizard.Shared.MessageTranslations;

namespace WheelWizard.Test.Features.Recomp;

/// <summary>
/// A deliberately small smoke suite over the three contracts that break silently when the recomp is
/// updated: the command line we hand the setup executable, the report we read back, and the status
/// that report maps onto. Everything here is string in / value out, so it runs the same everywhere.
/// </summary>
public class RecompTests
{
    [Theory]
    [InlineData(
        "This build supports Mario Kart Wii PAL (RMCP01), NTSC-U (RMCE01). The selected image is RMCEA2 (Mario Kart Wii Deluxe Blue\r, NTSC-U)."
    )]
    [InlineData(
        "This disc is 'RMCEA2', which is not a supported Mario Kart Wii release (RMCP01, RMCE01). Only your own legally-owned copy of a supported game/region can be used."
    )]
    [InlineData(
        "The disc is RMCP01 but its game data does not match the supported clean revision: main.dol has SHA-256 abc (expected def). Patched or otherwise modified game code cannot be installed safely."
    )]
    [InlineData(
        "main.dol sha256 mismatch: expected def, got abc. This disc revision does not match what this project's manifest is pinned to."
    )]
    public void UnsupportedDisc_ShowsAWarning(string message)
    {
        var result = new RecompSetupResultEvent(false, null, null, message);

        Assert.Equal(MessageTranslation.Warning_RecompUnsupportedDisc, result.ToError().MessageTranslation);
    }

    [Fact]
    public void DamagedDisc_ShowsAWarning()
    {
        var result = new RecompSetupResultEvent(false, null, null, "The disc image is damaged or incomplete.", "damaged-disc-image");

        Assert.Equal(MessageTranslation.Warning_RecompDamagedDisc, result.ToError().MessageTranslation);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("This build supports Mario Kart Wii PAL (RMCP01). Failed to read disc header.")]
    [InlineData("This disc is 'RMCE01', but extraction failed.")]
    [InlineData("Local recompilation failed with exit code 1.")]
    public void OtherSetupFailures_StayReportable(string? message)
    {
        var error = new RecompSetupResultEvent(false, null, null, message).ToError();

        Assert.Null(error.MessageTranslation);
        Assert.Equal(string.IsNullOrWhiteSpace(message) ? "The recomp installer reported a failure." : message, error.Message);
    }

    [Theory]
    [InlineData("--silent", ".mkwc-operation-0123456789abcdef.lock", true)]
    [InlineData("--repair-products", ".mkwc-operation-0123456789abcdef.lock", true)]
    [InlineData("--check-products", ".mkwc-operation-0123456789abcdef.lock", true)]
    [InlineData("--launch-retro", ".mkwc-operation-0123456789abcdef.lock", false)]
    [InlineData("--silent", "install-state.json", false)]
    public void SetupLockConflict_RequiresTheOperationLock(string command, string file, bool expected)
    {
        var diagnostic =
            $@" ---> System.IO.IOException: The process cannot access the file 'C:\Games\{file}' because it is being used by another process.";

        Assert.Equal(expected, RecompProcessRunner.IsSetupLockConflict([command], diagnostic));
    }

    [Theory]
    [InlineData("System.InvalidOperationException: Another WiiCompiled operation is already using this installation.")]
    [InlineData(@" ---> System.IO.IOException: The device is not ready. 'C:\Games\.mkwc-operation-0123456789abcdef.lock'")]
    [InlineData(
        @" ---> System.IO.IOException: The process cannot access the file 'C:\Games\.mkwc-operation-123.lock.bak' because it is being used by another process."
    )]
    public void SetupLockConflict_IgnoresUnconfirmedFailures(string diagnostic)
    {
        Assert.False(RecompProcessRunner.IsSetupLockConflict(["--silent"], diagnostic));
    }

    [Fact]
    public void SilentInstall_BuildsTheCommandLineTheSetupExecutableExpects()
    {
        var arguments = RecompSetupCommandBuilder.BuildSilentInstallArguments(
            new()
            {
                GameFilePath = @"D:\Games\Mario Kart Wii.rvz",
                InstallFolderPath = @"D:\WheelWizard\Recomp\Install",
                RetroRewindFolderPath = @"D:\WheelWizard\RetroRewind6",
                Portable = true,
            }
        );

        Assert.Equal(
            [
                "--silent",
                "--game",
                @"D:\Games\Mario Kart Wii.rvz",
                "--install-dir",
                @"D:\WheelWizard\Recomp\Install",
                "--portable",
                "--progress-json",
                "--retro-dir",
                @"D:\WheelWizard\RetroRewind6",
                "--download-retro-wfc-payload",
            ],
            arguments
        );
    }

    [Fact]
    public void SilentInstall_SkipsThePayloadOnlyWhenAskedTo()
    {
        var arguments = RecompSetupCommandBuilder.BuildSilentInstallArguments(
            new()
            {
                GameFilePath = @"D:\Games\Mario Kart Wii.rvz",
                InstallFolderPath = @"D:\WheelWizard\Recomp\Install",
                RetroRewindFolderPath = @"D:\WheelWizard\RetroRewind6",
                RetroWfcPayloadMode = RecompRetroWfcPayloadMode.Skip,
            }
        );

        Assert.Equal(["--retro-dir", @"D:\WheelWizard\RetroRewind6", "--skip-retro-wfc-payload"], arguments.TakeLast(3));
        Assert.DoesNotContain("--download-retro-wfc-payload", arguments);
    }

    [Fact]
    public void RepairProducts_PassesExactlyOnePayloadOption()
    {
        Assert.Equal(
            [
                "--repair-products",
                "--install-dir",
                @"D:\Recomp",
                "--retro-dir",
                @"D:\RetroRewind6",
                "--download-retro-wfc-payload",
                "--progress-json",
            ],
            RecompSetupCommandBuilder.BuildRepairProductsArguments(@"D:\Recomp", @"D:\RetroRewind6")
        );
        Assert.Equal(
            [
                "--repair-products",
                "--install-dir",
                @"D:\Recomp",
                "--retro-dir",
                @"D:\RetroRewind6",
                "--skip-retro-wfc-payload",
                "--progress-json",
            ],
            RecompSetupCommandBuilder.BuildRepairProductsArguments(@"D:\Recomp", @"D:\RetroRewind6", RecompRetroWfcPayloadMode.Skip)
        );
    }

    [Fact]
    public void InstallState_ReadsThePayloadModeTheSetupHostWrites()
    {
        var state = System.Text.Json.JsonSerializer.Deserialize<RecompInstallState>(
            """{"SchemaVersion":1,"SetupVersion":"0.3.0","InstallDir":"D:\\Recomp","RetroWfcPayloadMode":"skipped"}""",
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }
        );

        Assert.NotNull(state);
        Assert.True(state.IsRetroWfcPayloadSkipped);
    }

    [Fact]
    public void PayloadPolicy_LegacyStateWithoutModeKeepsDownloadingWhenTheServiceIsDown()
    {
        // Written by a host that predates the mode field: Retro Rewind is installed, so the host owns a
        // verified payload copy and must be asked to download, never to skip or to bother the user.
        var legacy = new RecompInstallState
        {
            SchemaVersion = 1,
            SetupVersion = "0.2.25",
            InstallDir = @"D:\Recomp",
            RetroRewindInstalled = true,
        };

        Assert.False(RecompRetroWfcPayloadPolicy.NeedsServiceProbe(legacy, hasRetroRewindSource: true));
        Assert.Equal(RecompRetroWfcPayloadDecision.Download, RecompRetroWfcPayloadPolicy.Decide(legacy, true, serviceReachable: false));
    }

    [Fact]
    public void PayloadPolicy_OnlyAFreshRetroRewindBuildAsksTheUser()
    {
        var downloaded = new RecompInstallState { RetroWfcPayloadMode = "downloaded", RetroRewindInstalled = true };
        var skipped = new RecompInstallState { RetroWfcPayloadMode = "skipped", RetroRewindInstalled = true };
        var baseOnly = new RecompInstallState { RetroWfcPayloadMode = "", RetroRewindInstalled = false };

        // Nothing to decide without a Retro Rewind source, and never a probe for a payload-bearing install.
        Assert.False(RecompRetroWfcPayloadPolicy.NeedsServiceProbe(null, hasRetroRewindSource: false));
        Assert.False(RecompRetroWfcPayloadPolicy.NeedsServiceProbe(downloaded, hasRetroRewindSource: true));
        Assert.Equal(RecompRetroWfcPayloadDecision.Download, RecompRetroWfcPayloadPolicy.Decide(downloaded, true, serviceReachable: false));

        // A skipped install stays offline while the service is down and upgrades when it is back.
        Assert.True(RecompRetroWfcPayloadPolicy.NeedsServiceProbe(skipped, hasRetroRewindSource: true));
        Assert.Equal(RecompRetroWfcPayloadDecision.Skip, RecompRetroWfcPayloadPolicy.Decide(skipped, true, serviceReachable: false));
        Assert.Equal(RecompRetroWfcPayloadDecision.Download, RecompRetroWfcPayloadPolicy.Decide(skipped, true, serviceReachable: true));

        // A fresh install and a base-only install both need a brand new Retro Rewind build.
        Assert.Equal(RecompRetroWfcPayloadDecision.AskUser, RecompRetroWfcPayloadPolicy.Decide(null, true, serviceReachable: false));
        Assert.Equal(RecompRetroWfcPayloadDecision.AskUser, RecompRetroWfcPayloadPolicy.Decide(baseOnly, true, serviceReachable: false));
        Assert.Equal(RecompRetroWfcPayloadDecision.Download, RecompRetroWfcPayloadPolicy.Decide(null, true, serviceReachable: true));
    }

    [Fact]
    public void ProductsLine_IsReadBackAsTheProductStateItReports()
    {
        var parsed = RecompSetupOutputParser.Parse(
            """
            {"type":"products","setupVersion":"0.3.0","installDir":"D:\\WiiCompiled","rebuildRequired":false,"base":{"status":"current","detail":"ok"},"retroRewind":{"status":"code-pul-changed","detail":"Code.pul changed"}}
            """
        );

        var products = Assert.IsType<RecompProductsEvent>(parsed);
        Assert.Equal("0.3.0", products.SetupVersion);
        Assert.True(products.Base.IsCurrent);
        Assert.Equal(RecompProductState.CodePulChanged, products.RetroRewind.State);
        Assert.True(products.ActionRequired);
    }

    [Fact]
    public void Status_IsOnlyReadyWhenTheInstallWasActuallyVerified()
    {
        var current = new RecompProductStatus(RecompProductState.Current, "ok");
        var verified = new RecompProductsEvent("0.3.0", @"D:\WiiCompiled", RebuildRequired: false, current, current);

        Assert.Equal(WheelWizardStatus.Ready, RecompStatusResolver.Resolve(true, "0.3.0", "v0.3.0", verified));
        Assert.Equal(WheelWizardStatus.OutOfDate, RecompStatusResolver.Resolve(true, "0.3.0", "v0.4.0", verified));
        Assert.Equal(WheelWizardStatus.NotInstalled, RecompStatusResolver.Resolve(true, null, "v0.3.0", verified));
        Assert.Equal(WheelWizardStatus.ConfigNotFinished, RecompStatusResolver.Resolve(false, "0.3.0", "v0.3.0", verified));

        // A check that never answered must never read as ready.
        Assert.Equal(WheelWizardStatus.OutOfDate, RecompStatusResolver.Resolve(true, "0.3.0", "v0.3.0", products: null));
    }
}
