using System.IO.Abstractions;

namespace WheelWizard.WiiManagement;

public static class WiiDataPaths
{
    public static string GetMiiDbFilePath(this IPath path, string nandFolder) =>
        path.Combine(nandFolder, "shared2", "menu", "FaceLib", "RFL_DB.dat");

    public static string GetRrFriendFilePath(this IPath path, string nandFolder) =>
        path.Combine(nandFolder, "shared2", "Pulsar", "RRFriend", "RRFriend.pul");

    public static string GetRrRatingFilePath(this IPath path, string nandFolder) =>
        path.Combine(nandFolder, "shared2", "Pulsar", "RRRating", "RRRating.pul");

    public static string GetLegacyRrRatingFilePath(this IPath path, string nandFolder) =>
        path.Combine(nandFolder, "shared2", "Pulsar", "RetroRewind6", "RRRating.pul");

    /// <summary>Pulsar overwrites this one file every time Retro Rewind crashes in Dolphin.</summary>
    public static string GetRrCrashFilePath(this IPath path, string nandFolder) =>
        path.Combine(nandFolder, "shared2", "Pulsar", "RetroRewind6", "Crash.pul");

    /// <summary>Pulsar's OSReport log; it only exists once something has been logged.</summary>
    public static string GetRrOsReportFilePath(this IPath path, string nandFolder) =>
        path.Combine(nandFolder, "shared2", "Pulsar", "RetroRewind6", "OSReport.txt");
}
