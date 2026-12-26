using System.Collections.ObjectModel;
using System.IO.Abstractions;
using System.IO.Compression;
using Microsoft.Extensions.Logging.Abstractions;
using Testably.Abstractions.Testing;
using WheelWizard.ApplicationData;
using WheelWizard.Features.Patches;
using WheelWizard.Localization;
using WheelWizard.Models.Mods;
using WheelWizard.Mods;
using WheelWizard.Shared;
using WheelWizard.Shared.MessageTranslations;
using WheelWizard.Shared.Processes;

namespace WheelWizard.Test.Features.Mods;

public class ModOperationTests
{
    [Fact]
    public async Task RawAwardArchives_ReportAllEnabledModsBeforeChangingPatches()
    {
        var fixture = new Fixture();
        fixture.Write("First/Podium/Award.szs", "model");
        fixture.Write("First/UI/Award.szs", "layout");
        fixture.Write("Second/aWaRd.SzS", "model");
        fixture.Write("Disabled/Award.szs", "disabled");
        var existing = fixture.Write("Target/keep.bin", "manual");
        var service = fixture.LaunchService("First", "Second");
        var onValidated = Substitute.For<Func<OperationResult>>();

        var result = await service.PrepareModsForLaunch(Path.GetDirectoryName(existing)!, onValidated: onValidated);

        Assert.True(result.IsFailure);
        onValidated.DidNotReceive().Invoke();
        Assert.Equal(MessageTranslation.Warning_AwardArchiveInMod, result.Error.MessageTranslation);
        var (title, body) = MessageTranslationHelper.GetTranslationText(MessageTranslation.Warning_AwardArchiveInMod);
        var message = TranslationFunctions.tFormat(body!, result.Error.ExtraReplacements);
        Assert.Contains("Award.szs", title);
        Assert.Contains(Path.Combine("First", "Podium", "Award.szs"), message);
        Assert.Contains(Path.Combine("First", "UI", "Award.szs"), message);
        Assert.Contains(Path.Combine("Second", "aWaRd.SzS"), message);
        Assert.DoesNotContain("Disabled", message);
        Assert.Equal("manual", fixture.Fs.File.ReadAllText(existing));
    }

    [Fact]
    public async Task AwardMembersAndBundles_AreAllowedAndReplaceStaleRawArchive()
    {
        var fixture = new Fixture();
        fixture.Write("Safe/fk.brres.Award", "member");
        fixture.Write("Safe/MyMod.Award.szs", "bundle");
        fixture.Write("Disabled/Award.szs", "disabled");
        var stale = fixture.Write("Target/Award.szs", "stale");
        var target = Path.GetDirectoryName(stale)!;

        var result = await fixture
            .LaunchService("Safe")
            .PrepareModsForLaunch(
                target,
                onValidated: () =>
                {
                    Assert.True(fixture.Fs.File.Exists(stale));
                    return Ok();
                }
            );

        Assert.True(result.IsSuccess);
        Assert.False(fixture.Fs.File.Exists(stale));
        Assert.True(fixture.Fs.File.Exists(Path.Combine(target, "fk.brres.Award")));
        Assert.True(fixture.Fs.File.Exists(Path.Combine(target, "0.MyMod.Award.szs")));
    }

    [Theory]
    [InlineData("AWARD.szs", false)]
    [InlineData("Nested/Award.SZS", false)]
    [InlineData("Nested/Award.SZS", true)]
    public async Task ManualAwardArchive_BlocksOnlyWhenItWouldRemain(string relativePath, bool enabled)
    {
        var fixture = new Fixture();
        var file = fixture.Write($"Target/{relativePath}", "manual");
        var target = Path.Combine(fixture.Paths.RootFolderPath, "Target");
        var service = enabled ? fixture.LaunchService("Safe") : fixture.LaunchService();

        var result = await service.PrepareModsForLaunch(target);

        Assert.True(result.IsFailure);
        Assert.Equal(MessageTranslation.Warning_AwardArchiveInPatches, result.Error.MessageTranslation);
        var (_, body) = MessageTranslationHelper.GetTranslationText(MessageTranslation.Warning_AwardArchiveInPatches);
        Assert.Contains(Path.GetFullPath(file), TranslationFunctions.tFormat(body!, result.Error.ExtraReplacements));
        Assert.True(fixture.Fs.File.Exists(file));
    }

    [Fact]
    public async Task UnreadablePatchFolder_StopsBeforeLaunch()
    {
        var fs = Substitute.For<IFileSystem>();
        fs.Directory.Exists("patches").Returns(true);
        fs.Directory.GetFiles("patches", "*", SearchOption.AllDirectories)
            .Returns(_ => throw new UnauthorizedAccessException("Access denied"));
        var manager = Substitute.For<IModManager>();
        manager.Mods.Returns(new ObservableCollection<Mod>());
        var service = new ModsLaunchService(manager, fs, Substitute.For<IModPaths>());
        var onValidated = Substitute.For<Func<OperationResult>>();

        var result = await service.PrepareModsForLaunch("patches", onValidated: onValidated);

        Assert.True(result.IsFailure);
        Assert.IsType<UnauthorizedAccessException>(result.Error.Exception);
        onValidated.DidNotReceive().Invoke();
    }

    [Fact]
    public async Task ManualAwardArchive_ExplicitCleanupAllowsLaunch()
    {
        var fixture = new Fixture();
        var file = fixture.Write("Target/Award.szs", "manual");

        var result = await fixture.LaunchService().PrepareModsForLaunch(Path.GetDirectoryName(file)!, true);

        Assert.True(result.IsSuccess);
        Assert.False(fixture.Fs.File.Exists(file));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedValidationCallback_LeavesPatchesUntouched(bool clear)
    {
        var fixture = new Fixture();
        fixture.Write("Mod/new.bin", "new");
        var existing = fixture.Write("Target/keep.bin", "manual");
        var service = clear ? fixture.LaunchService() : fixture.LaunchService("Mod");

        var result = await service.PrepareModsForLaunch(
            Path.GetDirectoryName(existing)!,
            clear,
            onValidated: () => Fail("Dolphin is still running")
        );

        Assert.True(result.IsFailure);
        Assert.Equal("keep.bin", Path.GetFileName(Assert.Single(fixture.Fs.Directory.GetFiles(Path.GetDirectoryName(existing)!))));
    }

    [Fact]
    public async Task LaunchPreparation_PreservesPriorityAndArchives_AndRemovesStaleFiles()
    {
        var fixture = new Fixture();
        var high = new Mod
        {
            Title = "High",
            Priority = 1,
            IsEnabled = true,
        };
        var low = new Mod
        {
            Title = "Low",
            Priority = 2,
            IsEnabled = true,
        };
        var disabled = new Mod { Title = "Disabled", Priority = 0 };
        fixture.Write("High/shared.bin", "high");
        fixture.Write("Low/shared.bin", "low");
        fixture.Write("Disabled/disabled.bin", "disabled");
        fixture.Write("High/High.ini", "metadata");
        fixture.Write("High/99.custom.tag.szs", "high archive");
        fixture.Write("Low/custom.tag.szs", "low archive");
        var target = fixture.Write("Target/stale.bin", "stale");
        target = Path.GetDirectoryName(target)!;
        var manager = Substitute.For<IModManager>();
        manager.Mods.Returns(new ObservableCollection<Mod> { high, low, disabled });
        var service = new ModsLaunchService(manager, fixture.Fs, fixture.Paths);
        var updates = new List<ModOperationProgress>();

        Assert.True((await service.PrepareModsForLaunch(target, progress: new CaptureProgress(updates.Add))).IsSuccess);

        Assert.Equal("high", fixture.Fs.File.ReadAllText(Path.Combine(target, "shared.bin")));
        Assert.Equal("high archive", fixture.Fs.File.ReadAllText(Path.Combine(target, "1.custom.tag.szs")));
        Assert.Equal("low archive", fixture.Fs.File.ReadAllText(Path.Combine(target, "2.custom.tag.szs")));
        Assert.Equal(3, fixture.Fs.Directory.GetFiles(target).Length);
        Assert.Equal(100, updates[^1].Percent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NoEnabledMods_ClearsOnlyWhenRequested(bool clear)
    {
        var fixture = new Fixture();
        var file = fixture.Write("Target/external.bin", "external");
        var manager = Substitute.For<IModManager>();
        manager.Mods.Returns(new ObservableCollection<Mod>());
        var service = new ModsLaunchService(manager, fixture.Fs, fixture.Paths);
        var target = Path.GetDirectoryName(file)!;
        Assert.True(await service.ShouldAskToClearTargetFolderAsync(target));

        Assert.True((await service.PrepareModsForLaunch(target, clear)).IsSuccess);

        Assert.Equal(!clear, fixture.Fs.File.Exists(file));
    }

    [Fact]
    public async Task LaunchWhileModsAreLoading_WaitsForThemInsteadOfTreatingThemAsMissing()
    {
        var fixture = new Fixture();
        fixture.Write("Custom/custom.bin", "mod");
        var target = Path.GetDirectoryName(fixture.Write("Target/old.bin", "old"))!;
        var loading = new TaskCompletionSource<OperationResult<ObservableCollection<Mod>>>();
        var installation = Substitute.For<IModInstallationService>();
        installation.LoadModsAsync().Returns(loading.Task);
        var manager = new ModManager(
            installation,
            Substitute.For<IModPatchConversionService>(),
            fixture.Fs,
            fixture.Paths,
            Substitute.For<IProcessLauncher>(),
            NullLogger<ModManager>.Instance
        );
        var service = new ModsLaunchService(manager, fixture.Fs, fixture.Paths);

        var reload = manager.ReloadAsync();
        var asking = service.ShouldAskToClearTargetFolderAsync(target);
        var preparing = service.PrepareModsForLaunch(target);
        Assert.False(asking.IsCompleted);
        Assert.False(preparing.IsCompleted);
        loading.SetResult(
            new ObservableCollection<Mod>
            {
                new() { Title = "Custom", IsEnabled = true },
            }
        );

        Assert.True((await reload).IsSuccess);
        Assert.False(await asking);
        Assert.True((await preparing).IsSuccess);
        Assert.Equal("mod", fixture.Fs.File.ReadAllText(Path.Combine(target, "custom.bin")));
    }

    [Fact]
    public async Task LaunchAfterReloadThrew_LoadsTheModsAgain()
    {
        var fixture = new Fixture();
        fixture.Write("Custom/custom.bin", "mod");
        var target = Path.Combine(fixture.Paths.RootFolderPath, "Target");
        var installation = Substitute.For<IModInstallationService>();
        installation
            .LoadModsAsync()
            .Returns(
                _ => throw new IOException("unreadable"),
                _ => new ObservableCollection<Mod>
                {
                    new() { Title = "Custom", IsEnabled = true },
                }
            );
        var manager = new ModManager(
            installation,
            Substitute.For<IModPatchConversionService>(),
            fixture.Fs,
            fixture.Paths,
            Substitute.For<IProcessLauncher>(),
            NullLogger<ModManager>.Instance
        );
        await Assert.ThrowsAsync<IOException>(manager.ReloadAsync);

        Assert.True((await new ModsLaunchService(manager, fixture.Fs, fixture.Paths).PrepareModsForLaunch(target)).IsSuccess);

        Assert.Equal("mod", fixture.Fs.File.ReadAllText(Path.Combine(target, "custom.bin")));
    }

    [Fact]
    public async Task ArchiveInstallation_RoundTripsMetadataAndNestedContentsWithoutUi()
    {
        var fixture = new Fixture();
        var archive = fixture.Archive("nested/file.bin", "payload");
        var service = new ModInstallationService(fixture.Fs, fixture.Paths);
        var updates = new List<ModOperationProgress>();

        var result = await service.InstallModFromFileAsync(archive, "Imported", 7, "Author", 123, new CaptureProgress(updates.Add));

        Assert.True(result.IsSuccess);
        Assert.Equal(
            "payload",
            fixture.Fs.File.ReadAllText(Path.Combine(fixture.Paths.GetModDirectoryPath("Imported"), "nested", "file.bin"))
        );
        var loaded = await service.LoadModsAsync();
        Assert.True(loaded.IsSuccess);
        var mod = Assert.Single(loaded.Value);
        Assert.Equal("Imported", mod.Title);
        Assert.Equal("Author", mod.Author);
        Assert.Equal(123, mod.ModID);
        Assert.Equal(7, mod.Priority);
        Assert.True(mod.IsEnabled);
        Assert.Equal(100, updates[^1].Percent);
    }

    [Fact]
    public async Task ArchiveTraversal_ReturnsFailureWithoutWritingOutsideModDirectory()
    {
        var fixture = new Fixture();
        var archive = fixture.Archive("../escaped.bin", "payload");
        var service = new ModInstallationService(fixture.Fs, fixture.Paths);

        var result = await service.InstallModFromFileAsync(archive, "Imported", 1);

        Assert.True(result.IsFailure);
        Assert.False(fixture.Fs.File.Exists(Path.Combine(fixture.Paths.RootFolderPath, "escaped.bin")));
        Assert.False(fixture.Fs.File.Exists(Path.Combine(fixture.Paths.GetModDirectoryPath("Imported"), "Imported.ini")));
    }

    [Fact]
    public async Task ImportLooseFiles_ReportsBothPhases_AndDeletesItsTemporaryArchive()
    {
        var fixture = new Fixture();
        var source = fixture.Write("Source/payload.bin", "payload");
        var service = new ModInstallationService(fixture.Fs, fixture.Paths);
        var manager = new ModManager(
            service,
            Substitute.For<IModPatchConversionService>(),
            fixture.Fs,
            fixture.Paths,
            Substitute.For<IProcessLauncher>(),
            NullLogger<ModManager>.Instance
        );
        var updates = new List<ModOperationProgress>();

        Assert.True((await manager.ImportModFilesAsync([source], "Imported", new CaptureProgress(updates.Add))).IsSuccess);

        Assert.Equal("Imported", Assert.Single(manager.Mods).Title);
        Assert.Contains(updates, update => update.Stage == ModOperationStage.Preparing);
        Assert.Contains(updates, update => update.Stage == ModOperationStage.Extracting);
        Assert.Empty(fixture.Fs.Directory.GetFiles(Path.GetTempPath(), "WheelWizard-*.zip"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Conversion_CancellationPreservesOriginalFiles(bool cancelDuringReplacement)
    {
        var fixture = new Fixture();
        var original = fixture.Write("Original/unknown.szs", "unchanged");
        var metadata = fixture.Write("Original/Original.ini", "metadata");
        var service = new ModPatchConversionService(
            Substitute.For<ISzsPatchConverter>(),
            NullLogger<ModPatchConversionService>.Instance,
            fixture.Fs,
            fixture.Paths,
            Substitute.For<IGameBaselineStore>()
        );
        using var cancellation = new CancellationTokenSource();
        if (!cancelDuringReplacement)
            cancellation.Cancel();
        var progress = new CaptureProgress(update =>
        {
            if (update.Stage == ModOperationStage.Applying)
                cancellation.Cancel();
        });

        var result = await service.ConvertToPatchesAsync(new Mod { Title = "Original" }, cancellation.Token, progress);

        Assert.True(result.IsFailure);
        Assert.Equal("unchanged", fixture.Fs.File.ReadAllText(original));
        Assert.Equal("metadata", fixture.Fs.File.ReadAllText(metadata));
        Assert.Empty(fixture.Fs.Directory.GetDirectories(fixture.Paths.RootFolderPath, "*.patch-conversion-backup-*"));
    }

    private sealed class CaptureProgress(Action<ModOperationProgress> report) : IProgress<ModOperationProgress>
    {
        public void Report(ModOperationProgress value) => report(value);
    }

    private sealed class Fixture
    {
        public MockFileSystem Fs { get; } = new();
        public IModPaths Paths { get; }

        public Fixture()
        {
            var location = Substitute.For<IApplicationDataLocation>();
            location.DirectoryPath.Returns(Path.Combine(Path.GetTempPath(), "mod-tests", Guid.NewGuid().ToString("N")));
            Paths = new ModPaths(location, Fs);
            Fs.Directory.CreateDirectory(Paths.RootFolderPath);
            Fs.Directory.CreateDirectory(Path.GetTempPath());
        }

        public string Write(string relative, string contents)
        {
            var file = Path.Combine(Paths.RootFolderPath, relative);
            Fs.Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            Fs.File.WriteAllText(file, contents);
            return file;
        }

        public ModsLaunchService LaunchService(params string[] enabled)
        {
            var manager = Substitute.For<IModManager>();
            var mods = new ObservableCollection<Mod>(
                enabled.Select(title => new Mod
                {
                    Title = title,
                    IsEnabled = true,
                    Priority = 0,
                })
            );
            mods.Add(new Mod { Title = "Disabled", IsEnabled = false });
            manager.Mods.Returns(mods);
            return new ModsLaunchService(manager, Fs, Paths);
        }

        public string Archive(string entryName, string contents)
        {
            var path = Path.Combine(Path.GetTempPath(), "input.zip");
            using var stream = Fs.File.Create(path);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
            using var writer = new StreamWriter(archive.CreateEntry(entryName).Open());
            writer.Write(contents);
            return path;
        }
    }
}
