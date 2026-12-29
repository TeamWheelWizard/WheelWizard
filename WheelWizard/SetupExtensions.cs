using WheelWizard.ApplicationData;
using WheelWizard.ApplicationIntegration;
using WheelWizard.ApplicationLifecycle;
using WheelWizard.AutoUpdating;
using WheelWizard.Branding;
using WheelWizard.CrashReporting;
using WheelWizard.CustomCharacters;
using WheelWizard.CustomDistributions;
using WheelWizard.DiscImages;
using WheelWizard.DolphinInstaller;
using WheelWizard.Features.Archives;
using WheelWizard.Features.Patches;
using WheelWizard.GameBanana;
using WheelWizard.GitHub;
using WheelWizard.Launching;
using WheelWizard.Localization;
using WheelWizard.MiiAnimations;
using WheelWizard.MiiImages;
using WheelWizard.MiiRendering;
using WheelWizard.Mods;
using WheelWizard.Onboarding;
using WheelWizard.Recomp;
using WheelWizard.RewindWrapped;
using WheelWizard.RrRooms;
using WheelWizard.Settings;
using WheelWizard.Views.Shell;
using WheelWizard.WheelWizardData;
using WheelWizard.WiiManagement;

namespace WheelWizard;

public static class SetupExtensions
{
    /// <summary>Composes feature services and their desktop presentation adapters.</summary>
    public static void AddWheelWizardServices(this IServiceCollection services, IApplicationDataLocation? applicationData = null)
    {
        services.AddSharedServices();
        services.AddApplicationData(applicationData);
        services.AddApplicationIntegration();
        services.AddApplicationLifecycle();
        services.AddLaunching();
        services.AddDolphinInstaller();
        services.AddLocalization();
        services.AddSettings();
        services.AddCustomCharacters();
        services.AddAutoUpdating();
        services.AddBranding();
        services.AddGitHub();
        services.AddRrRooms();
        services.AddRewindWrapped();
        services.AddWhWzData();
        services.AddDiscImages();
        services.AddWiiManagement();
        services.AddGameBanana();
        services.AddMiiHostServices();
        services.AddMiiImages();
        services.AddMiiAnimations();
        services.AddCustomDistributionService();
        services.AddArchives();
        services.AddPatches();
        services.AddMods();
        services.AddRecomp();
        services.AddCrashReporting();
        services.AddOnboarding();
        services.AddPresentation();
    }
}
