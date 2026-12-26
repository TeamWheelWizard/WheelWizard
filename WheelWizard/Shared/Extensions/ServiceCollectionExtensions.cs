using System.Text.Json;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Refit;
using WheelWizard.Shared.Services;

namespace WheelWizard.Shared;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddWhWzRefitApi<T>(
        this IServiceCollection services,
        string baseAddress,
        JsonSerializerOptions? options = null
    )
        where T : class
    {
        services.TryAddSingleton<RequestShutdown>();
        var builder = services
            .AddRefitClient<T>(new() { ContentSerializer = new SystemTextJsonContentSerializer(options ?? JsonSerializerOptions.Default) })
            .ConfigureHttpClient(
                (sp, client) =>
                {
                    client.ConfigureWheelWizardClient(sp);

                    client.BaseAddress = new(baseAddress);
                }
            );
        builder.AddStandardResilienceHandler();
        // Disposing the resilience handler waits for its running requests, so they have to be cancelled before that. This is created
        // later and therefore disposed earlier; being the outermost handler, it ends the retries as well.
        builder.ConfigureAdditionalHttpMessageHandlers(
            (handlers, provider) => handlers.Insert(0, new RequestShutdownHandler(provider.GetRequiredService<RequestShutdown>()))
        );

        return services;
    }
}
