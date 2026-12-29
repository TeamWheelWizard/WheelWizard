using System.Runtime.CompilerServices;

namespace WheelWizard.Localization;

public static class LocalizationExtensions
{
    // warnings can be shown before service registration
    [ModuleInitializer]
    internal static void Initialize() => LocalizationProvider.SetDefault(static () => new EmbeddedYamlLocalizationService());

    public static IServiceCollection AddLocalization(this IServiceCollection services) =>
        services.AddSingleton(_ => LocalizationProvider.Current);
}
