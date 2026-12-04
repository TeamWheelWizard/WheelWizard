namespace WheelWizard.Settings.Types;

using WheelWizard.Localization;

public enum DolphinShaderCompilationMode
{
    Default = 0,
    ExclusiveUberShaders = 1,
    HybridUberShaders = 2,
    SkipDrawing = 3,
}

public static class SettingValues
{
    // These should not be seen, but are instead a placeholder for values. When you then use them to display something
    // you check for this value and replace it with its corresponding value in the language file
    public const string NoName = "no name";
    public const string NoLicense = "no license";
    public const double MinWindowScale = 0.5;
    public const double MaxWindowScale = 2.0;

    public static readonly double[] WindowScales = [0.7, 0.8, 0.9, 1.0, 1.1, 1.2, 1.3, 1.4, 1.5, 1.6, 1.8, 2];

    public static bool IsValidWindowScale(double scale)
    {
        return scale >= MinWindowScale && scale <= MaxWindowScale;
    }

    /// <summary>Six colon-separated hex pairs, the form Dolphin writes for <c>WirelessMac</c>.</summary>
    public static bool IsValidMacAddress(string? value)
    {
        var parts = value?.Trim().Split(':');
        return parts is { Length: 6 } && parts.All(part => part.Length == 2 && part.All(char.IsAsciiHexDigit));
    }

    public static readonly Dictionary<string, string> GFXRenderers = new() //Display name, value
    {
#if WINDOWS
        { "DirectX 11 (Default)", "D3D11" },
        { "DirectX 12", "D3D12" },
#endif
        { "Vulkan", "Vulkan" },
# if MACOS
        { "Metal", "Metal" },
#endif
        { "OpenGL", "OGL" },
    };

    public static readonly Dictionary<string, Func<string>> WhWzLanguages = LocalizationLanguageCatalog.SupportedLanguages.ToDictionary(
        language => language.Code,
        language => (Func<string>)(() => LocalizationProvider.GetLanguageDisplayName(language.Code))
    );
}
