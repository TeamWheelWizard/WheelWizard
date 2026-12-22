namespace WheelWizard.RewindWrapped;

public static class RewindWrappedExtensions
{
    public static IServiceCollection AddRewindWrapped(this IServiceCollection services)
    {
        services.AddSingleton<IRewindRecapService, RewindRecapService>();
        return services;
    }
}
