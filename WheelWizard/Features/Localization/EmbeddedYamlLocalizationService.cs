using System.Reflection;

namespace WheelWizard.Localization;

public sealed class EmbeddedYamlLocalizationService : YamlLocalizationService
{
    public EmbeddedYamlLocalizationService()
        : base(typeof(YamlLocalizationService).Assembly, typeof(EmbeddedYamlLocalizationService).Assembly) { }

    public EmbeddedYamlLocalizationService(Assembly resourceAssembly)
        : base(resourceAssembly) { }
}
