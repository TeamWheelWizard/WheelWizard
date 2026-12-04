using WheelWizard.ApplicationIntegration;
using WheelWizard.Shared.MessageTranslations;

namespace WheelWizard.ApplicationIntegration.Presentation;

public sealed class DiscordInvitePresentation : IDiscordInvitePresentation
{
    public void ShowWiiCompiledRequired() => MessageTranslationHelper.ShowMessage(MessageTranslation.Warning_DiscordInviteNeedsWiiCompiled);
}
