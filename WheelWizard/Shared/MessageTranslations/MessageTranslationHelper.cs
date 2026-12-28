using Serilog;
using WheelWizard.Views.Dialogs;
using WheelWizard.Views.Shell;

namespace WheelWizard.Shared.MessageTranslations;

// MAKE SURE EVERY ENUM VALUE HAS A VALUE
// 0xxx = Successes
// 1xxx = Warnings (without tag)
// 2xxx = Warnings (with tag)
// 3xxx = Errors
// ANY OTHER VALUE BELOW 1000 OR ABOVE 3999 is not valid

// When determining if something is an error or a warning, keep in mind the following questions:
// - Is it the user's fault?                                        (e.g. the user entering a wrong path, that's their fault)
// - Is this something that we as WhWz can do anything about?       (e.g. we can't do anything about internet related issues, but a missing file that we should have created is our fault)
// If any of the questions above can be answered with "yes", then it is a warning, otherwise it is an error.

// Note that you can safely re-organize the actual enum numbers. They might be serialized in the future, or screenshots might be taken from the numbers. So those will then be outdated, but thats not a problem
// as longs as wheel wizard it-self never reads and converts the numbers back to the enum values.
public enum MessageTranslation
{
    #region Successes

    Success_StanderdSuccess = 0000,
    Success_PathSettingsSaved = 0001,

    #endregion

    #region Warnings

    // Warning starting with 1 have NO error code displayed, once starting with 2 DO HAVE an error code displayed, like the tag
    // If warning makes sense on its own what the user did wrong, then no tag is needed (1xxx)
    Warning_StanderdWarning = 2000,
    Warning_InvalidPathSettings = 1001,
    Warning_UnkownRendererSelected = 2002,
    Warning_CouldNotFindRoom = 2003,
    Warning_CantDeleteFavMii = 1004,
    Warning_CantViewMod_NotFromBrowser = 1005,
    Warning_CantViewMod_SomethingWrong = 2006,
    Warning_NoMiisFound = 1007,
    Warning_DolphinNotFound = 2008,
    Warning_ModNameCantEmpty = 1009,
    Warning_ModNameInvalid = 1010,
    Warning_UnableToDownloadMod_Files = 1011,
    Warning_DolphinToolSelected = 1012,
    Warning_RecompOperationCancelled = 2013,
    Warning_DiscordInviteNeedsWiiCompiled = 1014,
    Warning_RecompSteamOs = 1015,
    Warning_RecompInstallationBusy = 1016,
    Warning_RecompDownloadTimeout = 1017,
    Warning_RecompUnsupportedDisc = 1018,
    Warning_AwardArchiveInMod = 1019,
    Warning_AwardArchiveInPatches = 1020,
    Warning_RecompBlockedByAppControl = 1021,
    Warning_RecompDamagedDisc = 1022,
    Warning_NotEnoughDiskSpace = 1023,
    Warning_RecompLinuxTools = 1024,
    Warning_DownloadInterrupted = 1025,
    Warning_RecompMacTools = 1026,
    Warning_DolphinCouldNotClose = 1027,

    #endregion

    #region Errors

    // 30xx = random errors
    // 31xx = Mii (related) Errors
    // - 310x = Mii Repository/DB Error
    // - 311x = Mii Serializer Error
    // - 312x = Mii Editor
    // 32xx = External program Errors
    // - 320x = Dolphin related Errors
    Error_StanderdError = 3000,
    Error_ModDownloadFailed = 3001,

    Error_MiiDBAlreadyExists = 3100,
    Error_UpdateMiiDb_InvalidClId = 3101,
    Error_UpdateMiiDb_BlockSizeInvalid = 3102,
    Error_UpdateMiiDb_NoBlockFound = 3103,
    Error_UpdateMiiDb_MiiNotFound = 3104,
    Error_UpdateMiiDb_InvalidMac = 3105,
    Error_UpdateMiiDb_RFLdbNotFound = 3106,
    Error_UpdateMiiDb_CorruptDb = 3107,

    Error_MiiSerializer_MiiNotNull = 3110,
    Error_MiiSerializer_MiiId0 = 3111,
    Error_MiiSerializer_MiiDataLength = 3112,
    Error_MiiSerializer_MiiDataEmpty = 3113,
    Error_MiiSerializer_InvalidMiiData = 3114,
    Error_MiiEditor_CantOpenEditor = 3120,

    Error_FailedCopyMii = 3200,
    Error_FailedInstallDolphin = 3201,

    #endregion
}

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

    public static bool IsOneDriveAccessDenied(OperationError error)
    {
        var message = error.Message;
        var exceptionMessage = error.Exception?.Message;
        var isAccessDenied =
            error.Exception is UnauthorizedAccessException
            || message.Contains("Access is denied", StringComparison.OrdinalIgnoreCase)
            || (
                message.Contains("Access to the path", StringComparison.OrdinalIgnoreCase)
                && message.Contains("denied", StringComparison.OrdinalIgnoreCase)
            );
        if (!isAccessDenied)
            return false;

        return message.Contains("OneDrive", StringComparison.OrdinalIgnoreCase)
            || (exceptionMessage?.Contains("OneDrive", StringComparison.OrdinalIgnoreCase) ?? false);
    }

    public static string GetErrorInfoText(OperationError error)
    {
        if (!IsOneDriveAccessDenied(error))
            return error.Message;

        return $"{error.Message}\n\n{t("message_warning.onedrive_access_denied.extra")}";
    }

    private static MessageBoxWindow CreateMessageBox(OperationError error)
    {
        if (error.MessageTranslation != null)
            return CreateMessageBox((MessageTranslation)error.MessageTranslation, error.TitleReplacements, error.ExtraReplacements);

        return new MessageBoxWindow()
            .SetMessageType(MessageBoxWindow.MessageType.Error)
            .SetTag("Unk")
            .SetTitleText(t("message_error.generic_error.title"))
            .SetInfoText(GetErrorInfoText(error));
    }

    #endregion
}
