using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Rendering.Composition;
using WheelWizard.Views.Shell.Startup;

namespace WheelWizard.Views.Shell;

public interface IMainWindowService
{
    Task ShowAsync(IClassicDesktopStyleApplicationLifetime desktop, CancellationToken cancellationToken = default);
}

public sealed class MainWindowService(Func<Layout> createWindow) : IMainWindowService
{
    private static readonly TimeSpan FirstFrameLimit = TimeSpan.FromSeconds(3);

    /// <summary>Shows the window once its first page is drawn; anything that needs the internet fills in afterwards.</summary>
    public async Task ShowAsync(IClassicDesktopStyleApplicationLifetime desktop, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var splash = desktop.MainWindow as SplashWindow;
        var window = createWindow();
        desktop.MainWindow = window;
        window.OpenInitialPage();
        // The system would show the window right away, before there is anything in it.
        WindowCloak.Set(window, cloaked: true);
        window.Show();
        desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
        await WaitForFirstFrameAsync(window, cancellationToken);
        WindowCloak.Set(window, cloaked: false);
        splash?.Close();
        window.Activate();
        await window.WaitUntilLoadedAsync(cancellationToken);
    }

    private static async Task WaitForFirstFrameAsync(Window window, CancellationToken cancellationToken)
    {
        if (ElementComposition.GetElementVisual(window)?.Compositor is not { } compositor)
            return;

        try
        {
            await DrawFrameAsync().WaitAsync(FirstFrameLimit, cancellationToken);
        }
        catch (TimeoutException)
        {
            Serilog.Log.Warning("The main window has not drawn a frame in time; showing it anyway");
        }

        async Task DrawFrameAsync()
        {
            await compositor.RequestCompositionBatchCommitAsync().Rendered;
            // A drawn frame only reaches the screen with the next render tick.
            await compositor.RequestCommitAsync();
        }
    }
}
