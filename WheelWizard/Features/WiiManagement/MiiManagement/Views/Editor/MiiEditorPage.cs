using Testably.Abstractions;
using WheelWizard.MiiAnimations.Library;
using WheelWizard.MiiRendering.Services;
using WheelWizard.Settings;
using WheelWizard.Shared.Calendar;
using WheelWizard.Views.Shell.Navigation;
using WheelWizard.WiiManagement.MiiManagement.Domain.Mii;

namespace WheelWizard.WiiManagement.MiiManagement.Views.Editor;

/// <summary>What to edit: an existing Mii, or null to make a new one (starting with the picker).</summary>
public sealed record MiiEditorRequest(Mii? Mii);

/// <summary>The shared Mii editor as a Wheel Wizard page.</summary>
public sealed class MiiEditorPage : MiiEditorView, INavigationGuard, ILockedSidebarPage
{
    public MiiEditorPage(
        INavigationService navigation,
        IMiiDbService miiDb,
        ISettingsManager settings,
        IMiiNativeRenderer renderer,
        IMiiAnimationLibrary animations,
        ISeasonalCalendar calendar,
        IRandomSystem random,
        MiiEditorRequest request
    )
        : base(new WheelWizardMiiHost(settings), miiDb, renderer, animations, calendar, random, request.Mii)
    {
        BackRequested += () => navigation.NavigateTo<MiiListPage>();
        Saved += () => navigation.NavigateAway(typeof(MiiListPage));
    }
}
