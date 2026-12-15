using WheelWizard.Dolphin.Paths;
using WheelWizard.Recomp;
using WheelWizard.Settings;

namespace WheelWizard.WiiManagement;

public enum GameNandKind
{
    /// <summary>Dolphin's own NAND, for Retro Rewind in Dolphin.</summary>
    Dolphin,

    /// <summary>WiiCompiled shares Dolphin's live NAND.</summary>
    WiiCompiledShared,

    /// <summary>WiiCompiled uses Wheel Wizard's copy of Dolphin's NAND.</summary>
    WiiCompiledCopy,

    /// <summary>WiiCompiled uses its own private NAND.</summary>
    WiiCompiledPrivate,
}

public sealed record GameNand(string FolderPath, GameNandKind Kind);

/// <summary>
/// The NAND the game reads its Wii data from (Miis, RRRating.pul, RRFriend.pul) in the active mode. In WiiCompiled
/// mode that is not Dolphin's NAND unless sharing is on, so reading Dolphin's would show stale or missing data.
/// </summary>
public interface IGameNandLocator
{
    GameNand Current { get; }
}

public sealed class GameNandLocator(
    ISettingsManager settings,
    IRecompPaths recompPaths,
    IDolphinPaths dolphinPaths,
    IRecompDolphinDataService? recompDolphinData = null
) : IGameNandLocator
{
    public GameNand Current => Resolve(settings, recompPaths, dolphinPaths, recompDolphinData);

    public static GameNand Resolve(
        ISettingsManager settings,
        IRecompPaths recompPaths,
        IDolphinPaths dolphinPaths,
        IRecompDolphinDataService? recompDolphinData
    )
    {
        if (!settings.IsRecompModeActive())
            return new(dolphinPaths.WiiFolderPath, GameNandKind.Dolphin);

        // Match the launcher's selection, including the runtime's private NAND when no linked NAND is available.
        // A missing copy must never send edits to Dolphin's source NAND.
        if (recompDolphinData?.NandFolderPath is { } linked)
            return new(linked, recompDolphinData.IsSharingEnabled ? GameNandKind.WiiCompiledShared : GameNandKind.WiiCompiledCopy);
        return new(recompPaths.PrivateNandFolderPath, GameNandKind.WiiCompiledPrivate);
    }
}
