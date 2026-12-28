using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NSubstitute;
using Testably.Abstractions;
using WheelWizard.GameBanana;
using WheelWizard.GameBanana.Domain;
using WheelWizard.Mods;
using WheelWizard.Mods.Views.Dialogs;
using WheelWizard.Shared;
using WheelWizard.Shared.Downloads;
using WheelWizard.Views.Components;
using WheelWizard.Views.Dialogs;

namespace WheelWizard.UI.Test;

public class ModFileSelectionTests
{
    [AvaloniaFact]
    public async Task SingleFileMod_DownloadsDirectlyWithoutFilePicker()
    {
        var (content, downloads, _, directory) = CreateFixture();
        var mod = ModTestFixture.CreateMod(10, "Single file mod");
        mod.Files =
        [
            new GameBananaModFiles
            {
                FileName = "only.zip",
                FileSize = 2048,
                DownloadUrl = "https://example.com/only.zip",
            },
        ];
        SetCurrentMod(content, mod);
        string? requestedUrl = null;
        var started = new TaskCompletionSource();
        var finished = new TaskCompletionSource<OperationResult<string>>();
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
                requestedUrl = call.ArgAt<string>(0);
                started.SetResult();
                return finished.Task;
            });
        using var owner = new UiTestHost();
        owner.Body.Child = content;
        owner.Show();
        try
        {
            var install = InvokeInstall(content);
            ClickYes(owner);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal("https://example.com/only.zip", requestedUrl);
            owner.Close();
            finished.SetResult(new OperationError { Message = "stop" });
            await install.WaitAsync(TimeSpan.FromSeconds(2));
        }
        finally
        {
            owner.Close();
            Cleanup(directory);
        }
    }

    [AvaloniaFact]
    public async Task MultiFileMod_SelectingSecondFile_DownloadsSecondUrl()
    {
        var (content, downloads, _, directory) = CreateFixture();
        var mod = ModTestFixture.CreateMod(11, "Multi file mod");
        mod.Files =
        [
            new GameBananaModFiles
            {
                FileName = "default.zip",
                FileSize = 1024,
                DownloadUrl = "https://example.com/default.zip",
            },
            new GameBananaModFiles
            {
                FileName = "alt_color.zip",
                FileSize = 5 * 1024 * 1024,
                DownloadUrl = "https://example.com/alt.zip",
            },
        ];
        SetCurrentMod(content, mod);
        string? requestedUrl = null;
        var started = new TaskCompletionSource();
        var finished = new TaskCompletionSource<OperationResult<string>>();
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
                requestedUrl = call.ArgAt<string>(0);
                started.SetResult();
                return finished.Task;
            });
        using var owner = new UiTestHost();
        owner.Body.Child = content;
        owner.Show();
        try
        {
            var install = InvokeInstall(content);
            ClickYes(owner);
            var picker = Assert.IsType<ModContent.ModFilePickerModal>(owner.Modals.TopModal);
            Assert.Equal(2, picker.FileButtons.Count);
            picker.FileButtons[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal("https://example.com/alt.zip", requestedUrl);
            owner.Close();
            finished.SetResult(new OperationError { Message = "stop" });
            await install.WaitAsync(TimeSpan.FromSeconds(2));
        }
        finally
        {
            owner.Close();
            Cleanup(directory);
        }
    }

    [AvaloniaFact]
    public async Task MultiFileMod_CancelPicker_SkipsDownloadAndSuccessDialog()
    {
        var (content, downloads, gameBanana, directory) = CreateFixture();
        var mod = ModTestFixture.CreateMod(12, "Cancel mod");
        mod.Files =
        [
            new GameBananaModFiles
            {
                FileName = "first.zip",
                FileSize = 100,
                DownloadUrl = "https://example.com/first.zip",
            },
            new GameBananaModFiles
            {
                FileName = "second.zip",
                FileSize = 200,
                DownloadUrl = "https://example.com/second.zip",
            },
        ];
        SetCurrentMod(content, mod);
        using var owner = new UiTestHost();
        owner.Body.Child = content;
        owner.Show();
        try
        {
            var install = InvokeInstall(content);
            ClickYes(owner);
            var picker = Assert.IsType<ModContent.ModFilePickerModal>(owner.Modals.TopModal);
            picker.CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await install.WaitAsync(TimeSpan.FromSeconds(2));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.False(owner.Modals.HasModals);
            Assert.Empty(downloads.ReceivedCalls());
            Assert.Empty(gameBanana.ReceivedCalls());
        }
        finally
        {
            owner.Close();
            Cleanup(directory);
        }
    }

    private static (
        ModContent Content,
        IDownloadService Downloads,
        IGameBananaSingletonService GameBanana,
        string Directory
    ) CreateFixture()
    {
        var downloads = Substitute.For<IDownloadService>();
        var gameBanana = Substitute.For<IGameBananaSingletonService>();
        var paths = Substitute.For<IModPaths>();
        var directory = Path.Combine(Path.GetTempPath(), "wheelwizard-file-picker-test-" + Guid.NewGuid());
        paths.DownloadFolderPath.Returns(directory);
        var content = new ModContent(
            new RealFileSystem(),
            Substitute.For<IModManager>(),
            gameBanana,
            downloads,
            Substitute.For<IGameBananaMediaService>(),
            paths,
            Substitute.For<IModOperationPresentation>()
        );
        return (content, downloads, gameBanana, directory);
    }

    private static void SetCurrentMod(ModContent content, GameBananaModDetails mod) =>
        typeof(ModContent).GetProperty("CurrentMod", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(content, mod);

    private static Task InvokeInstall(ModContent content) =>
        (Task)
            typeof(ModContent).GetMethod("InstallCurrentModAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(content, null)!;

    private static void ClickYes(UiTestHost owner)
    {
        var question = Assert.IsType<YesNoWindow>(owner.Modals.TopModal);
        question.FindControl<ActionButton>("YesButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void Cleanup(string directory)
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, true);
    }
}
