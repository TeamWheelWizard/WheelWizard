namespace WheelWizard.MiiRendering;

public static class MiiRenderingEndpoints
{
    public const string ArchiveBaseUrl = "https://web.archive.org";
    public const string ResourceArchivePath =
        "/web/20180502054513id_/http://download-cdn.miitomo.com/native/20180125111639/android/v2/asset_model_character_mii_AFLResHigh_2_3_dat.zip";

    /// <summary>The full archive address, shown in errors so users can check whether something blocks it.</summary>
    public const string ResourceArchiveUrl = ArchiveBaseUrl + ResourceArchivePath;
}
