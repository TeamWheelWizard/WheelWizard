using System.ComponentModel;
using Testably.Abstractions;
using WheelWizard.CrashReporting;
using WheelWizard.CustomDistributions;
using WheelWizard.Launching;
using WheelWizard.Models.Enums;
using WheelWizard.Settings;
using WheelWizard.Shared.Calendar;
using WheelWizard.Shared.MessageTranslations;
using WheelWizard.Views.Components;

namespace WheelWizard.Views.Shell.ViewModels;

public sealed record HomeLaunchPrompt(string MainText, string ExtraText, string YesText, string NoText);

public interface IHomePresentation
{
    void ShowError(OperationError error);

    /// <summary>Shows a failed WiiCompiled install or update with ways to report it: upload the log and create an issue.</summary>
    void ShowRecompSetupError(OperationError error);

    /// <summary>Shows a game crash with the option to upload its crash log, and waits until it is closed.</summary>
    Task ShowCrashReportAsync(CrashReport report);
    void OpenSettings();
    void SetCloseGuarded(bool guarded);
    Task ShowLaunchPromptAsync(HomeLaunchPrompt prompt);
}

public sealed class HomeViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly ILauncher _launcher;
    private readonly IDolphinLaunchService _dolphin;
    private readonly ISettingsManager _settings;
    private readonly IHomePresentation _presentation;
    private readonly ISeasonalCalendar _calendar;
    private readonly IRandomSystem _random;
    private readonly TimeProvider _time;
    private readonly IRetroRewindBackgroundInstall _backgroundInstall;
    private readonly ICrashReportCollector _crashReports;
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private readonly CancellationTokenSource _lifetime = new();
    private int _refreshGeneration;
    private string? _repairMessage;
    private bool _disposed;
    private bool _busy;
    private WheelWizardStatus _status = WheelWizardStatus.Loading;

    public HomeViewModel(
        ILauncherProvider launchers,
        IDolphinLaunchService dolphin,
        ISettingsManager settings,
        IHomePresentation presentation,
        ISeasonalCalendar calendar,
        IRandomSystem random,
        TimeProvider time,
        IRetroRewindBackgroundInstall backgroundInstall,
        ICrashReportCollector crashReports
    )
    {
        _crashReports = crashReports;
        _backgroundInstall = backgroundInstall;
        _backgroundInstall.Changed += BackgroundInstall_OnChanged;
        _launcher = launchers.GetActiveLauncher();
        _dolphin = dolphin;
        _settings = settings;
        _presentation = presentation;
        _calendar = calendar;
        _random = random;
        _time = time;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? MainActionStarted;
    public WheelWizardStatus Status => _status;
    public bool IsBusy => _busy;
    public bool IsInteractable => !_busy && !_disposed;

    /// <summary>The onboarding's Retro Rewind download is still running; Play waits for it.</summary>
    public bool IsBackgroundInstalling => _backgroundInstall.IsRunning;

    /// <summary>What stops a setup from playing right now, e.g. a Dolphin folder on an unplugged drive; <see langword="null"/> when nothing does.</summary>
    public string? RepairMessage => _repairMessage;
    public bool IsRepairVisible => _repairMessage is not null;
    public bool IsDolphinVisible => !_settings.IsRecompModeActive();
    public bool AnimationsEnabled => _settings.Get<bool>(_settings.ENABLE_ANIMATIONS);
    public string GameTitle => _launcher.GameTitle == "Retro Rewind" && _calendar.IsAprilFirst ? "Retro Beefbai" : _launcher.GameTitle;
    public bool CanExecuteMain =>
        IsInteractable
        && !IsBackgroundInstalling
        && _status
            is WheelWizardStatus.NoServerButInstalled
                or WheelWizardStatus.NoDolphin
                or WheelWizardStatus.ConfigNotFinished
                or WheelWizardStatus.NotInstalled
                or WheelWizardStatus.OutOfDate
                or WheelWizardStatus.Ready;
    public bool CanLaunchDolphin =>
        IsInteractable
        && IsDolphinVisible
        && _settings.PathsSetupCorrectly()
        && _status is not (WheelWizardStatus.Loading or WheelWizardStatus.NoDolphin or WheelWizardStatus.NoDolphinExtension);

    public string ButtonText =>
        IsBackgroundInstalling
            ? t("onboarding.rr_installing_button", new { percent = _backgroundInstall.Percent })
            : _status switch
            {
                WheelWizardStatus.NoServer => t("state.no_server"),
                WheelWizardStatus.NoDolphinExtension => t("state.no_dolphin_extension"),
                WheelWizardStatus.NoRecompExtension => t("state.no_recomp_extension"),
                WheelWizardStatus.NoServerButInstalled => t("action.play_offline"),
                WheelWizardStatus.NoDolphin => "Dolphin not setup",
                WheelWizardStatus.ConfigNotFinished => t("state.config_not_finished"),
                WheelWizardStatus.NotInstalled => t("action.install"),
                WheelWizardStatus.OutOfDate => t("action.update"),
                WheelWizardStatus.Ready => t("action.play"),
                _ => t("state.loading"),
            };

    public ActionButtonTone ButtonTone =>
        _status switch
        {
            WheelWizardStatus.NoServer or WheelWizardStatus.NoRecompExtension or WheelWizardStatus.NoDolphinExtension =>
                ActionButtonTone.Danger,
            WheelWizardStatus.Ready => ActionButtonTone.Brand,
            WheelWizardStatus.Loading => ActionButtonTone.Secondary,
            _ => ActionButtonTone.Primary,
        };

    public bool IsLoading => IsBusy || IsBackgroundInstalling || Status == WheelWizardStatus.Loading;

    public string IconName =>
        _status switch
        {
            WheelWizardStatus.NoServer or WheelWizardStatus.NoRecompExtension or WheelWizardStatus.NoDolphinExtension => "RoadError",
            WheelWizardStatus.NoServerButInstalled or WheelWizardStatus.Ready => "Play",
            WheelWizardStatus.NoDolphin or WheelWizardStatus.ConfigNotFinished => "Settings",
            WheelWizardStatus.NotInstalled or WheelWizardStatus.OutOfDate => "Download",
            _ => string.Empty,
        };

    public async Task RefreshAsync()
    {
        if (_disposed)
            return;
        var generation = ++_refreshGeneration;
        _status = WheelWizardStatus.Loading;
        NotifyStateChanged();
        WheelWizardStatus status;
        try
        {
            status = await _launcher.GetCurrentStatus();
        }
        catch (Exception ex)
        {
            status = WheelWizardStatus.NoServer;
            if (!_disposed && generation == _refreshGeneration)
                _presentation.ShowError(new OperationError { Message = "Failed to check game status.", Exception = ex });
        }
        var repairMessage = status is WheelWizardStatus.NoDolphin or WheelWizardStatus.ConfigNotFinished
            ? await Task.Run(GetRepairMessage)
            : null;
        if (_disposed || generation != _refreshGeneration)
            return;
        _status = status;
        _repairMessage = repairMessage;
        NotifyStateChanged();
    }

    public void OpenSettings() => _presentation.OpenSettings();

    private string? GetRepairMessage()
    {
        try
        {
            var report = _settings.ValidateCorePathSettings();
            if (report is not { IsSuccess: true })
                return null;
            var codes = report.Value.Issues.Select(issue => issue.Code).ToHashSet();
            // A missing Dolphin usually takes its user folder with it, so that is the one to name.
            if (codes.Contains(SettingsValidationCode.InvalidDolphinLocation))
                return t("onboarding.repair_dolphin");
            if (codes.Contains(SettingsValidationCode.InvalidUserFolderPath))
                return t("onboarding.repair_user_folder");
            if (codes.Contains(SettingsValidationCode.InvalidGameLocation))
                return t("onboarding.repair_game");
            return null;
        }
        catch
        {
            // The banner only explains the Settings button; it must never break Home.
            return null;
        }
    }

    public async Task ExecuteMainAsync()
    {
        if (!CanExecuteMain)
            return;
        var action = _status;
        var setup = action is WheelWizardStatus.NotInstalled or WheelWizardStatus.OutOfDate;
        await RunActionAsync(
            async () =>
            {
                if (_calendar.IsAprilFirst && action is WheelWizardStatus.Ready or WheelWizardStatus.NoServerButInstalled)
                    await ShowAprilFirstPromptsAsync();
                MainActionStarted?.Invoke(this, EventArgs.Empty);
                if (action is WheelWizardStatus.NoDolphin or WheelWizardStatus.ConfigNotFinished)
                {
                    _presentation.OpenSettings();
                    return Ok();
                }
                return action switch
                {
                    WheelWizardStatus.NotInstalled => await _launcher.Install(),
                    WheelWizardStatus.OutOfDate => await _launcher.Update(),
                    _ => await LaunchAsync(),
                };
            },
            setup
        );
    }

    // Dolphin owns its preflight choices and launch-error dialogs; only unexpected exceptions need Home's error handling.
    public Task LaunchDolphinAsync() =>
        CanLaunchDolphin ? RunActionAsync(() => _dolphin.LaunchDolphin(), setup: false, showResultErrors: false) : Task.CompletedTask;

    private async Task RunActionAsync(Func<Task<OperationResult>> action, bool setup, bool showResultErrors = true)
    {
        _busy = true;
        ++_refreshGeneration;
        NotifyStateChanged();
        var started = _time.GetTimestamp();
        try
        {
            if (setup)
                _presentation.SetCloseGuarded(true);
            var result = await action();
            if (showResultErrors && result.IsFailure && !_disposed)
                ShowActionError(result.Error, setup);
        }
        catch (Exception ex)
        {
            if (!_disposed)
                ShowActionError(new OperationError { Message = "The requested game operation failed.", Exception = ex }, setup);
        }
        finally
        {
            if (setup)
                _presentation.SetCloseGuarded(false);
            var remaining = TimeSpan.FromSeconds(2) - _time.GetElapsedTime(started);
            try
            {
                if (remaining > TimeSpan.Zero && !_disposed)
                    await Task.Delay(remaining, _time, _lifetime.Token);
            }
            catch (OperationCanceledException) when (_disposed) { }
            _busy = false;
            if (!_disposed)
                await RefreshAsync();
        }
    }

    /// <summary>
    /// A WiiCompiled launch only returns once the game exits. If the game crashed meanwhile, its crash summary replaces the
    /// plain "exited with code" error with the crash dialog and its upload option.
    /// </summary>
    private async Task<OperationResult> LaunchAsync()
    {
        var launchedAt = _time.GetUtcNow();
        var result = await _launcher.Launch();
        if (!_settings.IsRecompModeActive() || _disposed)
            return result;

        var crash = await Task.Run(() => _crashReports.FindWiiCompiledCrash(launchedAt));
        if (crash is null)
            return result;
        await _presentation.ShowCrashReportAsync(crash);
        return Ok();
    }

    private void ShowActionError(OperationError error, bool setup)
    {
        // Only a real WiiCompiled install or update failure is worth reporting; a cancellation or another warning is not.
        var reportable = error.MessageTranslation is not { } translation || translation >= MessageTranslation.Error_StanderdError;
        if (setup && reportable && _settings.IsRecompModeActive())
            _presentation.ShowRecompSetupError(error);
        else
            _presentation.ShowError(error);
    }

    private async Task ShowAprilFirstPromptsAsync()
    {
        HomeLaunchPrompt[] prompts =
        [
            new("You wanna start the game?", "This feels suspiciously productive.", "Yeah", "Nah"),
            new("Eeeeh not feeling like it", "Try asking a little nicer next time.", "Please", "Whatever"),
            new("Launch Retro Beefbai?", "I am consulting the ancient wheel.", "Do it", "Nope"),
            new("You again?", "The game is pretending not to notice you.", "Open it", "Leave it"),
            new("Starting the game already?", "That was fast. Almost too fast.", "Fine", "Hold on"),
        ];
        _random.Random.Shared.Shuffle(prompts);
        foreach (var prompt in prompts.Take(4))
            await _presentation.ShowLaunchPromptAsync(prompt);
    }

    private void NotifyStateChanged() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

    private void BackgroundInstall_OnChanged(object? sender, EventArgs e)
    {
        void Apply()
        {
            if (_disposed)
                return;
            if (_backgroundInstall.IsRunning)
                NotifyStateChanged();
            else
                _ = RefreshAsync();
        }

        if (_context is null)
            Apply();
        else
            _context.Post(_ => Apply(), null);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _backgroundInstall.Changed -= BackgroundInstall_OnChanged;
        ++_refreshGeneration;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
