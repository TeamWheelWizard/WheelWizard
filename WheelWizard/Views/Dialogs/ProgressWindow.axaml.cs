using System.Diagnostics;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MiiAnim.Core.Rig;
using WheelWizard.MiiAnimations;
using WheelWizard.MiiAnimations.Playback;
using WheelWizard.MiiImages.Views;
using WheelWizard.Views.Dialogs.Base;
using WheelWizard.Views.Shell;

namespace WheelWizard.Views.Dialogs;

public partial class ProgressWindow : ModalContent
{
    private const double EtaWarmupSeconds = 5;
    private const double EtaIncreaseSmoothingSeconds = 5;
    private const double EtaDecreaseSmoothingSeconds = 30;
    private const double InitialSecondsPerRemainingPercent = 2;

    private readonly Stopwatch _stopwatch = new();
    private readonly object _progressLock = new();
    private int _progress = 0;
    private double? _totalMb = null;
    private readonly DispatcherTimer _updateTimer;
    private CancellationTokenSource? _downloadCancellationTokenSource;
    private double? _smoothedRemainingSeconds;
    private double _lastEstimateUpdateSeconds;

    public bool WasCancellationRequested { get; private set; }

    public ProgressWindow()
        : this("Progress Window") { }

    public ProgressWindow(string windowTitle)
        : base(windowTitle)
    {
        InitializeComponent();
        GoalTextBlock.Text = string.IsNullOrWhiteSpace(windowTitle) || windowTitle == "Progress Window" ? t("state.loading") : windowTitle;
        CancelAction = RequestCancellation;
        _updateTimer = new();
        _updateTimer.Interval = TimeSpan.FromMilliseconds(100); // Update every 100ms
        _updateTimer.Tick += UpdateTimer_Tick;
    }

    protected override void BeforeOpen()
    {
        StartLoadingScene();
        lock (_progressLock)
        {
            _smoothedRemainingSeconds = null;
            _lastEstimateUpdateSeconds = 0;
        }

        _stopwatch.Restart();
        _updateTimer.Start();
    }

    protected override void BeforeClose()
    {
        _stopwatch.Stop();
        _updateTimer.Stop();
    }

    private void UpdateTimer_Tick(object? sender, EventArgs e)
    {
        InternalUpdate();
    }

    private void InternalUpdate()
    {
        var elapsedSeconds = _stopwatch.Elapsed.TotalSeconds;
        int progress;
        double? remainingSeconds;
        lock (_progressLock)
        {
            remainingSeconds = EstimateRemainingSeconds(elapsedSeconds);
            progress = _progress;
        }

        var remainingText = remainingSeconds is null ? t("state.unknown") : tTime((int)Math.Ceiling(remainingSeconds.Value));

        var bottomText = $"{t("progress.estimated_time_remaining")} {remainingText}";

        if (_totalMb != null && elapsedSeconds > 0)
        {
            var downloadedMb = (progress / 100.0) * (double)_totalMb;
            bottomText = $"{t("attribute.speed")}: {downloadedMb / elapsedSeconds:F2} MB/s | {bottomText}";
        }

        LiveTextBlock.Text = bottomText;
        ProgressBar.Value = progress;
        UpdateLoadingScene();
    }

    public ProgressWindow SetExtraText(string mainText)
    {
        ExtraTextBlock.Text = mainText;
        return this;
    }

    public ProgressWindow SetGoal(string extraText, double? megaBytes = null)
    {
        _totalMb = megaBytes;
        GoalTextBlock.Text = megaBytes == null ? extraText : $"{extraText} ({megaBytes:F2} MB)";
        return this;
    }

    public ProgressWindow SetGoal(double megaBytes)
    {
        _totalMb = megaBytes;
        GoalTextBlock.Text = t("progress.downloading_mb", new { megabytes = $"{megaBytes:F2}" });
        return this;
    }

    public ProgressWindow SetIndeterminate(bool isIndeterminate = true)
    {
        ProgressBar.IsIndeterminate = isIndeterminate;
        LiveTextBlock.IsVisible = !isIndeterminate;
        UpdateLoadingScene();
        return this;
    }

    public void UpdateProgress(int progress)
    {
        var clampedProgress = Math.Clamp(progress, 0, 100);
        lock (_progressLock)
            _progress = clampedProgress;
        // No need to call InternalUpdate directly, it's handled by the timer
    }

    private double? EstimateRemainingSeconds(double elapsedSeconds)
    {
        if (_progress >= 100)
            return 0;
        if (elapsedSeconds < EtaWarmupSeconds || _progress <= 0)
            return null;

        // Whole-operation progress remains useful when a backend reports only a few, unevenly
        // spaced updates. The small uncertainty floor prevents an early jump to a few seconds when
        // a setup phase begins at an already-weighted percentage.
        var remainingProgress = 100 - _progress;
        var averageRemainingSeconds = elapsedSeconds * remainingProgress / _progress;
        var rawRemainingSeconds = Math.Max(averageRemainingSeconds, remainingProgress * InitialSecondsPerRemainingPercent);
        if (!double.IsFinite(rawRemainingSeconds) || rawRemainingSeconds < 0)
            return null;

        if (_smoothedRemainingSeconds is null)
        {
            _smoothedRemainingSeconds = rawRemainingSeconds;
        }
        else
        {
            var updateSeconds = Math.Max(0, elapsedSeconds - _lastEstimateUpdateSeconds);
            var smoothingSeconds =
                rawRemainingSeconds > _smoothedRemainingSeconds ? EtaIncreaseSmoothingSeconds : EtaDecreaseSmoothingSeconds;
            var weight = 1 - Math.Exp(-updateSeconds / smoothingSeconds);
            _smoothedRemainingSeconds += weight * (rawRemainingSeconds - _smoothedRemainingSeconds.Value);
        }

        _lastEstimateUpdateSeconds = elapsedSeconds;
        return _smoothedRemainingSeconds;
    }

    public ProgressWindow SetCancellationTokenSource(CancellationTokenSource? cancellationTokenSource)
    {
        _downloadCancellationTokenSource = cancellationTokenSource;
        if (cancellationTokenSource != null)
            WasCancellationRequested = false;

        CancelButton.IsVisible = cancellationTokenSource != null;
        IsCancelable = cancellationTokenSource is { IsCancellationRequested: false };
        CancelButton.IsEnabled = IsCancelable;
        return this;
    }

    public ProgressWindow MarkCancellationRequested()
    {
        WasCancellationRequested = true;
        IsCancelable = false;
        CancelButton.IsEnabled = false;
        return SetExtraText($"{t("action.cancel")}...");
    }

    private void CancelButton_OnClick(object? sender, RoutedEventArgs e) => RequestCancellation();

    private void RequestCancellation()
    {
        if (_downloadCancellationTokenSource == null || _downloadCancellationTokenSource.IsCancellationRequested)
            return;

        _downloadCancellationTokenSource.Cancel();
        MarkCancellationRequested();
    }

    #region Loading scene

    /// <summary>
    /// A Mii playing with the progress bar (Animation/Resources/Animations/loading in Wizard.Mii). The clips share one camera
    /// (<see cref="MiiImages.Domain.MiiImageVariants.LoadingStage"/>): a 420 x 240 view over the popup's whole width
    /// whose middle row is where the Mii touches the bar, <paramref name="Anchor"/> px below the top of the bar.
    /// </summary>
    /// <param name="RoomAbove">Extra space above the bar so the Mii doesn't cover the text.</param>
    /// <param name="BarWidth">A shorter bar, leaving room for the Mii next to it.</param>
    /// <param name="BehindBar">The Mii is behind the bar: drawn under it, and cut off at its bottom edge.</param>
    /// <param name="Rope">A rope from the end of the fill to the Mii's hands.</param>
    /// <param name="Ride">The Mii moves along with the end of the fill.</param>
    private sealed record LoadingScene(
        MiiPerformance Performance,
        double Anchor,
        double RoomAbove,
        double? BarWidth = null,
        bool BehindBar = false,
        bool Rope = false,
        bool Ride = false
    );

    private static readonly LoadingScene[] LoadingScenes =
    [
        new(MiiPerformances.LoadingFeetUp, Anchor: 0, RoomAbove: 50),
        new(MiiPerformances.LoadingDangle, Anchor: 0, RoomAbove: 56),
        new(MiiPerformances.LoadingRope, Anchor: 20, RoomAbove: 84, BarWidth: 300, Rope: true),
        new(MiiPerformances.LoadingTightrope, Anchor: 0, RoomAbove: 96),
        new(MiiPerformances.LoadingPeek, Anchor: 0, RoomAbove: 56, BehindBar: true),
        new(MiiPerformances.LoadingRide, Anchor: 0, RoomAbove: 72, Ride: true),
    ];

    /// <summary>Half the Mii view's height: the row the clips touch the bar on.</summary>
    private const double SceneAnchorRow = 120;

    /// <summary>Where the clips' x 0 is in the bar's coordinates (the view starts 10 px left of the bar).</summary>
    private const double SceneCenterX = 200;

    /// <summary>How close to the bar's ends a riding Mii goes.</summary>
    private const double RideMargin = 40;

    private LoadingScene? _scene;
    private int? _forcedScene;

    /// <summary>Names of the loading scenes (their animation folders), for the dev tools.</summary>
    public static IReadOnlyList<string> LoadingSceneNames => LoadingScenes.Select(scene => scene.Performance.Idles[0]).ToList();

    /// <summary>Shows loading scene <paramref name="index"/> instead of a random one (dev tools). Call before showing.</summary>
    public ProgressWindow WithLoadingScene(int index)
    {
        _forcedScene = Math.Clamp(index, 0, LoadingScenes.Length - 1);
        return this;
    }

    /// <summary>Picks a random scene, when there's a Mii to show and it can move (animations on, OpenGL working).</summary>
    private void StartLoadingScene()
    {
        if (_scene is not null || MiiAnimatedView.RealtimeUnavailable)
            return;

        WiiManagement.MiiManagement.Domain.Mii.Mii? mii;
        try
        {
            mii = ViewUtils.GetLayout().LoadingCompanionMii;
        }
        catch (InvalidOperationException)
        {
            mii = null;
        }

        if (mii is null)
            return;

        var scene = LoadingScenes[_forcedScene ?? Random.Shared.Next(LoadingScenes.Length)];
        _scene = scene;

        BarHost.Margin = new Thickness(0, 10 + scene.RoomAbove, 0, 0);
        if (scene.BarWidth is { } barWidth)
        {
            ProgressBar.Width = barWidth;
            ProgressBar.HorizontalAlignment = HorizontalAlignment.Left;
        }

        // The frame's margins keep it out of the bar's layout: it hangs over the bar without making the row taller.
        var top = scene.Anchor - SceneAnchorRow;
        var height = scene.BehindBar ? SceneAnchorRow - scene.Anchor + ProgressBar.Height : LoadingMii.Height;
        MiiFrame.Height = height;
        MiiFrame.Margin = new Thickness(-10, top, -10, ProgressBar.Height - top - height);
        MiiFrame.ClipToBounds = scene.BehindBar;
        MiiFrame.ZIndex = scene.BehindBar ? -1 : 1;
        MiiFrame.IsVisible = true;
        if (scene.Ride)
        {
            MiiFrame.RenderTransform = new TranslateTransform
            {
                Transitions = new Transitions
                {
                    new DoubleTransition
                    {
                        Property = TranslateTransform.XProperty,
                        Duration = TimeSpan.FromMilliseconds(400),
                        Easing = new CubicEaseOut(),
                    },
                },
            };
        }

        RopeLayer.IsVisible = false;
        // A still picture of the Mii would make no sense here: it only shows once it's live.
        LoadingMii.LiveChanged += OnLoadingMiiLiveChanged;
        LoadingMii.HeadMoved += OnLoadingMiiFrame;
        LoadingMii.Mii = mii;
        LoadingMii.Performance = scene.Performance;
        UpdateLoadingScene();
    }

    private void OnLoadingMiiLiveChanged(bool live)
    {
        LoadingMii.Opacity = live ? 1 : 0;
        if (!live)
            RopeLayer.IsVisible = false;
    }

    private void OnLoadingMiiFrame(MiiHeadOnScreen? _)
    {
        if (_scene is { Rope: true })
            UpdateRope();
    }

    private void UpdateLoadingScene()
    {
        if (_scene is not { } scene)
            return;
        if (scene.Ride && MiiFrame.RenderTransform is TranslateTransform ride)
        {
            var width = ProgressBar.Bounds.Width;
            if (width > 0)
            {
                var x = Math.Clamp(FillEnd(width), RideMargin, width - RideMargin);
                ride.X = x - SceneCenterX;
            }
        }

        if (scene.Rope)
            UpdateRope();
    }

    /// <summary>Where the fill ends (the middle of the bar while it's indeterminate).</summary>
    private double FillEnd(double width)
    {
        if (ProgressBar.IsIndeterminate)
            return width / 2;
        var range = ProgressBar.Maximum - ProgressBar.Minimum;
        return range <= 0 ? 0 : width * Math.Clamp((ProgressBar.Value - ProgressBar.Minimum) / range, 0, 1);
    }

    /// <summary>Ties the rope from the end of the fill to between the Mii's hands.</summary>
    private void UpdateRope()
    {
        var width = ProgressBar.Bounds.Width;
        if (
            !LoadingMii.IsLive
            || width <= 0
            || LoadingMii.BoneOnScreen(MiiBone.HandL) is not { } left
            || LoadingMii.BoneOnScreen(MiiBone.HandR) is not { } right
            || LoadingMii.TranslatePoint((left + right) / 2, RopeLayer) is not { } hands
        )
        {
            RopeLayer.IsVisible = false;
            return;
        }

        // Indeterminate there's no fill end to pull: tie it to the end of the bar.
        var start = ProgressBar.IsIndeterminate ? width : FillEnd(width);
        Rope.StartPoint = new Point(start, ProgressBar.Height / 2);
        Rope.EndPoint = hands;
        RopeLayer.IsVisible = true;
    }

    #endregion
}
