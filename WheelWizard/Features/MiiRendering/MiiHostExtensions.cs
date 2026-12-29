using WheelWizard.MiiAnimations;
using WheelWizard.MiiRendering.FaceLibrary;

namespace WheelWizard.MiiRendering;

public static class MiiHostExtensions
{
    /// <summary>What the shared Mii rendering needs from this app: the user's game file and settings.</summary>
    public static IServiceCollection AddMiiHostServices(this IServiceCollection services)
    {
        services.AddSingleton<IMiiFaceLibrary, MiiFaceLibrary>();
        services.AddSingleton<IMiiAnimationSettings, MiiAnimationSettings>();
        return services;
    }
}
