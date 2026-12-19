using System.IO.Compression;
using System.Linq.Expressions;
using Microsoft.Extensions.Logging.Abstractions;
using Testably.Abstractions.Testing;
using WheelWizard.ApplicationData;
using WheelWizard.CustomDistributions;
using WheelWizard.CustomDistributions.Domain;
using WheelWizard.Dolphin.Paths;
using WheelWizard.Models.Enums;
using WheelWizard.Settings;
using WheelWizard.Shared;
using WheelWizard.Shared.Downloads;
using WheelWizard.Shared.IO;
using WheelWizard.Shared.MessageTranslations;
using WheelWizard.Shared.Services;

namespace WheelWizard.Test.Features.CustomDistributions;

public class DistributionInstallTests
{
    [Fact]
    public async Task StableInstall_ExtractsThroughInjectedFilesystem_AndReportsProgressWithoutUi()
    {
        var fixture = new Fixture();
        fixture.Archive = Zip(
            ("RetroRewind6/version.txt", "6.0.0"),
            ("RetroRewind6/Binaries/Code.pul", "code"),
            ("RetroRewind6/data.bin", "payload"),
            ("riivolution/RetroRewind6.xml", "xml")
        );
        var progress = new Collector();

        var result = await fixture.Stable.InstallAsync(new(progress));

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : "");
        Assert.Equal("payload", fixture.Fs.File.ReadAllText(fixture.Fs.Path.Combine(fixture.Paths.RetroRewindFolderPath, "data.bin")));
        Assert.Equal("6.0.0", fixture.Stable.GetCurrentVersion()!.ToString());
        Assert.False(fixture.Fs.Directory.Exists(fixture.Paths.DownloadFolderPath));
        Assert.Contains(progress.Values, value => value.Percent == 100);
    }

    [Fact]
    public async Task BetaInstall_PreservesStableXml_AndWritesItsOwnManifest()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory(fixture.Fs.Path.GetDirectoryName(fixture.Paths.XmlFilePath)!);
        fixture.Fs.File.WriteAllText(fixture.Paths.XmlFilePath, "stable xml");
        fixture.Archive = Zip(
            ("RRBeta/data.bin", "beta"),
            ("riivolution/RRBeta.xml", "beta xml"),
            ("riivolution/RetroRewind6.xml", "unwanted")
        );

        var result = await fixture.Beta.InstallAsync(new());

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : "");
        Assert.Equal("stable xml", fixture.Fs.File.ReadAllText(fixture.Paths.XmlFilePath));
        Assert.Equal("beta xml", fixture.Fs.File.ReadAllText(fixture.Paths.BetaXmlFilePath));
        Assert.Contains("data.bin", fixture.Fs.File.ReadAllText(fixture.Paths.BetaManifestFilePath));
        Assert.DoesNotContain("RetroRewind6.xml", fixture.Fs.File.ReadAllText(fixture.Paths.BetaManifestFilePath));
        Assert.False(fixture.Fs.Directory.Exists(fixture.Paths.BetaDownloadFolderPath));
    }

    [Fact]
    public async Task StableArchiveTraversal_IsRejectedBeforePublishingInstallation()
    {
        var fixture = new Fixture();
        fixture.Archive = Zip(("../escaped.txt", "outside"));

        Assert.True((await fixture.Stable.InstallAsync(new())).IsFailure);

        Assert.False(
            fixture.Fs.File.Exists(
                fixture.Fs.Path.Combine(fixture.Fs.Path.GetDirectoryName(fixture.Paths.DownloadFolderPath)!, "escaped.txt")
            )
        );
        Assert.False(fixture.Fs.Directory.Exists(fixture.Paths.RetroRewindFolderPath));
    }

    [Fact]
    public async Task BetaPasswordDismissal_ReturnsFailureAndCleansTemporaryFiles()
    {
        var fixture = new Fixture();
        fixture.Archive = Zip(("RRBeta/data.bin", "beta"));
        fixture.Prompts.RequestBetaPasswordAsync().Returns((string?)null);

        var result = await fixture.Beta.InstallAsync(new());

        Assert.True(result.IsFailure);
        Assert.Contains("Password", result.Error.Message);
        Assert.False(fixture.Fs.Directory.Exists(fixture.Paths.BetaDownloadFolderPath));
        Assert.False(fixture.Fs.File.Exists(fixture.Paths.BetaManifestFilePath));
    }

    [Fact]
    public async Task DownloadCancellation_PropagatesTokenAndEndsCancellablePhase()
    {
        var downloads = Substitute.For<IDownloadService>();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        downloads
            .DownloadAsync(
                "https://example.com/archive.zip",
                "archive.zip",
                false,
                Arg.Any<IProgress<DownloadProgress>>(),
                cancellation.Token
            )
            .Returns(Task.FromCanceled<OperationResult<string>>(cancellation.Token));
        var progress = new Collector();

        var result = await downloads.DownloadDistributionAsync(
            "https://example.com/archive.zip",
            "archive.zip",
            new(progress, cancellation.Token)
        );

        Assert.True(result.IsFailure);
        Assert.Equal(new bool?[] { true, false }, progress.Values.Select(value => value.CanCancel));
    }

    private static byte[] Zip(params (string Name, string Contents)[] entries)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var entry in entries)
            {
                using var writer = new StreamWriter(zip.CreateEntry(entry.Name).Open());
                writer.Write(entry.Contents);
            }
        return stream.ToArray();
    }

    private sealed class Collector : IProgress<DistributionProgress>
    {
        public List<DistributionProgress> Values { get; } = [];

        public void Report(DistributionProgress value)
        {
            lock (Values)
                Values.Add(value);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledInstallation_IsNotReportedAsCompleted(bool beta)
    {
        var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();
        fixture
            .Downloads.DownloadAsync(
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<bool>(),
                Arg.Any<IProgress<DownloadProgress>>(),
                cancellation.Token
            )
            .Returns(_ =>
            {
                cancellation.Cancel();
                return Task.FromCanceled<OperationResult<string>>(cancellation.Token);
            });
        IDistribution distribution = beta ? fixture.Beta : fixture.Stable;

        var result = await distribution.InstallAsync(new(CancellationToken: cancellation.Token));

        Assert.True(result.IsFailure);
        Assert.False(fixture.Fs.Directory.Exists(beta ? fixture.Paths.BetaFolderPath : fixture.Paths.RetroRewindFolderPath));
    }

    [Fact]
    public async Task StableReinstall_KeepsExistingInstall_WhenDownloadFails()
    {
        var fixture = new Fixture();
        fixture.CreateExistingInstall();
        fixture
            .Downloads.DownloadAsync(
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<bool>(),
                Arg.Any<IProgress<DownloadProgress>>(),
                Arg.Any<CancellationToken>()
            )
            .Returns(Task.FromResult<OperationResult<string>>(Fail("Server offline")));

        var result = await fixture.Stable.ReinstallAsync(new());

        Assert.True(result.IsFailure);
        fixture.AssertExistingInstallIsIntact();
    }

    [Fact]
    public async Task StableReinstall_KeepsExistingInstall_WhenExtractionFails()
    {
        var fixture = new Fixture();
        fixture.CreateExistingInstall();
        fixture.Archive = "this is not a zip file"u8.ToArray();

        var result = await fixture.Stable.ReinstallAsync(new());

        Assert.True(result.IsFailure);
        fixture.AssertExistingInstallIsIntact();
        Assert.False(fixture.Fs.Directory.Exists(fixture.Paths.DownloadFolderPath));
        Assert.False(fixture.Fs.File.Exists(fixture.Paths.RetroRewindArchivePath));
    }

    [Fact]
    public void StableVersion_IsMissing_WhenTheCodeFileIsMissing()
    {
        var fixture = new Fixture();
        fixture.CreateExistingInstall();
        Assert.Equal("5.0.0", fixture.Stable.GetCurrentVersion()!.ToString());

        fixture.Fs.File.Delete(fixture.CodeFilePath);

        Assert.Null(fixture.Stable.GetCurrentVersion());
    }

    [Fact]
    public async Task StableInstall_ReusesACompleteArchive_AfterExtractionFailed()
    {
        var fixture = new Fixture();
        fixture.Archive = Zip(
            ("RetroRewind6/version.txt", "6.0.0"),
            ("RetroRewind6/Binaries/Code.pul", "code"),
            ("RetroRewind6/data.bin", "payload")
        );
        var extractedPayload = fixture.Fs.Path.Combine(fixture.Paths.DownloadFolderPath, "RetroRewind6", "data.bin");
        using (
            fixture.Fs.Intercept.Event(
                _ => throw new IOException("There is not enough space on the disk."),
                change => change.Path == extractedPayload
            )
        )
        {
            Assert.True((await fixture.Stable.InstallAsync(new())).IsFailure);
        }
        Assert.True(fixture.Fs.File.Exists(fixture.Paths.RetroRewindArchivePath));

        var result = await fixture.Stable.InstallAsync(new());

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : "");
        await fixture
            .Downloads.Received(1)
            .DownloadAsync(
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<bool>(),
                Arg.Any<IProgress<DownloadProgress>>(),
                Arg.Any<CancellationToken>()
            );
        Assert.Equal("6.0.0", fixture.Stable.GetCurrentVersion()!.ToString());
        Assert.False(fixture.Fs.File.Exists(fixture.Paths.RetroRewindArchivePath));
    }

    [Fact]
    public async Task StableInstall_DownloadsAgain_WhenTheKeptArchiveIsTruncatedOrFromAnotherUrl()
    {
        var fixture = new Fixture();
        var complete = Zip(
            ("RetroRewind6/version.txt", "6.0.0"),
            ("RetroRewind6/Binaries/Code.pul", "code"),
            ("RetroRewind6/data.bin", "payload")
        );
        fixture.Archive = complete;
        fixture.Fs.Directory.CreateDirectory(fixture.Fs.Path.GetDirectoryName(fixture.Paths.RetroRewindArchivePath)!);
        fixture.Fs.File.WriteAllBytes(fixture.Paths.RetroRewindArchivePath, complete[..(complete.Length / 2)]);
        fixture.Fs.File.WriteAllText(fixture.Paths.RetroRewindArchivePath + ".source", "https://example.com/archive.zip");

        Assert.True((await fixture.Stable.InstallAsync(new())).IsSuccess);

        fixture.Fs.File.WriteAllBytes(fixture.Paths.RetroRewindArchivePath, complete);
        fixture.Fs.File.WriteAllText(fixture.Paths.RetroRewindArchivePath + ".source", "https://example.com/older.zip");

        Assert.True((await fixture.Stable.ReinstallAsync(new())).IsSuccess);
        await fixture
            .Downloads.Received(2)
            .DownloadAsync(
                "https://example.com/archive.zip",
                fixture.Paths.RetroRewindArchivePath,
                true,
                Arg.Any<IProgress<DownloadProgress>>(),
                Arg.Any<CancellationToken>()
            );
    }

    [Fact]
    public async Task StableReinstall_RestoresExactPreviousInstall_WhenTheNewFilesAreInvalid()
    {
        var fixture = new Fixture();
        fixture.CreateExistingInstall();
        // No version file, so the install is only found to be broken after it was moved into place.
        fixture.Archive = Zip(
            ("RetroRewind6/data.bin", "new payload"),
            ("riivolution/RetroRewind6.xml", "new xml"),
            ("riivolution/Extra.xml", "extra")
        );

        var result = await fixture.Stable.ReinstallAsync(new());

        Assert.True(result.IsFailure);
        fixture.AssertExistingInstallIsIntact();
        Assert.False(fixture.Fs.File.Exists(fixture.Fs.Path.Combine(fixture.Paths.RetroRewindFolderPath, "data.bin")));
        Assert.False(fixture.Fs.File.Exists(fixture.Fs.Path.Combine(fixture.Paths.XmlFolderPath, "Extra.xml")));
    }

    [Fact]
    public async Task StableReinstall_ReplacesExistingInstall_WhenSuccessful()
    {
        var fixture = new Fixture();
        fixture.CreateExistingInstall();
        fixture.Archive = Zip(
            ("RetroRewind6/version.txt", "6.0.0"),
            ("RetroRewind6/Binaries/Code.pul", "new code"),
            ("RetroRewind6/data.bin", "new payload"),
            ("riivolution/RetroRewind6.xml", "new xml")
        );

        var result = await fixture.Stable.ReinstallAsync(new());

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : "");
        Assert.Equal("6.0.0", fixture.Stable.GetCurrentVersion()!.ToString());
        Assert.Equal("new payload", fixture.Fs.File.ReadAllText(fixture.Fs.Path.Combine(fixture.Paths.RetroRewindFolderPath, "data.bin")));
        Assert.Equal("new xml", fixture.Fs.File.ReadAllText(fixture.Paths.XmlFilePath));
        Assert.False(fixture.Fs.File.Exists(fixture.OldOnlyFilePath));
        Assert.Equal("save", fixture.Fs.File.ReadAllText(fixture.SaveFilePath));
        Assert.False(fixture.Fs.Directory.Exists(fixture.BackupFolderPath));
        Assert.False(fixture.Fs.File.Exists(fixture.BackupXmlFilePath));
    }

    [Fact]
    public async Task StableReinstall_RecoversTheBackupOfAnInterruptedInstall_WhenThereIsNoInstallLeft()
    {
        var fixture = new Fixture();
        fixture.CreateExistingInstall();
        // An install that got interrupted right after it moved the previous install aside.
        fixture.Fs.Directory.Move(fixture.Paths.RetroRewindFolderPath, fixture.BackupFolderPath);
        fixture.Fs.File.Move(fixture.Paths.XmlFilePath, fixture.BackupXmlFilePath);
        fixture.Archive = Zip(("RetroRewind6/data.bin", "new payload"));

        var result = await fixture.Stable.ReinstallAsync(new());

        Assert.True(result.IsFailure);
        fixture.AssertExistingInstallIsIntact();
    }

    [Fact]
    public async Task StableReinstall_KeepsExistingInstall_WhenOnlyPartOfItCouldBeBackedUp()
    {
        var fixture = new Fixture();
        fixture.CreateExistingInstall();
        fixture.Archive = Zip(("RetroRewind6/version.txt", "6.0.0"), ("riivolution/RetroRewind6.xml", "new xml"));
        // Moving the xml file aside fails, which only happens after the install folder already moved.
        fixture.Fs.Intercept.Event(
            _ => throw new IOException("The xml file is in use."),
            change => change.Path.EndsWith(".xml.old", StringComparison.OrdinalIgnoreCase)
        );

        var result = await fixture.Stable.ReinstallAsync(new());

        Assert.True(result.IsFailure);
        Assert.Contains("Failed to back up", result.Error.Message);
        Assert.Equal("5.0.0", fixture.Stable.GetCurrentVersion()!.ToString());
        Assert.Equal("old xml", fixture.Fs.File.ReadAllText(fixture.Paths.XmlFilePath));
        Assert.False(fixture.Fs.Directory.Exists(fixture.BackupFolderPath));
    }

    [Fact]
    public async Task StableRemove_DeletesTheInstallAndAnyLeftoverBackup()
    {
        var fixture = new Fixture();
        fixture.CreateExistingInstall();
        fixture.Fs.Directory.CreateDirectory(fixture.BackupFolderPath);
        fixture.Fs.File.WriteAllText(fixture.BackupXmlFilePath, "stale");

        var result = await fixture.Stable.RemoveAsync(new());

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : "");
        Assert.False(fixture.Fs.Directory.Exists(fixture.Paths.RetroRewindFolderPath));
        Assert.False(fixture.Fs.File.Exists(fixture.Paths.XmlFilePath));
        Assert.False(fixture.Fs.Directory.Exists(fixture.BackupFolderPath));
        Assert.False(fixture.Fs.File.Exists(fixture.BackupXmlFilePath));
        Assert.Equal("save", fixture.Fs.File.ReadAllText(fixture.SaveFilePath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateKeepsLiveFilesUntilTheReplacementIsReady(bool downloadFails)
    {
        var fixture = new Fixture();
        fixture.CreateExistingInstall();
        fixture.Api.GetVersionFile().Returns("6.0.0 https://example.com/update.zip / update");
        fixture.Api.GetDeletionFile().Returns("6.0.0 /RetroRewind6/old-only.bin");
        if (downloadFails)
            fixture.DownloadError = DriveExtensions.DiskFull();
        else
            fixture.Archive = Zip(("RetroRewind6/new.bin", "new"), ("../invalid", "invalid"));

        var result = await fixture.Stable.UpdateAsync(new());

        Assert.True(result.IsFailure);
        fixture.AssertExistingInstallIsIntact();
        Assert.False(fixture.Fs.File.Exists(fixture.Fs.Path.Combine(fixture.Paths.RetroRewindFolderPath, "new.bin")));
    }

    [Fact]
    public async Task UpdateWithoutDeletionsWritesTheVersionEvenWhenTheArchiveOmitsIt()
    {
        var fixture = new Fixture();
        fixture.CreateExistingInstall();
        fixture.Api.GetVersionFile().Returns("6.0.0 https://example.com/update.zip / update");
        fixture.Api.GetDeletionFile().Returns("");
        fixture.Archive = Zip(("RetroRewind6/Binaries/Code.pul", "replacement"));

        var result = await fixture.Stable.UpdateAsync(new());

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : "");
        Assert.Equal("6.0.0", fixture.Stable.GetCurrentVersion()!.ToString());
        Assert.Equal("replacement", fixture.Fs.File.ReadAllText(fixture.CodeFilePath));
    }

    [Fact]
    public async Task InvalidUpdateWithoutDeletionsLeavesTheInstalledBinaryIntact()
    {
        var fixture = new Fixture();
        fixture.CreateExistingInstall();
        fixture.Api.GetVersionFile().Returns("6.0.0 https://example.com/update.zip / update");
        fixture.Api.GetDeletionFile().Returns("");
        fixture.Archive = Zip(("RetroRewind6/Binaries/Code.pul", "replacement"), ("../invalid", "invalid"));

        var result = await fixture.Stable.UpdateAsync(new());

        Assert.True(result.IsFailure);
        Assert.Equal("old code", fixture.Fs.File.ReadAllText(fixture.CodeFilePath));
        fixture.AssertExistingInstallIsIntact();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateCanInstallWithoutWaitingForItself(bool legacyInstall)
    {
        var fixture = new Fixture();
        if (legacyInstall)
        {
            fixture.CreateExistingInstall();
            fixture.Fs.File.WriteAllText(fixture.Fs.Path.Combine(fixture.Paths.RetroRewindFolderPath, "version.txt"), "3.2.5");
        }
        fixture.Archive = Zip(
            ("RetroRewind6/version.txt", "6.0.0"),
            ("RetroRewind6/Binaries/Code.pul", "replacement"),
            ("riivolution/RetroRewind6.xml", "new xml")
        );

        var result = await fixture.Stable.UpdateAsync(new(Unattended: true)).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : "");
        Assert.Equal("6.0.0", fixture.Stable.GetCurrentVersion()!.ToString());
    }

    [Fact]
    public async Task CancellingDuringVersionLookupSkipsLegacyReinstall()
    {
        var fixture = new Fixture();
        fixture.CreateExistingInstall();
        fixture.Fs.File.WriteAllText(fixture.Fs.Path.Combine(fixture.Paths.RetroRewindFolderPath, "version.txt"), "3.2.5");
        var version = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Api.GetVersionFile().Returns(version.Task);
        using var cancel = new CancellationTokenSource();

        var update = fixture.Stable.UpdateAsync(new(CancellationToken: cancel.Token));
        Assert.False(update.IsCompleted);
        cancel.Cancel();
        version.SetResult("6.0.0");

        Assert.True((await update.WaitAsync(TimeSpan.FromSeconds(5))).IsFailure);
        await fixture.Prompts.DidNotReceive().ConfirmOldSaveBackupAsync();
        await fixture.Api.DidNotReceive().Ping();
        Assert.Equal("3.2.5", fixture.Stable.GetCurrentVersion()!.ToString());
    }

    [Fact]
    public async Task CancellingStatusWhilePublishingLeavesThePublisherInControl()
    {
        var fixture = new Fixture();
        fixture.CreateExistingInstall();
        using var cancel = new CancellationTokenSource();
        using var publish = fixture.Gate.TryEnter();
        Assert.NotNull(publish);

        var status = fixture.Stable.GetCurrentStatusAsync(cancel.Token);
        Assert.False(status.IsCompleted);
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => status.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Null(fixture.Gate.TryEnter());
        await fixture.Api.DidNotReceive().GetVersionFile();
    }

    [Fact]
    public async Task StatusDoesNotReportMissingGameWhilePublishingCode()
    {
        var fixture = new Fixture();
        fixture.CreateExistingInstall();
        fixture.Api.GetVersionFile().Returns("5.0.0");
        Task<OperationResult<WheelWizardStatus>> status;
        using (var publish = fixture.Gate.TryEnter())
        {
            Assert.NotNull(publish);
            fixture.Fs.File.Move(fixture.CodeFilePath, fixture.CodeFilePath + ".old");
            status = fixture.Stable.GetCurrentStatusAsync();
            Assert.False(status.IsCompleted);
            fixture.Fs.File.WriteAllText(fixture.CodeFilePath, "replacement");
        }

        Assert.Equal(WheelWizardStatus.Ready, (await status.WaitAsync(TimeSpan.FromSeconds(5))).Value);
    }

    [Fact]
    public async Task UpdateWaitsForDataRelocationBeforeCheckingTheInstallation()
    {
        var fixture = new Fixture();
        fixture.CreateExistingInstall();
        fixture.Api.GetVersionFile().Returns("5.0.0");
        Task<OperationResult> update;
        using (var move = fixture.Gate.TryEnter())
        {
            Assert.NotNull(move);
            update = fixture.Stable.UpdateAsync(new());
            Assert.False(update.IsCompleted);
            await fixture.Api.DidNotReceive().GetVersionFile();
        }

        Assert.True((await update.WaitAsync(TimeSpan.FromSeconds(5))).IsSuccess);
        using var nextMove = fixture.Gate.TryEnter();
        Assert.NotNull(nextMove);
    }

    [Fact]
    public async Task ReinstallWaitsForAnUpdateAndQueuedRemovalCanBeCancelled()
    {
        var fixture = new Fixture();
        fixture.CreateExistingInstall();
        fixture.Api.GetVersionFile().Returns("6.0.0 https://example.com/update.zip / update");
        var deletions = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Api.GetDeletionFile().Returns(deletions.Task);
        fixture.Archive = Zip(
            ("RetroRewind6/version.txt", "6.0.0"),
            ("RetroRewind6/Binaries/Code.pul", "replacement"),
            ("RetroRewind6/old-only.bin", "reinstalled"),
            ("riivolution/RetroRewind6.xml", "new xml")
        );

        var update = fixture.Stable.UpdateAsync(new(Unattended: true));
        var progress = new Collector();
        var reinstall = fixture.Stable.ReinstallAsync(new(progress, Unattended: true));
        using var cancel = new CancellationTokenSource();
        var removal = fixture.Stable.RemoveAsync(new(CancellationToken: cancel.Token));
        cancel.Cancel();
        try
        {
            Assert.False(update.IsCompleted);
            Assert.Null(fixture.Gate.TryEnter());
            Assert.False(reinstall.IsCompleted);
            Assert.True(Assert.Single(progress.Values).CanCancel);
            Assert.True((await removal.WaitAsync(TimeSpan.FromSeconds(5))).IsFailure);
            fixture.AssertExistingInstallIsIntact();
        }
        finally
        {
            deletions.SetResult("6.0.0 /RetroRewind6/old-only.bin");
        }

        Assert.True((await update.WaitAsync(TimeSpan.FromSeconds(5))).IsSuccess);
        Assert.True((await reinstall.WaitAsync(TimeSpan.FromSeconds(5))).IsSuccess);
        Assert.Equal("reinstalled", fixture.Fs.File.ReadAllText(fixture.OldOnlyFilePath));
    }

    [Fact]
    public async Task DiskFullWhileExtractingAnUpdatePreservesTheLiveInstall()
    {
        var fixture = new Fixture();
        fixture.CreateExistingInstall();
        fixture.Api.GetVersionFile().Returns("6.0.0 https://example.com/update.zip / update");
        fixture.Api.GetDeletionFile().Returns("6.0.0 /RetroRewind6/old-only.bin");
        fixture.Archive = Zip(("RetroRewind6/new.bin", "new"));
        using var failure = fixture.Fs.Intercept.Event(
            _ => throw new IOException("Disk full", unchecked((int)0x80070070)),
            change => change.Path.EndsWith("new.bin", StringComparison.Ordinal)
        );

        var result = await fixture.Stable.UpdateAsync(new());

        Assert.True(result.IsFailure);
        Assert.Equal(MessageTranslation.Warning_NotEnoughDiskSpace, result.Error.MessageTranslation);
        fixture.AssertExistingInstallIsIntact();
        Assert.Empty(fixture.Fs.Directory.GetFiles(fixture.Paths.RootFolderPath, "new.bin", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LockedTemporaryFilesDoNotChangeTheUpdateResult(bool lockStage)
    {
        var fixture = new Fixture();
        fixture.CreateExistingInstall();
        fixture.Api.GetVersionFile().Returns("6.0.0 https://example.com/update.zip / update");
        fixture.Api.GetDeletionFile().Returns("6.0.0 /RetroRewind6/old-only.bin");
        fixture.Archive = Zip(("RetroRewind6/new.bin", "new"));
        var parent = lockStage ? fixture.Paths.RootFolderPath : fixture.Fs.Path.GetTempPath();
        var cleanupAttempted = false;
        using var locked = fixture.Fs.Intercept.Event(
            _ =>
            {
                cleanupAttempted = true;
                throw new IOException("File in use");
            },
            change =>
                change.ChangeType == WatcherChangeTypes.Deleted
                && fixture.Fs.Path.PathsEqual(fixture.Fs.Path.GetDirectoryName(change.Path)!, parent)
        );

        var result = await fixture.Stable.UpdateAsync(new());

        Assert.True(cleanupAttempted);
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : "");
        Assert.Equal("6.0.0", fixture.Stable.GetCurrentVersion()!.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("6.0.0 /RetroRewind6/Binaries")]
    public async Task FailedPublishRestoresRemovedAndOverwrittenFiles(string deletions)
    {
        var fixture = new Fixture();
        fixture.CreateExistingInstall();
        fixture.Api.GetVersionFile().Returns("6.0.0 https://example.com/update.zip / update");
        fixture.Api.GetDeletionFile().Returns(deletions);
        fixture.Archive = Zip(("RetroRewind6/Binaries/Code.pul", "replacement"), ("RetroRewind6/old-only.bin", "new"));
        var version = fixture.Fs.Path.Combine(fixture.Paths.RetroRewindFolderPath, "version.txt");
        using var locked = fixture.Fs.Intercept.Event(_ => throw new IOException("File in use"), change => change.Path == version);

        var result = await fixture.Stable.UpdateAsync(new());

        Assert.True(result.IsFailure);
        fixture.AssertExistingInstallIsIntact();
        Assert.Equal("old code", fixture.Fs.File.ReadAllText(fixture.CodeFilePath));
    }

    [Fact]
    public async Task UpdateUsesOneReleaseManifestEvenIfANewVersionAppears()
    {
        var fixture = new Fixture();
        fixture.CreateExistingInstall();
        fixture.Api.GetVersionFile().Returns("6.0.0 https://example.com/update.zip / update", "6.1.0 https://example.com/next.zip / next");
        fixture.Api.GetDeletionFile().Returns("");
        fixture.Archive = Zip(("RetroRewind6/Binaries/Code.pul", "replacement"));

        var result = await fixture.Stable.UpdateAsync(new());

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : "");
        Assert.Equal("6.0.0", fixture.Stable.GetCurrentVersion()!.ToString());
        await fixture.Api.Received(1).GetVersionFile();
    }

    [Theory]
    [InlineData("")]
    [InlineData("6.0.0 incomplete")]
    [InlineData("5.1.0 https://example.com/one.zip / first\n6.0.0 incomplete")]
    public async Task IncompleteManifestCannotMarkAnOutdatedInstallReady(string manifest)
    {
        var fixture = new Fixture();
        fixture.CreateExistingInstall();
        fixture.Api.GetVersionFile().Returns(manifest);
        fixture.Api.GetDeletionFile().Returns("");
        fixture.Archive = Zip(("RetroRewind6/Binaries/Code.pul", "new code"));

        var result = await fixture.Stable.UpdateAsync(new());

        Assert.True(result.IsFailure);
        fixture.AssertExistingInstallIsIntact();
    }

    [Fact]
    public async Task InvalidDeletionPathDoesNotApplyEarlierDeletions()
    {
        var fixture = new Fixture();
        fixture.CreateExistingInstall();
        fixture.Api.GetVersionFile().Returns("6.0.0 https://example.com/update.zip / update");
        fixture.Api.GetDeletionFile().Returns("5.1.0 /RetroRewind6/old-only.bin\n6.0.0 ../invalid");
        fixture.Archive = Zip(("RetroRewind6/new.bin", "new"));

        var result = await fixture.Stable.UpdateAsync(new());

        Assert.True(result.IsFailure);
        fixture.AssertExistingInstallIsIntact();
    }

    [Fact]
    public async Task UpdateDeletesOnlyFilesForTheDownloadedVersionBeforePublishingReplacements()
    {
        var fixture = new Fixture();
        fixture.CreateExistingInstall();
        fixture.Api.GetVersionFile().Returns("5.1.0 https://example.com/one.zip / first\n6.0.0 https://example.com/two.zip / second");
        fixture.Api.GetDeletionFile().Returns("5.1.0 /RetroRewind6/Binaries\n6.0.0 /RetroRewind6/old-only.bin");
        fixture.Archive = Zip(("RetroRewind6/Binaries/Code.pul", "new code"));
        fixture.DownloadError = DriveExtensions.DiskFull();
        fixture.FailUrl = "https://example.com/two.zip";

        var result = await fixture.Stable.UpdateAsync(new());

        Assert.True(result.IsFailure);
        Assert.Equal("5.1.0", fixture.Stable.GetCurrentVersion()!.ToString());
        Assert.Equal("new code", fixture.Fs.File.ReadAllText(fixture.CodeFilePath));
        Assert.Equal("old", fixture.Fs.File.ReadAllText(fixture.OldOnlyFilePath));
    }

    private sealed class Fixture
    {
        public MockFileSystem Fs { get; } = new();
        public CustomDistributionPaths Paths { get; }
        public IDistributionPrompts Prompts { get; } = Substitute.For<IDistributionPrompts>();
        public IDownloadService Downloads { get; } = Substitute.For<IDownloadService>();
        public IRetroRewindApi Api { get; } = Substitute.For<IRetroRewindApi>();
        public OperationError? DownloadError { get; set; }
        public string? FailUrl { get; set; }
        public byte[] Archive { get; set; } = [];
        public ApplicationDataOperationGate Gate { get; } = new();
        public RetroRewind Stable { get; }
        public RetroRewindBeta Beta { get; }

        public string BackupFolderPath => $"{Paths.RetroRewindFolderPath}.old";
        public string BackupXmlFilePath => $"{Paths.XmlFilePath}.old";
        public string OldOnlyFilePath => Fs.Path.Combine(Paths.RetroRewindFolderPath, "old-only.bin");
        public string PatchFilePath => Fs.Path.Combine(Paths.PatchesFolderPath, "MyPatch.szs");
        public string SaveFilePath => Fs.Path.Combine(Paths.SaveFolderPath, "RMCP", "rksys.dat");
        public string CodeFilePath => Fs.Path.Combine(Paths.RetroRewindFolderPath, "Binaries", "Code.pul");

        public void CreateExistingInstall()
        {
            Fs.Directory.CreateDirectory(Paths.PatchesFolderPath);
            Fs.Directory.CreateDirectory(Fs.Path.GetDirectoryName(SaveFilePath)!);
            Fs.File.WriteAllText(Fs.Path.Combine(Paths.RetroRewindFolderPath, "version.txt"), "5.0.0");
            Fs.Directory.CreateDirectory(Fs.Path.Combine(Paths.RetroRewindFolderPath, "Binaries"));
            Fs.File.WriteAllText(CodeFilePath, "old code");
            Fs.File.WriteAllText(OldOnlyFilePath, "old");
            Fs.File.WriteAllText(PatchFilePath, "patch");
            Fs.File.WriteAllText(Paths.XmlFilePath, "old xml");
            Fs.File.WriteAllText(SaveFilePath, "save");
        }

        public void AssertExistingInstallIsIntact()
        {
            Assert.Equal("5.0.0", Fs.File.ReadAllText(Fs.Path.Combine(Paths.RetroRewindFolderPath, "version.txt")));
            Assert.Equal("old", Fs.File.ReadAllText(OldOnlyFilePath));
            Assert.Equal("patch", Fs.File.ReadAllText(PatchFilePath));
            Assert.Equal("old xml", Fs.File.ReadAllText(Paths.XmlFilePath));
            Assert.Equal("save", Fs.File.ReadAllText(SaveFilePath));
            Assert.False(Fs.Directory.Exists(BackupFolderPath));
            Assert.False(Fs.File.Exists(BackupXmlFilePath));
        }

        public Fixture()
        {
            var root = Path.Combine(Path.GetTempPath(), "distribution-fixture");
            Fs.Directory.CreateDirectory(root);
            var location = Substitute.For<IApplicationDataLocation>();
            location.DirectoryPath.Returns(Fs.Path.Combine(root, "app"));
            var dolphin = Substitute.For<IDolphinPaths>();
            dolphin.UserFolderPath.Returns(Fs.Path.Combine(root, "dolphin"));
            dolphin.WiiFolderPath.Returns(Fs.Path.Combine(root, "nand"));
            dolphin.LoadFolderPath.Returns(Fs.Path.Combine(root, "load"));
            Paths = new(location, dolphin, Fs);
            var downloads = Downloads;
            downloads
                .DownloadAsync(
                    Arg.Any<string>(),
                    Arg.Any<string>(),
                    Arg.Any<bool>(),
                    Arg.Any<IProgress<DownloadProgress>>(),
                    Arg.Any<CancellationToken>()
                )
                .Returns(call =>
                {
                    if (DownloadError is { } error && (FailUrl == null || call.ArgAt<string>(0) == FailUrl))
                        return (OperationResult<string>)error;
                    var path = call.ArgAt<string>(1);
                    Fs.Directory.CreateDirectory(Fs.Path.GetDirectoryName(path)!);
                    Fs.File.WriteAllBytes(path, Archive);
                    return Ok(path);
                });
            var api = Api;
            api.Ping().Returns("online");
            api.GetInstallUrl().Returns("https://example.com/archive.zip");
            api.GetVersionFile().Returns("6.0.0");
            var caller = Substitute.For<IApiCaller<IRetroRewindApi>>();
            caller
                .CallApiAsync(Arg.Any<Expression<Func<IRetroRewindApi, Task<string>>>>())
                .Returns(async call => Ok(await call.Arg<Expression<Func<IRetroRewindApi, Task<string>>>>().Compile()(api)));
            Prompts.RequestBetaPasswordAsync().Returns("password");
            var settings = Substitute.For<ISettingsManager>();
            settings.PathsSetupCorrectly().Returns(true);
            Stable = new(Fs, caller, NullLogger<IDistribution>.Instance, settings, downloads, Paths, dolphin, Prompts, Gate);
            Beta = new(Fs, NullLogger<IDistribution>.Instance, settings, downloads, Paths, Prompts);
        }
    }
}
