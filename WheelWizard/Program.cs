using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Logging;
using Avalonia.Threading;
using Serilog;
using Testably.Abstractions;
using WheelWizard.ApplicationData;
using WheelWizard.ApplicationIntegration;
using WheelWizard.ApplicationLifecycle;
using WheelWizard.ApplicationLifecycle.Logging;
using WheelWizard.MiiImages.Views;
using WheelWizard.Settings;
using WheelWizard.Shared.Platform;
using WheelWizard.Shared.Services;
using WheelWizard.Views;
using WheelWizard.Views.Shell;
using WheelWizard.Views.Shell.Startup;

namespace WheelWizard;

// ReSharper disable once ClassNeverInstantiated.Global
public class Program : IDesignerEntryPoint
{
    // Long enough for a copy that an update or an elevation restart replaces to finish exiting.
    private static readonly TimeSpan InstanceWaitTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CompositionWaitTimeout = TimeSpan.FromSeconds(5);

    [STAThread]
    public static void Main(string[] args)
    {
        using var instance = SingleInstance.Acquire(args, InstanceWaitTimeout);
        if (instance.Role != SingleInstanceRole.Primary)
        {
            // On a handover the running copy brings its window forward and handles the arguments.
            if (instance.Role == SingleInstanceRole.Unresponsive)
                ShowAlreadyRunning(args);
            return;
        }

        // Runs while Avalonia starts the window system and graphics on this thread.
        var composition = Task.Run(() => ComposeServices(instance));
        try
        {
            var builder = CreateWheelWizardApp(async () =>
            {
                var serviceProvider = await composition;
                // The UI thread has a culture of its own. Set it in a separate call, since an async method loses it again on return.
                await Dispatcher.UIThread.InvokeAsync(
                    serviceProvider.GetRequiredService<ISettingsLocalizationService>().ApplyCurrentLanguage
                );
                Logger.Sink = serviceProvider.GetRequiredService<AvaloniaLoggerAdapter>();
                var app = (App)Application.Current!;
                app.LoadVisualResources();
                serviceProvider.GetRequiredService<MiiControlThemes>().Install(app.Resources);
                serviceProvider.GetRequiredService<WindowAppearance>().Install(app.Resources);
                return serviceProvider.GetRequiredService<IDesktopStartup>();
            });

            // Start the application
            builder.StartWithClassicDesktopLifetime(args);
        }
        catch (Exception e)
        {
            // The log opens during composition.
            Task.WaitAny([composition], CompositionWaitTimeout);
            Log.Error(e, "Application start failed");
        }
        finally
        {
            if (composition.IsCompletedSuccessfully)
                composition.Result.Dispose();
            Log.CloseAndFlush();
        }
    }

    private static ServiceProvider ComposeServices(IInstanceActivations instance)
    {
        // Resolve paths before any application-data or logging work.
        SetupWorkingDirectory();
        var applicationData = ApplicationDataComposition.CreateLocation(new RealFileSystem(), new RuntimeEnvironment());
        var logFiles = new ApplicationLogFiles(applicationData, new LogFileFactory(new RealFileSystem()));
        Log.Logger = CreateLoggerWithRecovery(applicationData, logFiles);
        ApplicationLogging.LogStartup(Log.Logger);
        RegisterGlobalExceptionLogging();
        var services = new ServiceCollection();
        services.AddSingleton(instance);
        services.AddWheelWizardServices(applicationData);
        services.AddSingleton(logFiles);
        var serviceProvider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        Setup(serviceProvider);
        return serviceProvider;
    }

    private static void ShowAlreadyRunning(string[] args)
    {
        try
        {
            BuildAvaloniaApp()
                .Start(
                    (app, _) =>
                    {
                        var close = new Button { Content = t("action.ok"), HorizontalAlignment = HorizontalAlignment.Right };
                        var window = new Window
                        {
                            Title = t("message_warning.already_running.title"),
                            SizeToContent = SizeToContent.WidthAndHeight,
                            CanResize = false,
                            WindowStartupLocation = WindowStartupLocation.CenterScreen,
                            Content = new StackPanel
                            {
                                Margin = new(24),
                                Spacing = 16,
                                MaxWidth = 420,
                                Children =
                                {
                                    new TextBlock
                                    {
                                        Text = t("message_warning.already_running.title"),
                                        FontWeight = Avalonia.Media.FontWeight.SemiBold,
                                    },
                                    new TextBlock
                                    {
                                        Text = t("message_warning.already_running.extra"),
                                        TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                                    },
                                    close,
                                },
                            },
                        };
                        close.Click += (_, _) => window.Close();
                        window.Show();
                        app.Run(window);
                    },
                    args
                );
        }
        catch (Exception e)
        {
            Console.WriteLine(e);
        }
    }

    // X11 must opt in to drawn decorations for our extended title bars.
#pragma warning disable AVALONIA_X11_CSD
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder
            .Configure<App>()
            .UsePlatformDetect()
            .With(new X11PlatformOptions { EnableDrawnDecorations = true })
            .With(MacOptions)
            .WithInterFont();
#pragma warning restore AVALONIA_X11_CSD

    /// <summary>
    /// macOS defaults to Metal, but the realtime Mii view draws with OpenGL and can only share the compositor's
    /// context when that is OpenGL too. Metal stays as a fallback for systems without OpenGL.
    /// </summary>
    private static AvaloniaNativePlatformOptions MacOptions =>
        new()
        {
            RenderingMode = [AvaloniaNativeRenderingMode.OpenGl, AvaloniaNativeRenderingMode.Metal, AvaloniaNativeRenderingMode.Software],
        };

    /// <summary>
    /// Creates the logger, resetting the application data location once when its logs directory is unusable.
    /// </summary>
    private static Serilog.Core.Logger CreateLoggerWithRecovery(IApplicationDataLocation applicationData, ApplicationLogFiles logFiles)
    {
        try
        {
            return ApplicationLogging.CreateLogger(logFiles);
        }
        catch (Exception e)
        {
            Console.WriteLine(e);
            Console.WriteLine("Resetting the Wheel Wizard directory due to an error");
            var resetWasSuccessful = applicationData.TryReset(out var errorMessage);
            if (!string.IsNullOrWhiteSpace(errorMessage))
                Console.WriteLine($"Error message recorded when the Wheel Wizard directory was reset: {errorMessage}");
            if (!resetWasSuccessful)
                throw;

            // Retry only once, against the location the reset restored.
            return ApplicationLogging.CreateLogger(logFiles);
        }
    }

    private static void RegisterGlobalExceptionLogging()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
            {
                Log.Fatal(ex, "Unhandled application exception.");
                return;
            }

            Log.Fatal("Unhandled application exception object: {ExceptionObject}", e.ExceptionObject);
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error(e.Exception, "Unobserved task exception.");
            e.SetObserved();
        };
    }

    /// <summary>
    /// Configures the WheelWizard application.
    /// </summary>
    private static AppBuilder CreateWheelWizardApp(Func<Task<IDesktopStartup>> createStartup)
    {
        var isFlatpak = new RuntimeEnvironment().IsFlatpakSandboxed(new RealFileSystem());
        var flatpakAppId = isFlatpak ? Environment.GetEnvironmentVariable("FLATPAK_ID") : null;
#pragma warning disable AVALONIA_X11_CSD
        var x11Options = new X11PlatformOptions { EnableDrawnDecorations = true };
#pragma warning restore AVALONIA_X11_CSD
        x11Options.WmClass = flatpakAppId ?? x11Options.WmClass;
        var builder = AppBuilder
            .Configure(() => new App(createStartup))
            .UsePlatformDetect()
            .With(x11Options)
            .With(MacOptions)
            .WithInterFont();

        // https://docs.avaloniaui.net/docs/platform-specific-guides/linux#enabling-the-wayland-backend
        // NOTE: UseWayland() will prevent fallback to X11.
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") is not null)
        {
#pragma warning disable AVALONIA_WAYLAND_FORCE_CSD
            var waylandOptions = new WaylandPlatformOptions { ForceDrawnDecorations = true };
#pragma warning restore AVALONIA_WAYLAND_FORCE_CSD
            waylandOptions.AppId = flatpakAppId ?? waylandOptions.AppId;
            builder = builder.With(waylandOptions).UseWayland();
        }

        return builder;
    }

    private static void SetupWorkingDirectory()
    {
        var fileSystem = new RealFileSystem();
        if (new RuntimeEnvironment().IsFlatpakSandboxed(fileSystem))
        {
            // In this case, we would not want executable directory-relative paths, since this is in `/app/bin`.
            // We are going to use the home directory instead (this should be the original working directory anyway).
            Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }
        else
        {
            // Resolve all relative paths based on the WheelWizard executable's directory by default
            var executableDirectory = fileSystem.Path.GetDirectoryName(Environment.ProcessPath);
            if (!string.IsNullOrWhiteSpace(executableDirectory))
                Environment.CurrentDirectory = executableDirectory;
        }

        // Enable overriding this base/working directory through the `WW_BASEDIR` environment variable
        // (this can be relative to the default WheelWizard working directory as well).
        // This override also influences the `portable-ww.txt` portability check.
        var whWzBaseDir = Environment.GetEnvironmentVariable("WW_BASEDIR") ?? string.Empty;
        try
        {
            var whWzBaseDirAbsolute = fileSystem.Path.GetFullPath(whWzBaseDir);
            Environment.CurrentDirectory = whWzBaseDirAbsolute;
        }
        catch
        {
            // Keep the default base/working directory
        }
    }

    private static void Setup(IServiceProvider serviceProvider)
    {
        serviceProvider.GetRequiredService<ISettingsStartupInitializer>().Initialize();
        var registration = serviceProvider.GetRequiredService<IUrlProtocolRegistration>().EnsureRegistered(Environment.ProcessPath);
        if (registration.IsFailure)
            Log.Warning(registration.Error.Exception, "URL protocol registration failed: {Message}", registration.Error.Message);
    }
}
