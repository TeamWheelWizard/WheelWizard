using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Testably.Abstractions.Testing;
using WheelWizard.CrashReporting;
using WheelWizard.CrashReporting.Presentation;
using WheelWizard.CustomDistributions;
using WheelWizard.CustomDistributions.Presentation;
using WheelWizard.Recomp;
using WheelWizard.Recomp.Presentation;
using WheelWizard.Settings;
using WheelWizard.Settings.Types;
using WheelWizard.Shared;
using WheelWizard.Shared.Desktop.Storage;
using WheelWizard.Shared.MessageTranslations;
using WheelWizard.Views.Components;
using WheelWizard.Views.Dialogs;
using WheelWizard.Views.Dialogs.Base;
using WheelWizard.Views.Shell;
using WheelWizard.WiiManagement.MiiManagement.Domain.Mii;
using WheelWizard.WiiManagement.MiiManagement.Views;
using WheelWizard.WiiManagement.MiiManagement.Views.Dialogs;

namespace WheelWizard.UI.Test;

public class InAppModalTests
{
    [AvaloniaTheory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task NandRepair_RequiresExplicitConsentToGenerateSettings(bool blank, bool accept)
    {
        using var owner = new ModalTestWindow();
        owner.Resources[WindowAppearance.ControlAnimationDurationResourceKey] = TimeSpan.Zero;
        owner.Show();
        var presentation = new RecompPresentation(Substitute.For<IFilePickerService>());
        var choice = presentation.ChooseNandRepairAsync(new NandRepair("/dolphin/Wii", true, blank));
        Layout(owner);
        var prompt = Assert.IsType<YesNoWindow>(owner.Modals.TopModal);
        Assert.Contains("private copy", prompt.FindControl<SelectableTextBlock>("ExtraTextBlock")!.Text);
        Click(owner, prompt.FindControl<ActionButton>("NoButton")!);
        if (blank)
        {
            var warning = Assert.IsType<YesNoWindow>(owner.Modals.TopModal);
            Assert.Contains("online play", warning.FindControl<SelectableTextBlock>("ExtraTextBlock")!.Text);
            Click(owner, warning.FindControl<ActionButton>(accept ? "YesButton" : "NoButton")!);
        }
        var result = await choice.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(accept, result is not null);
        Assert.Null(result?.BackupPath);
    }

    [AvaloniaTheory]
    [InlineData(CrashReportSource.WiiCompiled, PatchStatus.Present, true)]
    [InlineData(CrashReportSource.Dolphin, PatchStatus.Indexed, true)]
    [InlineData(CrashReportSource.WiiCompiled, PatchStatus.Unknown, false)]
    [InlineData(CrashReportSource.WiiCompiled, PatchStatus.None, false)]
    [InlineData(CrashReportSource.Dolphin, PatchStatus.Disabled, false)]
    [InlineData(CrashReportSource.Setup, PatchStatus.Present, false)]
    public async Task CrashUpload_ConfirmsOnlyGameCrashesWithDetectedPatches(CrashReportSource source, PatchStatus patches, bool confirm)
    {
        using var owner = new ModalTestWindow();
        owner.Resources[WindowAppearance.ControlAnimationDurationResourceKey] = TimeSpan.Zero;
        owner.Show();
        var uploader = Substitute.For<ICrashReportUploader>();
        var report = new CrashReport(source, "test", "Test crash", null, null, [], patches);
        uploader.UploadAsync(report).Returns(OperationResult.Ok("RR-XXXXX-XXXXX"));
        var dialog = CreateReportDialog(uploader, AcceptedPrivacy());
        if (source == CrashReportSource.Setup)
            dialog.ShowSetupError(OperationError.Fail("Setup failed"), report);
        else
            _ = dialog.ShowCrashAsync(report);
        Layout(owner);
        var box = Assert.IsType<MessageBoxWindow>(owner.Modals.TopModal);
        var upload = Assert.IsType<ActionButton>(box.FindControl<StackPanel>("ButtonRow")!.Children[1]);
        void Click(Button button)
        {
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Layout(owner);
        }

        Click(upload);
        if (confirm)
        {
            var prompt = Assert.IsType<YesNoWindow>(owner.Modals.TopModal);
            Assert.Contains("patch", prompt.FindControl<SelectableTextBlock>("ExtraTextBlock")!.Text);
            Click(prompt.FindControl<ActionButton>("NoButton")!);
            Assert.Same(box, owner.Modals.TopModal);
            Assert.False(upload.IsLoading);
            Click(upload);
            Dismiss(owner, "escape");
            Layout(owner);
            Assert.Same(box, owner.Modals.TopModal);
            await uploader.DidNotReceive().UploadAsync(Arg.Any<CrashReport>());
            Click(upload);
            Click(Assert.IsType<YesNoWindow>(owner.Modals.TopModal).FindControl<ActionButton>("YesButton")!);
        }

        await uploader.Received(1).UploadAsync(report);
        Assert.Same(box, owner.Modals.TopModal);
    }

    [AvaloniaTheory]
    [InlineData("setup_failed", true)]
    [InlineData("onboarding_wiicompiled", true)]
    [InlineData("onboarding_dolphin", false)]
    [InlineData("onboarding_retro_rewind", false)]
    public void SetupError_OffersAnIssueOnlyForWiiCompiled(string reason, bool offersIssue)
    {
        using var owner = new ModalTestWindow();
        owner.Resources[WindowAppearance.ControlAnimationDurationResourceKey] = TimeSpan.Zero;
        owner.Show();
        var report = new CrashReport(CrashReportSource.Setup, reason, "Setup failed", null, null, []);

        CreateReportDialog(Substitute.For<ICrashReportUploader>(), AcceptedPrivacy())
            .ShowSetupError(OperationError.Fail("Setup failed"), report);
        Layout(owner);

        var box = Assert.IsType<MessageBoxWindow>(owner.Modals.TopModal);
        var buttons = box.FindControl<StackPanel>("ButtonRow")!.Children.OfType<ActionButton>().Select(button => button.Text);
        Assert.Equal(offersIssue, buttons.Contains("Create issue"));
    }

    [AvaloniaFact]
    public async Task CrashUpload_NeedsThePrivacyNoticeAcceptedOnce()
    {
        using var owner = new ModalTestWindow();
        owner.Resources[WindowAppearance.ControlAnimationDurationResourceKey] = TimeSpan.Zero;
        owner.Show();
        var uploader = Substitute.For<ICrashReportUploader>();
        var report = new CrashReport(CrashReportSource.WiiCompiled, "test", "Test crash", null, null, []);
        uploader.UploadAsync(report).Returns(OperationResult.Ok("RR-XXXXX-XXXXX"));
        var settings = Substitute.For<ISettingsManager>();
        // Accepting the first notice is not enough once it changed.
        settings.Get<int>(Arg.Any<Setting<int>>()).Returns(1);
        _ = CreateReportDialog(uploader, settings).ShowCrashAsync(report);
        Layout(owner);
        var box = Assert.IsType<MessageBoxWindow>(owner.Modals.TopModal);
        var upload = Assert.IsType<ActionButton>(box.FindControl<StackPanel>("ButtonRow")!.Children[1]);

        Click(owner, upload);
        var notice = Assert.IsType<YesNoWindow>(owner.Modals.TopModal);
        Assert.Contains("train AI", notice.FindControl<SelectableTextBlock>("ExtraTextBlock")!.Text);
        Assert.Contains("rr.wheelwizard@gmail.com", notice.FindControl<SelectableTextBlock>("ExtraTextBlock")!.Text);
        Assert.True(notice.FindControl<ActionButton>("LinkButton")!.IsVisible);
        Click(owner, notice.FindControl<ActionButton>("NoButton")!);
        await uploader.DidNotReceive().UploadAsync(Arg.Any<CrashReport>());
        settings.DidNotReceive().Set(Arg.Any<Setting<int>>(), Arg.Any<int>(), Arg.Any<bool>());

        Click(owner, upload);
        Click(owner, Assert.IsType<YesNoWindow>(owner.Modals.TopModal).FindControl<ActionButton>("YesButton")!);
        settings.Received(1).Set(Arg.Any<Setting<int>>(), CrashReportDialog.PrivacyNoticeVersion, Arg.Any<bool>());
        await uploader.Received(1).UploadAsync(report);
        Assert.Contains("0123456789abcdef0123456789abcdef", box.FindControl<SelectableTextBlock>("MessageFooterBlock")!.Text);
    }

    [AvaloniaFact]
    public async Task ProblemReport_DeclinedPrivacyNotice_OpensNothing()
    {
        using var owner = new ModalTestWindow();
        owner.Resources[WindowAppearance.ControlAnimationDurationResourceKey] = TimeSpan.Zero;
        owner.Show();
        var shown = CreateReportDialog(Substitute.For<ICrashReportUploader>(), Substitute.For<ISettingsManager>()).ShowProblemReportAsync();
        Layout(owner);

        Click(owner, Assert.IsType<YesNoWindow>(owner.Modals.TopModal).FindControl<ActionButton>("NoButton")!);

        await shown.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(owner.Modals.HasModals);
    }

    [AvaloniaFact]
    public async Task ProblemReport_SendsTheTextAndThanksTheUser()
    {
        using var owner = new ModalTestWindow();
        owner.Resources[WindowAppearance.ControlAnimationDurationResourceKey] = TimeSpan.Zero;
        owner.Show();
        var collector = Substitute.For<ICrashReportCollector>();
        var report = new CrashReport(CrashReportSource.Problem, "vr_br", "vr_br", "VR is wrong", null, []);
        collector.CollectProblem(ProblemCategory.VrBr, "VR is wrong", Arg.Any<string?>()).Returns(report);
        var uploader = Substitute.For<ICrashReportUploader>();
        uploader
            .UploadAsync(report)
            .Returns((OperationResult<string>)OperationError.Fail("The upload did not go through."), OperationResult.Ok("RR-ABCDE-12345"));
        var shown = CreateReportDialog(uploader, AcceptedPrivacy(), collector).ShowProblemReportAsync();
        Layout(owner);
        Assert.False(shown.IsFaulted, shown.Exception?.ToString());
        var form = Assert.IsType<ProblemReportWindow>(owner.Modals.TopModal);
        var send = form.FindControl<ActionButton>("SendButton")!;
        Assert.False(send.IsEnabled);

        form.SetCategory(ProblemCategory.VrBr);
        form.FindControl<InputField>("DescriptionField")!.Text = "VR is wrong";
        Layout(owner);
        Click(owner, send);
        await WaitFor(owner, () => form.FindControl<TextBlock>("ErrorText")!.IsVisible);
        Assert.Same(form, owner.Modals.TopModal);
        Assert.Equal("VR is wrong", form.FindControl<InputField>("DescriptionField")!.Text);

        Click(owner, send);
        await WaitFor(owner, () => owner.Modals.TopModal is MessageBoxWindow);
        var thanks = (MessageBoxWindow)owner.Modals.TopModal!;
        Assert.Contains("RR-ABCDE-12345", thanks.FindControl<SelectableTextBlock>("MessageFooterBlock")!.Text);
        Assert.Contains("0123456789abcdef0123456789abcdef", thanks.FindControl<SelectableTextBlock>("MessageFooterBlock")!.Text);
        Click(owner, thanks.FindControl<ActionButton>("CancelButton")!);
        await shown.WaitAsync(TimeSpan.FromSeconds(2));
        await uploader.Received(2).UploadAsync(report);
    }

    private static CrashReportDialog CreateReportDialog(
        ICrashReportUploader uploader,
        ISettingsManager settings,
        ICrashReportCollector? collector = null
    ) =>
        new(
            uploader,
            collector ?? Substitute.For<ICrashReportCollector>(),
            InstallIdOf("0123456789abcdef0123456789abcdef"),
            settings,
            Substitute.For<IFilePickerService>(),
            new MockFileSystem(),
            NullLogger<CrashReportDialog>.Instance
        );

    private static ICrashReportEnvironment InstallIdOf(string id)
    {
        var environment = Substitute.For<ICrashReportEnvironment>();
        environment.InstallId().Returns(id);
        return environment;
    }

    private static ISettingsManager AcceptedPrivacy()
    {
        var settings = Substitute.For<ISettingsManager>();
        settings.Get<int>(Arg.Any<Setting<int>>()).Returns(CrashReportDialog.PrivacyNoticeVersion);
        return settings;
    }

    private static void Click(Window owner, Button button)
    {
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Layout(owner);
    }

    private static async Task WaitFor(Window owner, Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(10);
            Layout(owner);
        }
        Assert.True(condition());
    }

    [AvaloniaTheory]
    [InlineData("backdrop")]
    [InlineData("escape")]
    [InlineData("close")]
    public async Task Dismissal_UsesCancelOutcomeInsideSameWindow(string gesture)
    {
        using var owner = new ModalTestWindow();
        owner.Show();
        var nativeWindows = 0;
        using var opened = Window.WindowOpenedEvent.AddClassHandler<Window>((_, _) => nativeWindows++);
        var modal = new TextInputWindow().SetMainText("Name").SetInitialText("Keep me");
        var answer = modal.ShowDialog();
        Layout(owner);
        Assert.Same(owner, TopLevel.GetTopLevel(modal));
        Assert.Equal(0, nativeWindows);
        Assert.False(owner.CanInteract);
        Assert.IsType<InputField>(owner.FocusManager!.GetFocusedElement());
        Dismiss(owner, gesture);
        Assert.Null(await answer.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.True(owner.CanInteract);
        Assert.False(owner.Modals.HasModals);
    }

    [AvaloniaTheory]
    [InlineData("backdrop")]
    [InlineData("escape")]
    public async Task NondismissibleModal_RequiresExplicitAction(string gesture)
    {
        using var owner = new ModalTestWindow();
        owner.Show();
        var modal = new TestModal();
        var completion = modal.ShowDialog();
        Layout(owner);
        Dismiss(owner, gesture);
        Assert.Same(modal, owner.Modals.TopModal);
        Assert.False(completion.IsCompleted);
        modal.Close();
        await completion.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, modal.ClosedCount);
        Assert.True(owner.CanInteract);
    }

    [AvaloniaFact]
    public async Task NestedModal_RestoresInputFocusAndKeepsUnderlyingModalBlocked()
    {
        using var owner = new ModalTestWindow();
        owner.Show();
        owner.BackgroundButton.Focus();
        var first = new TextInputWindow().SetInitialText("Unsaved input");
        var second = new MessageBoxWindow().SetTitleText("Nested prompt");
        var firstClosed = first.ShowDialog();
        Layout(owner);
        var input = first.FindControl<InputField>("InputField")!;
        input.Focus();
        var secondClosed = second.ShowDialog();
        Layout(owner);
        Assert.False(first.IsEffectivelyEnabled);
        Assert.Same(second, owner.Modals.TopModal);
        for (var i = 0; i < 8; i++)
        {
            owner.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            var focus = Assert.IsAssignableFrom<Control>(owner.FocusManager!.GetFocusedElement());
            Assert.Contains(owner.Modals, focus.GetVisualAncestors());
            Assert.DoesNotContain(first, focus.GetVisualAncestors());
        }
        second.Close();
        await secondClosed.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Same(first, owner.Modals.TopModal);
        Assert.Same(input, owner.FocusManager!.GetFocusedElement());
        Assert.Equal("Unsaved input", input.Text);
        Assert.False(owner.CanInteract);
        first.Close();
        await firstClosed.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(owner.CanInteract);
        Assert.Same(owner.BackgroundButton, owner.FocusManager.GetFocusedElement());
    }

    [AvaloniaFact]
    public async Task ClosingWindow_CompletesAllModalTasksAndAllowsRehosting()
    {
        using var owner = new ModalTestWindow();
        owner.Show();
        var first = new TestModal();
        var second = new TestModal();
        var firstTask = first.ShowDialog();
        var secondTask = second.ShowDialog();
        owner.Close();
        await Task.WhenAll(firstTask, secondTask).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, first.ClosedCount);
        Assert.Equal(1, second.ClosedCount);
        Assert.False(owner.Modals.HasModals);
        using var next = new ModalTestWindow();
        next.Show();
        first.SetModalOwner(next);
        first.Show();
        Assert.Same(next, TopLevel.GetTopLevel(first));
    }

    [AvaloniaFact]
    public async Task ExplicitOwner_KeepsPromptInOriginatingWindow()
    {
        using var origin = new ModalTestWindow();
        origin.Show();
        using var other = new ModalTestWindow();
        other.Show();
        var prompt = new MessageBoxWindow().SetTitleText("Question");
        prompt.SetModalOwner(origin);
        var closed = prompt.ShowDialog();
        Assert.Same(origin, TopLevel.GetTopLevel(prompt));
        Assert.False(other.Modals.HasModals);
        prompt.Close();
        await closed.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(origin.CanInteract);
    }

    [AvaloniaTheory]
    [InlineData(480, 420)]
    [InlineData(656, 876)]
    public void TallTextModal_ScrollsBodyAndKeepsActionsInView(double width, double height)
    {
        using var owner = new ModalTestWindow { Width = width, Height = height };
        owner.Show();
        var modal = new YesNoWindow()
            .SetMainText("Long question")
            .SetExtraText(string.Join("\n", Enumerable.Repeat("More information", 100)));
        modal.Show();
        Layout(owner);
        var scroll = modal.GetVisualDescendants().OfType<ScrollViewer>().First();
        Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
        foreach (var name in new[] { "YesButton", "NoButton" })
        {
            var button = modal.FindControl<ActionButton>(name)!;
            var position = button.TranslatePoint(default, owner)!.Value;
            Assert.True(button.Bounds.Height > 0);
            Assert.InRange(position.Y, 0, height - button.Bounds.Height);
            Assert.InRange(position.X, 0, width - button.Bounds.Width);
        }
    }

    [AvaloniaFact]
    public async Task ClosingTransition_KeepsWindowBlockedUntilItCompletes_AndShutdownFinishesImmediately()
    {
        var resources = Application.Current!.Resources;
        var key = WindowAppearance.ControlAnimationDurationResourceKey;
        var hadDuration = resources.TryGetValue(key, out var previous);
        resources[key] = TimeSpan.FromMilliseconds(120);
        using var owner = new ModalTestWindow();
        owner.Show();
        try
        {
            var modal = new TestModal();
            var closed = modal.ShowDialog();
            Layout(owner);
            var close = owner.Modals.GetVisualDescendants().OfType<ActionButton>().Single();
            Assert.Equal(ActionButtonVariant.Ghost, close.Variant);
            Assert.NotNull(close.FindAncestorOfType<ModalHeading>());
            modal.Close();
            Assert.False(closed.IsCompleted);
            Assert.False(owner.CanInteract);
            Assert.Same(modal, owner.Modals.TopModal);
            await closed.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(owner.CanInteract);
            Assert.Equal(1, modal.ClosedCount);
            var shutdownModal = new TestModal();
            var shutdownClosed = shutdownModal.ShowDialog();
            Layout(owner);
            shutdownModal.Close();
            owner.Close();
            Assert.True(shutdownClosed.IsCompleted);
            Assert.Equal(1, shutdownModal.ClosedCount);
        }
        finally
        {
            owner.Close();
            if (hadDuration)
                resources[key] = previous;
            else
                resources.Remove(key);
        }
    }

    [AvaloniaTheory]
    [InlineData("cancel", false)]
    [InlineData("close", false)]
    [InlineData("close", true)]
    public async Task DistributionProgress_ActualButtonsCancelWithoutEasyDismissal(string button, bool isUpdate)
    {
        using var owner = new ModalTestWindow { Height = 420 };
        owner.Show();
        var modal = new ProgressWindow("Retro Rewind");
        var distribution = Substitute.For<IDistribution>();
        var started = new TaskCompletionSource<DistributionOperation>();
        var finished = new TaskCompletionSource<OperationResult>();
        Task<OperationResult> Start(DistributionOperation operation)
        {
            operation.Report(
                new DistributionProgress(
                    Message: string.Join("\n", Enumerable.Repeat("Downloading Retro Rewind files...", 50)),
                    Goal: "Retro Rewind",
                    CanCancel: true
                )
            );
            started.SetResult(operation);
            return finished.Task;
        }
        distribution.InstallAsync(Arg.Any<DistributionOperation>()).Returns(call => Start(call.Arg<DistributionOperation>()));
        distribution.UpdateAsync(Arg.Any<DistributionOperation>()).Returns(call => Start(call.Arg<DistributionOperation>()));
        var closed = modal.ShowDialog();
        var running = isUpdate ? distribution.UpdateAsync(modal) : distribution.InstallAsync(modal);
        var operation = await started.Task;
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Layout(owner);
        var close = owner
            .Modals.GetVisualDescendants()
            .OfType<ActionButton>()
            .Single(control => Avalonia.Automation.AutomationProperties.GetName(control) == "Close");
        Assert.True(close.IsVisible);
        Assert.True(modal.IsCancelable);
        Assert.False(modal.IsDismissible);
        Dismiss(owner, "backdrop");
        Dismiss(owner, "escape");
        Assert.False(operation.CancellationToken.IsCancellationRequested);
        var target = button == "close" ? close : modal.FindControl<ActionButton>("CancelButton")!;
        var point = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), owner)!.Value;
        owner.MouseDown(point, MouseButton.Left);
        owner.MouseUp(point, MouseButton.Left);
        Assert.True(operation.CancellationToken.IsCancellationRequested);
        Assert.True(modal.WasCancellationRequested);
        Assert.Same(modal, owner.Modals.TopModal);
        Assert.False(closed.IsCompleted);
        Assert.False(target.IsEnabled && target.IsVisible);
        finished.SetResult(new OperationError { Message = "Cancelled" });
        Assert.True((await running).IsSuccess);
        modal.Close();
        await closed.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ColoredHeaders_ReachThePanelEdgesWithoutAnExtraTitleBar(bool progress)
    {
        using var owner = new ModalTestWindow();
        owner.Show();
        using var cancellation = new CancellationTokenSource();
        ModalContent modal = progress
            ? new ProgressWindow("Progress")
                .SetCancellationTokenSource(cancellation)
                .SetGoal(string.Join(" ", Enumerable.Repeat("Installing Retro Rewind", 10)))
            : new MessageBoxWindow().SetTitleText(string.Join(" ", Enumerable.Repeat("Success", 20))).SetInfoText("Completed");
        modal.Show();
        Layout(owner);
        var colored = modal.FindControl<Border>(progress ? "GoalBorder" : "TitleBorder")!;
        var close = owner
            .Modals.GetVisualDescendants()
            .OfType<ActionButton>()
            .Single(control => Avalonia.Automation.AutomationProperties.GetName(control) == "Close");
        var panel = colored.GetVisualAncestors().OfType<Border>().Single(border => border.Name == "ModalPanel");
        Assert.NotNull(close.FindAncestorOfType<ModalHeading>());
        var position = colored.TranslatePoint(default, panel)!.Value;
        Assert.Equal(panel.BorderThickness.Left, position.X, 4);
        Assert.Equal(panel.Bounds.Width - panel.BorderThickness.Left - panel.BorderThickness.Right, colored.Bounds.Width, 4);
        Assert.Equal(panel.BorderThickness.Top, position.Y, 4);
        Assert.True(colored.Bounds.Height > 0);
        var title = modal.FindControl<SelectableTextBlock>(progress ? "GoalTextBlock" : "MessageTitleBlock")!;
        var titlePosition = title.TranslatePoint(default, colored)!.Value;
        var closePosition = close.TranslatePoint(default, colored)!.Value;
        Assert.True(titlePosition.X + title.Bounds.Width <= closePosition.X);
    }

    [AvaloniaFact]
    public void SteamOsSetupWarning_LinksToWheelWizardOnFlathub()
    {
        using var owner = new ModalTestWindow();
        owner.Show();
        MessageTranslationHelper.ShowMessage(MessageTranslation.Warning_RecompSteamOs);
        Layout(owner);

        var modal = Assert.IsType<MessageBoxWindow>(owner.Modals.TopModal);
        var link = modal.FindControl<ActionButton>("MessageLink")!;
        Assert.True(link.IsVisible);
        Assert.Equal("https://flathub.org/apps/io.github.TeamWheelWizard.WheelWizard", link.Tag);
        Assert.Contains("Flathub", link.Text);
        Assert.Contains("SteamOS", modal.FindControl<SelectableTextBlock>("MessageInformationBlock")!.Text);
    }

    [AvaloniaFact]
    public void AddedActions_SitAfterOkInsideTheMessage_AndLeaveItOpen()
    {
        using var owner = new ModalTestWindow();
        owner.Show();
        var clicked = 0;
        var modal = new MessageBoxWindow()
            .SetMessageType(MessageBoxWindow.MessageType.Error)
            .SetTitleText("Install failed")
            .SetInfoText("Something went wrong")
            .AddAction("Open Log Folder", "Folder", () => clicked++)
            .AddAction("Create issue", "GithubIcon", () => clicked++);
        modal.Show();
        Layout(owner);

        var row = modal.FindControl<StackPanel>("ButtonRow")!;
        var buttons = row.Children.OfType<ActionButton>().ToArray();
        Assert.Equal(["OK", "Open Log Folder", "Create issue"], buttons.Select(button => button.Text));
        var content = modal.FindControl<Grid>("RootGrid")!;
        foreach (var button in buttons)
        {
            Assert.NotNull(button.IconData);
            var position = button.TranslatePoint(default, content)!.Value;
            Assert.True(position.X >= 0 && position.X + button.Bounds.Width <= content.Bounds.Width);
        }

        buttons[1].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        buttons[2].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Layout(owner);
        Assert.Equal(2, clicked);
        Assert.Contains(modal, owner.Modals.GetVisualDescendants().OfType<MessageBoxWindow>());
    }

    [AvaloniaFact]
    public async Task WindowDragStrip_RemainsInteractiveWithoutDismissingOrEnablingThePage()
    {
        using var owner = new ModalTestWindow();
        owner.Show();
        var modal = new YesNoWindow().SetMainText("Leave without saving?");
        var closed = modal.ShowDialog();
        Layout(owner);
        Assert.False(owner.CanInteract);
        Assert.True(owner.DragHandle.IsEffectivelyEnabled);
        var chromeDimmer = owner.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "ModalChromeDimmer");
        Assert.True(chromeDimmer.IsVisible);
        Assert.False(chromeDimmer.IsHitTestVisible);
        Assert.Equal(120d / 255 * owner.Modals.Children.OfType<Grid>().Single().Opacity, chromeDimmer.Opacity, 6);
        Assert.Equal(30, chromeDimmer.Bounds.Height);
        var point = owner.DragHandle.TranslatePoint(new Point(200, 15), owner)!.Value;
        owner.MouseDown(point, MouseButton.Left);
        owner.MouseUp(point, MouseButton.Left);
        Assert.Equal(1, owner.DragPresses);
        Assert.False(closed.IsCompleted);
        Assert.Same(modal, owner.Modals.TopModal);
        Assert.DoesNotContain(owner.Modals.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Wheel Wizard");
        var title = modal.FindControl<SelectableTextBlock>("MainTextBlock")!;
        Assert.NotNull(title.FindAncestorOfType<ModalHeading>());
        Dismiss(owner, "close");
        await closed.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(owner.CanInteract);
        Assert.False(chromeDimmer.IsVisible);
    }

    [AvaloniaFact]
    public void RenameInput_UsesNoteAndRequiresAValidChange_WithCharactersAlignedLeft()
    {
        using var owner = new ModalTestWindow();
        owner.Show();
        var modal = new TextInputWindow()
            .SetMainText("Rename Mii")
            .SetNote("Use 3 to 10 characters.")
            .SetInitialText("Mario")
            .SetRequireChange()
            .SetValidation(
                (_, name) =>
                    name.Length is >= 3 and <= 10 ? OperationResult.Ok() : (OperationResult)new OperationError { Message = "Invalid name" }
            )
            .SetCustomCharacters(new[] { '★', 'é' });
        modal.Show();
        Layout(owner);
        var input = modal.FindControl<InputField>("InputField")!;
        var apply = modal.FindControl<ActionButton>("SubmitButton")!;
        var characters = modal.FindControl<ActionButton>("CustomCharsButton")!;
        Assert.Equal("Use 3 to 10 characters.", input.Note);
        Assert.False(modal.FindControl<SelectableTextBlock>("ExtraTextBlock")!.IsVisible);
        Assert.False(apply.IsEnabled);
        input.Text = "Luigi";
        Layout(owner);
        Assert.True(apply.IsEnabled);
        input.Text = "Mario";
        Layout(owner);
        Assert.False(apply.IsEnabled);
        input.Text = "A";
        Layout(owner);
        Assert.False(apply.IsEnabled);
        Assert.NotNull(input.ErrorText);
        input.Text = "Mario";
        Layout(owner);
        Assert.Equal(Avalonia.Layout.HorizontalAlignment.Left, characters.HorizontalAlignment);
        Assert.Equal(12, characters.Margin.Bottom);
        Assert.Equal(0, characters.TranslatePoint(default, modal)!.Value.X, 4);
        var point = characters.TranslatePoint(new Point(characters.Bounds.Width / 2, characters.Bounds.Height / 2), owner)!.Value;
        owner.MouseDown(point, MouseButton.Left);
        owner.MouseUp(point, MouseButton.Left);
        Layout(owner);
        var choices = modal.FindControl<Avalonia.Controls.Primitives.UniformGrid>("CustomChars")!;
        Assert.True(choices.IsVisible);
        choices.Children.OfType<ActionButton>().First().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Layout(owner);
        Assert.Equal("Mario★", input.Text);
        Assert.True(apply.IsEnabled);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void SelectorAndOptionsTitles_BindToTheModalRatherThanTheSurroundingPage(bool selector)
    {
        using var owner = new ModalTestWindow { DataContext = new { ModalTitle = "Wrong page title" } };
        owner.Show();
        ModalContent modal = selector ? new MiiSelectorWindow() : new OptionsWindow().SetWindowTitle("Choose a Dolphin executable");
        modal.Show();
        Layout(owner);
        var heading = modal.GetVisualDescendants().OfType<ModalHeading>().Single();
        var title = Assert.IsType<TextBlock>(heading.Content);
        Assert.False(string.IsNullOrWhiteSpace(title.Text));
        Assert.Equal(modal.ModalTitle, title.Text);
        Assert.NotEqual("Wrong page title", title.Text);
    }

    [AvaloniaFact]
    public void ChromeDimming_FollowsAnimatedBackdropValues_AndHeaderControlsRemainUsable()
    {
        var resources = Application.Current!.Resources;
        var key = WindowAppearance.ControlAnimationDurationResourceKey;
        var hadDuration = resources.TryGetValue(key, out var previous);
        resources[key] = TimeSpan.Zero;
        using var owner = new ModalTestWindow();
        owner.Show();
        var first = new MessageBoxWindow().SetTitleText("First prompt");
        var second = new MessageBoxWindow().SetTitleText("Second prompt");
        try
        {
            first.Show();
            Layout(owner);
            var dimmer = owner.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "ModalChromeDimmer");
            var firstLayer = owner.Modals.Children.OfType<Grid>().Single();
            foreach (var opacity in new[] { 0d, 0.25, 0.75, 1d, 0.75, 0.25, 0d })
            {
                firstLayer.SetValue(Visual.OpacityProperty, opacity, Avalonia.Data.BindingPriority.Animation);
                Assert.Equal(120d / 255 * opacity, dimmer.Opacity, 6);
            }
            firstLayer.SetValue(Visual.OpacityProperty, 1d, Avalonia.Data.BindingPriority.Animation);
            second.Show();
            Layout(owner);
            var secondLayer = owner.Modals.Children.OfType<Grid>().Last();
            secondLayer.SetValue(Visual.OpacityProperty, 0.5, Avalonia.Data.BindingPriority.Animation);
            Assert.Equal(1 - (1 - 120d / 255) * (1 - 60d / 255), dimmer.Opacity, 6);
            var point = owner.CaptionButton.TranslatePoint(new Point(20, 10), owner)!.Value;
            owner.MouseDown(point, MouseButton.Left);
            owner.MouseUp(point, MouseButton.Left);
            Assert.Equal(1, owner.CaptionClicks);
            Assert.Same(second, owner.Modals.TopModal);
            Assert.False(owner.CanInteract);
            var close = (WindowClosingEventArgs)
                Activator.CreateInstance(
                    typeof(WindowClosingEventArgs),
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                    binder: null,
                    args: new object[] { WindowCloseReason.WindowClosing, false },
                    culture: null
                )!;
            owner.RequestNativeClose(close);
            Assert.False(close.Cancel);
        }
        finally
        {
            owner.Close();
            if (hadDuration)
                resources[key] = previous;
            else
                resources.Remove(key);
        }
    }

    [AvaloniaFact]
    public void MiiSelector_SaveRequiresADifferentSelection_AndReturningToOriginalDisablesIt()
    {
        var original = new Mii { MiiId = 1, Name = new MiiName("Mario") };
        var replacement = new Mii { MiiId = 2, Name = new MiiName("Luigi") };
        var modal = new MiiSelectorWindow().SetMiiOptions(new List<Mii> { original, replacement }, original, "00:00:00:00:00:00");
        var save = modal.FindControl<ActionButton>("SaveButton")!;
        var choices = modal.FindControl<WrapPanel>("MiiList")!.Children.OfType<MiiBlock>().ToList();
        Assert.False(save.IsEnabled);
        choices.Single(choice => choice.Mii == replacement).IsChecked = true;
        Assert.True(save.IsEnabled);
        choices.Single(choice => choice.Mii == original).IsChecked = true;
        Assert.False(save.IsEnabled);
        choices.ForEach(choice => choice.IsChecked = false);
        Assert.False(save.IsEnabled);
    }

    private static void Dismiss(Window owner, string gesture)
    {
        if (gesture == "escape")
            owner.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        else if (gesture == "backdrop")
        {
            owner.MouseDown(new Point(5, 50), MouseButton.Left);
            owner.MouseUp(new Point(5, 50), MouseButton.Left);
        }
        else
            owner
                .GetVisualDescendants()
                .OfType<ActionButton>()
                .Single(button => Avalonia.Automation.AutomationProperties.GetName(button) == "Close")
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    }

    private static void Layout(Window owner)
    {
        owner.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        owner.UpdateLayout();
    }

    private sealed class TestModal : ModalContent
    {
        public int ClosedCount { get; private set; }

        public TestModal()
            : base("Required action")
        {
            Content = new StackPanel
            {
                Width = 300,
                Children =
                {
                    new ModalHeading { Content = new TextBlock { Text = "Required action" } },
                    new Button { Content = "Explicit action", Height = 120 },
                },
            };
        }

        protected override void BeforeClose() => ClosedCount++;
    }

    private sealed class ModalTestWindow : BaseWindow, IDisposable
    {
        public void Dispose() => Close();

        private readonly Grid _frame = new() { RowDefinitions = RowDefinitions.Parse("30,*") };
        private readonly Grid _body = new();
        public Border DragHandle { get; } = new() { Background = Avalonia.Media.Brushes.Gray };
        public int DragPresses { get; private set; }
        public Button CaptionButton { get; } =
            new()
            {
                Content = "Caption",
                Width = 40,
                Height = 20,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            };
        public int CaptionClicks { get; private set; }

        public void RequestNativeClose(WindowClosingEventArgs args) => base.OnClosing(args);

        public Button BackgroundButton { get; } = new() { Content = "Background" };
        public bool CanInteract => _body.IsEnabled;
        protected override Control InteractionContent => _body;

        public ModalTestWindow()
        {
            Width = 656;
            Height = 876;
            ExtendClientAreaTitleBarHeightHint = 30;
            DragHandle.PointerPressed += (_, _) => DragPresses++;
            CaptionButton.Click += (_, _) => CaptionClicks++;
            DragHandle.Child = CaptionButton;
            _frame.Children.Add(DragHandle);
            _body.Children.Add(BackgroundButton);
            Grid.SetRow(_body, 1);
            _frame.Children.Add(_body);
            Content = _frame;
        }
    }
}
