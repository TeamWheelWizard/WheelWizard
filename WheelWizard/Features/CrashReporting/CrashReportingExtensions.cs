using System.Net.Http;
using WheelWizard.Shared;

namespace WheelWizard.CrashReporting;

public static class CrashReportingExtensions
{
    public static IServiceCollection AddCrashReporting(this IServiceCollection services)
    {
        services
            .AddHttpClient(CrashReportUploader.HttpClientName)
            .ConfigureHttpClient(
                (serviceProvider, client) =>
                {
                    client.ConfigureWheelWizardClient(serviceProvider);
                    client.Timeout = TimeSpan.FromSeconds(30);
                }
            )
            // The endpoint is fixed; following a redirect would send the logs somewhere else.
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });

        services.AddSingleton<ICrashReportEnvironment, CrashReportEnvironment>();
        services.AddSingleton<ICrashReportCollector, CrashReportCollector>();
        services.AddSingleton<ICrashReportUploader, CrashReportUploader>();
        return services;
    }
}
