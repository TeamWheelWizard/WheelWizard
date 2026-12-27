using Serilog;
using WheelWizard.Views.Dialogs;
using WheelWizard.Views.Shell;

namespace WheelWizard.Shared.MessageTranslations;

public static class MessageTranslationHelper
{
    /// <summary>
    /// Returns the translation related to this message enum
    /// </summary>
    /// <returns>(Title, additional information)</returns>
    public static (string, string?) GetTranslationText(MessageTranslation msg)
    {
        return msg switch
        {
            #region Successes

            MessageTranslation.Success_StanderdSuccess => ("Success", "Completed successfully!"),
            MessageTranslation.Success_PathSettingsSaved => (
                t("message_success.settings_saved.title"),
                t("message_success.settings_saved.title")
            ),

            #endregion

            #region Warnings

            MessageTranslation.Warning_StanderdWarning => ("Warning", "Something went wrong!"),
            MessageTranslation.Warning_AwardArchiveInMod => (
                t("message_warning.award_archive.title"),
                t("message_warning.award_archive.mods")
            ),
            MessageTranslation.Warning_AwardArchiveInPatches => (
                t("message_warning.award_archive.title"),
                t("message_warning.award_archive.files")
            ),
            MessageTranslation.Warning_InvalidPathSettings => (
                t("message_warning.invalid_paths.title"),
                t("message_warning.invalid_paths.extra")
            ),
            MessageTranslation.Warning_UnkownRendererSelected => ("Unknown renderer selected", "Unknown renderer selected: %{renderer}"),
            MessageTranslation.Warning_CouldNotFindRoom => (
                "Couldn't find the room",
                "Whoops, could not find the room that this player is supposedly playing in"
            ),
            MessageTranslation.Warning_CantDeleteFavMii => (
                t("message_warning.cannot_delete_fav_mii.title"),
                t("message_warning.cannot_delete_fav_mii.extra")
            ),

            MessageTranslation.Warning_CantViewMod_SomethingWrong => (
                t("message_warning.cant_view_mod.title"),
                t("message_warning.cant_view_mod.extra.something_else")
            ),
            MessageTranslation.Warning_CantViewMod_NotFromBrowser => (
                t("message_warning.cant_view_mod.title"),
                t("message_warning.cant_view_mod.extra.not_from_browser")
            ),
            MessageTranslation.Warning_NoMiisFound => ("No Miis Found", "There are no other Miis available to select."),
            MessageTranslation.Warning_DolphinNotFound => (
                t("message_warning.dolphin_not_found.title"),
                t("message_warning.dolphin_not_found.extra")
            ),
            MessageTranslation.Warning_DolphinToolSelected => (
                t("message_warning.dolphin_tool_selected.title"),
                t("message_warning.dolphin_tool_selected.extra")
            ),
            MessageTranslation.Warning_DolphinCouldNotClose => (
                t("message_warning.dolphin_could_not_close.title"),
                t("message_warning.dolphin_could_not_close.extra")
            ),
            MessageTranslation.Warning_ModNameCantEmpty => (
                t("message_warning.mod_name_empty.title"),
                t("message_warning.mod_name_empty.extra")
            ),
            MessageTranslation.Warning_ModNameInvalid => (
                t("message_warning.mod_name_invalid.title"),
                t("message_warning.mod_name_invalid.extra")
            ),
            MessageTranslation.Warning_UnableToDownloadMod_Files => (
                t("message_warning.unable_download_mod.title"),
                t("message_warning.unable_download_mod.extra")
            ),
            MessageTranslation.Warning_RecompOperationCancelled => (
                t("message_warning.recomp_operation_cancelled.title"),
                t("message_warning.recomp_operation_cancelled.extra")
            ),
            MessageTranslation.Warning_RecompUnsupportedDisc => (
                t("message_warning.recomp_unsupported_disc.title"),
                t("message_warning.recomp_unsupported_disc.extra")
            ),
            MessageTranslation.Warning_RecompDamagedDisc => (
                t("message_warning.recomp_damaged_disc.title"),
                t("message_warning.recomp_damaged_disc.extra")
            ),
            MessageTranslation.Warning_RecompDownloadTimeout => (
                t("message_warning.recomp_download_timeout.title"),
                t("message_warning.recomp_download_timeout.extra")
            ),
            MessageTranslation.Warning_RecompInstallationBusy => (
                t("message_warning.recomp_installation_busy.title"),
                t("message_warning.recomp_installation_busy.extra")
            ),
            MessageTranslation.Warning_RecompSteamOs => (
                t("message_warning.recomp_steam_os.title"),
                t("message_warning.recomp_steam_os.extra")
            ),
            MessageTranslation.Warning_NotEnoughDiskSpace => (t("message_warning.disk_full.title"), t("message_warning.disk_full.extra")),
            MessageTranslation.Warning_RecompLinuxTools => (
                t("message_warning.recomp_linux_tools.title"),
                t("message_warning.recomp_linux_tools.extra")
            ),
            MessageTranslation.Warning_RecompMacTools => (
                t("message_warning.recomp_mac_tools.title"),
                t("message_warning.recomp_mac_tools.extra")
            ),
            MessageTranslation.Warning_DownloadInterrupted => (
                t("message_warning.download_interrupted.title"),
                t("message_warning.download_interrupted.extra")
            ),
            MessageTranslation.Warning_RecompBlockedByAppControl => (
                t("message_warning.recomp_app_control.title"),
                t("message_warning.recomp_app_control.extra")
            ),
            MessageTranslation.Warning_DiscordInviteNeedsWiiCompiled => (
                t("message_warning.discord_invite_needs_wiicompiled.title"),
                t("message_warning.discord_invite_needs_wiicompiled.extra")
            ),

            #endregion

            #region Errors

            MessageTranslation.Error_StanderdError => ("Standard Error", "Something went wrong!"),
            MessageTranslation.Error_ModDownloadFailed => (
                t("message_error.mod_download_fail.title"),
                t("message_error.mod_download_fail.extra")
            ),
            MessageTranslation.Error_FailedCopyMii => ("Failed to copy Mii", "%{error}"),
            MessageTranslation.Error_MiiDBAlreadyExists => (t("message_error.failed_create_mii_db.title"), "Database already exists."),
            MessageTranslation.Error_UpdateMiiDb_InvalidClId => ("Invalid Client ID.", "The client ID attached to this Mii is invalid."),
            MessageTranslation.Error_UpdateMiiDb_BlockSizeInvalid => ("Mii block size invalid.", null),
            MessageTranslation.Error_UpdateMiiDb_NoBlockFound => ("Mii block not found.", null),
            MessageTranslation.Error_UpdateMiiDb_MiiNotFound => ("Mii not found", null),
            MessageTranslation.Error_UpdateMiiDb_InvalidMac => ("Invalid MAC Address", "The MAC attached to this Mii is invalid."),
            MessageTranslation.Error_UpdateMiiDb_RFLdbNotFound => ("RFL_DB.dat not found", "The RFL_DB.dat file could not be found."),
            MessageTranslation.Error_UpdateMiiDb_CorruptDb => (
                "Corrupt Mii Database",
                "Corrupt Mii database (bad CRC 0x%{actualCrc}, expected 0x%{expectedCrc})."
            ),
            MessageTranslation.Error_MiiSerializer_MiiNotNull => ("Mii cannot be null", null),
            MessageTranslation.Error_MiiSerializer_MiiId0 => ("Mii ID cannot be 0", null),
            MessageTranslation.Error_MiiSerializer_MiiDataLength => ("Invalid Mii data length.", null),
            MessageTranslation.Error_MiiSerializer_MiiDataEmpty => ("Mii data is empty.", null),
            MessageTranslation.Error_MiiSerializer_InvalidMiiData => ("Invalid Mii data", "The Mii '%{error}' is invalid."),

            MessageTranslation.Error_MiiEditor_CantOpenEditor => ("Cant open Mii Editor", "%{error}"),

            MessageTranslation.Error_FailedInstallDolphin => (
                t("message_error.failed_install_dolphin.title"),
                t("message_error.failed_install_dolphin.extra")
            ),

            #endregion

            _ => ("Message", $"Unknown translation for: {msg.ToString()}"),
        };
    }

    #region Base Stuff

    /// <summary>
    ///  Shows a message box with the given message enum.
    /// </summary>
    // #todo: move the popup methods into an injected presentation service so shared code only handles translation data.
    public static void ShowMessage(MessageTranslation msg, object? titleReplacements = null, object? extraReplacements = null) =>
        CreateMessageBox(msg, titleReplacements, extraReplacements).Show();

    public static void ShowMessage(OperationError error) => ShowMessage(error, null);

    public static void ShowMessage(OperationError error, Action<MessageBoxWindow>? customize)
    {
        LogOperationError(error);
        var box = CreateMessageBox(error);
        customize?.Invoke(box);
        box.Show();
    }

    public static Task AwaitMessageAsync(MessageTranslation msg, object? titleReplacements = null, object? extraReplacements = null) =>
        CreateMessageBox(msg, titleReplacements, extraReplacements).ShowDialog();

    public static Task AwaitMessageAsync(OperationError error)
    {
        LogOperationError(error);
        return CreateMessageBox(error).ShowDialog();
    }

    private static void LogOperationError(OperationError error)
    {
        if (error.Exception != null)
        {
            Log.Error(error.Exception, "Showing operation error: {Message}", error.Message);
            return;
        }

        Log.Warning("Showing operation error: {Message}", error.Message);
    }

    private static MessageBoxWindow CreateMessageBox(
        MessageTranslation msg,
        object? titleReplacements = null,
        object? extraReplacements = null
    )
    {
        var (title, extraText) = GetTranslationText(msg);
        var type =
            (int)msg < 1000 ? MessageBoxWindow.MessageType.Message
            : (int)msg < 3000 ? MessageBoxWindow.MessageType.Warning
            : MessageBoxWindow.MessageType.Error;
        var box = new MessageBoxWindow().SetMessageType(type).SetTitleText(tFormat(title, titleReplacements));
        if (extraText == null)
            box.SetInfoText(tFormat(title, titleReplacements));
        else
            box.SetInfoText(tFormat(extraText, extraReplacements));

        if ((int)msg >= 2000)
            box.SetTag($"{(int)msg}");
        if (msg == MessageTranslation.Warning_RecompSteamOs)
            box.SetLink(ViewUtils.WheelWizardFlathubUrl, t("message_warning.recomp_steam_os.link"));

        return box;
    }

    private static MessageBoxWindow CreateMessageBox(OperationError error)
    {
        if (error.MessageTranslation != null)
            return CreateMessageBox((MessageTranslation)error.MessageTranslation, error.TitleReplacements, error.ExtraReplacements);

        return new MessageBoxWindow()
            .SetMessageType(MessageBoxWindow.MessageType.Error)
            .SetTag("Unk")
            .SetTitleText(t("message_error.generic_error.title"))
            .SetInfoText(error.Message);
    }

    #endregion
}
