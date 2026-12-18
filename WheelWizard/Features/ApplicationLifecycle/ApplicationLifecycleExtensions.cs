using Microsoft.Extensions.DependencyInjection.Extensions;
using WheelWizard.ApplicationLifecycle.Logging;

namespace WheelWizard.ApplicationLifecycle;

public static class ApplicationLifecycleExtensions
{
    public static IServiceCollection AddApplicationLifecycle(this IServiceCollection services)
    {
        services.AddSingleton<IApplicationStartup, ApplicationStartup>();
        // The app registers its own single instance first; anything else built from these services has none.
        services.TryAddSingleton<IInstanceActivations, SingleInstance.None>();
        services.AddSingleton<IStartupMaintenance, StartupMaintenance>();
        services.AddSingleton<IApplicationLiveUpdates, ApplicationLiveUpdates>();
        services.AddSingleton<ILogFileFactory, LogFileFactory>();
        services.AddSingleton<ApplicationLogFiles>();
        services.AddSingleton<IApplicationLogFiles>(provider => provider.GetRequiredService<ApplicationLogFiles>());
        return services;
    }
}
