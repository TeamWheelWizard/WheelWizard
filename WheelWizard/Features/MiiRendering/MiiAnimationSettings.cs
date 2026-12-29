using WheelWizard.MiiAnimations;
using WheelWizard.Settings;
using WheelWizard.Settings.Types;

namespace WheelWizard.MiiRendering;

/// <summary>Lets the shared Mii views follow the app's animations setting.</summary>
public sealed class MiiAnimationSettings : IMiiAnimationSettings
{
    private readonly Setting<bool> _setting;

    public MiiAnimationSettings(ISettingsManager settings)
    {
        _setting = settings.ENABLE_ANIMATIONS;
        _setting.Changed += _ => Changed?.Invoke();
    }

    public bool Enabled => _setting.Get();

    public event Action? Changed;
}
