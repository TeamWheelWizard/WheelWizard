using System.IO.Abstractions;
using WheelWizard.Dolphin.Paths;
using WheelWizard.Recomp;
using WheelWizard.Settings;
using WheelWizard.Shared.Binary;
using WheelWizard.Shared.IO;
using WheelWizard.Shared.MessageTranslations;

namespace WheelWizard.WiiManagement.MiiManagement;

public interface IMiiRepositoryService
{
    /// <summary>
    /// Loads all 100 Mii data blocks from the Wii Mii database
    /// Returns a list of byte arrays, each representing a Mii block.
    /// </summary>
    List<byte[]> LoadAllBlocks();

    /// <summary>
    /// Saves all Mii data blocks to the Wii Mii database.
    /// Automatically Pads to 100 entries and calculates CRC.
    /// </summary>
    /// <param name="blocks">List of a raw 74 Byte-array Representing a Mii.</param>
    OperationResult SaveAllBlocks(List<byte[]> blocks);

    /// <summary>
    /// Retrieves a raw Mii block by its unique client ID.
    /// returns null if the Mii is not found.
    /// </summary>
    /// <param name="clientId">The Mii's unique client Id</param>
    byte[]? GetRawBlockByAvatarId(uint clientId);

    /// <summary>
    /// Replaces a Mii block in the database that matches the given ID.
    /// </summary>
    /// <param name="clientId">The unique ID of the mii to search for</param>
    /// <param name="newBlock">the new raw Mii data</param>
    OperationResult UpdateBlockByClientId(uint clientId, byte[] newBlock);

    /// <summary>
    /// Adds a new Mii block to the database.
    /// </summary>
    /// <param name="rawMiiData"></param>
    OperationResult AddMiiToBlocks(byte[] rawMiiData);

    /// <summary>
    /// Whether the database file exists or not.
    /// </summary>
    bool Exists();

    /// <summary>Whether the Mii database's checksum matches its contents; <see langword="null"/> when there is no full database.</summary>
    bool? HasValidChecksum();

    /// <summary>
    /// Forcefully creates a new database file.
    /// </summary>
    /// <returns></returns>
    OperationResult ForceCreateDatabase();
}

public class MiiRepositoryServiceService(
    IFileSystem fileSystem,
    ISettingsManager settings,
    IRecompPaths recompPaths,
    IDolphinPaths dolphinPaths,
    IRecompDolphinDataService? recompDolphinData = null
) : IMiiRepositoryService
{
    private const int MiiLength = 74;
    private const int MaxMiiSlots = 100;
    private const int CrcOffset = 0x1F1DE;
    private const int HeaderOffset = 0x04;
    private static readonly byte[] EmptyMii = Enumerable.Repeat((byte)0x00, MiiLength).ToArray();

    private string ResolveMiiDbFilePath()
    {
        if (!settings.IsRecompModeActive())
            return fileSystem.Path.GetMiiDbFilePath(dolphinPaths.WiiFolderPath);

        // Match the launcher's selection, including the runtime's private NAND when no linked
        // NAND is available. A missing copy must never send Mii edits to Dolphin's source NAND.
        var nandFolder = recompDolphinData?.NandFolderPath ?? recompPaths.PrivateNandFolderPath;
        return fileSystem.Path.GetMiiDbFilePath(nandFolder);
    }

    public List<byte[]> LoadAllBlocks()
    {
        var databasePath = ResolveMiiDbFilePath();
        return LoadAllBlocks(databasePath);
    }

    private List<byte[]> LoadAllBlocks(string databasePath)
    {
        var result = new List<byte[]>();

        var database = ReadDatabase(databasePath);
        if (database.Length < HeaderOffset)
            return result;

        using var ms = new MemoryStream(database);
        ms.Seek(HeaderOffset, SeekOrigin.Begin);

        for (var i = 0; i < MaxMiiSlots; i++)
        {
            var block = new byte[MiiLength];
            var read = ms.Read(block, 0, MiiLength);
            if (read < MiiLength)
                break;

            result.Add(block.SequenceEqual(EmptyMii) ? new byte[MiiLength] : block);
        }

        return result;
    }

    public OperationResult SaveAllBlocks(List<byte[]> blocks)
    {
        var databasePath = ResolveMiiDbFilePath();
        return SaveAllBlocks(blocks, databasePath);
    }

    private OperationResult SaveAllBlocks(List<byte[]> blocks, string databasePath)
    {
        if (!fileSystem.File.Exists(databasePath))
            return Fail("RFL_DB.dat not found.", MessageTranslation.Error_UpdateMiiDb_RFLdbNotFound);

        var db = ReadDatabase(databasePath);
        if (db.Length >= CrcOffset + 2)
        {
            // compute CRC over everything before CrcOffset
            var existingCrc = (ushort)((db[CrcOffset] << 8) | db[CrcOffset + 1]);
            var calcCrc = Crc.ComputeCrc16Ccitt(db, 0, CrcOffset);

            if (existingCrc != calcCrc)
            {
                var item1 = $"{existingCrc:X4}";
                var item2 = $"{calcCrc:X4}";
                return Fail(
                    $"Corrupt Mii database (bad CRC 0x{item1}, expected 0x{item2}).",
                    MessageTranslation.Error_UpdateMiiDb_CorruptDb,
                    null,
                    new { actualCrc = item1, expectedCrc = item2 }
                );
            }
        }

        using var ms = new MemoryStream(db);
        ms.Seek(HeaderOffset, SeekOrigin.Begin);

        for (var i = 0; i < MaxMiiSlots; i++)
        {
            var block = i < blocks.Count ? blocks[i] : EmptyMii;
            ms.Write(block, 0, MiiLength);
        }

        if (db.Length >= CrcOffset + 2)
        {
            var crc = Crc.ComputeCrc16Ccitt(db, 0, CrcOffset);
            db[CrcOffset] = (byte)(crc >> 8);
            db[CrcOffset + 1] = (byte)(crc & 0xFF);
        }

        return fileSystem.WriteAllBytesAtomic(databasePath, db, "Failed to save RFL_DB.dat.");
    }

    public byte[]? GetRawBlockByAvatarId(uint clientId)
    {
        var databasePath = ResolveMiiDbFilePath();
        if (clientId == 0)
            return null;

        var blocks = LoadAllBlocks(databasePath);
        foreach (var block in blocks)
        {
            if (block.Length != MiiLength)
                continue;

            var thisId = BigEndianBinary.BufferToUint32(block, 0x18);
            if (thisId == clientId)
                return block;
        }

        return null;
    }

    public bool Exists()
    {
        var databasePath = ResolveMiiDbFilePath();
        return fileSystem.File.Exists(databasePath);
    }

    public OperationResult ForceCreateDatabase()
    {
        var databasePath = ResolveMiiDbFilePath();
        if (fileSystem.File.Exists(databasePath))
            return Fail("Database already exists.", MessageTranslation.Error_MiiDBAlreadyExists);

        var db = new byte[779_968];
        // first 4 bytes should be the RNOD magic "RNOD"
        db[0] = 0x52;
        db[1] = 0x4E;
        db[2] = 0x4F;
        db[3] = 0x44;

        db[0x1CE0 + 0x0C] = 0x80;
        //and at offset 0x01d00 we have the RNHD magic "RNHD"
        db[0x1D00] = 0x52;
        db[0x1D01] = 0x4E;
        db[0x1D02] = 0x48;
        db[0x1D03] = 0x44;

        db[0x1D04] = 0xFF;
        db[0x1D05] = 0xFF;
        db[0x1D06] = 0xFF;
        db[0x1D07] = 0xFF;

        var crc = Crc.ComputeCrc16Ccitt(db, 0, CrcOffset);
        db[CrcOffset] = (byte)(crc >> 8);
        db[CrcOffset + 1] = (byte)(crc & 0xFF);

        return fileSystem.WriteAllBytesAtomic(databasePath, db, "Failed to create RFL_DB.dat.");
    }

    public OperationResult UpdateBlockByClientId(uint clientId, byte[] newBlock)
    {
        var databasePath = ResolveMiiDbFilePath();
        if (clientId == 0)
            return Fail("Invalid Client ID.", MessageTranslation.Error_UpdateMiiDb_InvalidClId);
        if (newBlock.Length != MiiLength)
            return Fail("Mii block size invalid.", MessageTranslation.Error_UpdateMiiDb_BlockSizeInvalid);
        if (!fileSystem.File.Exists(databasePath))
            return Fail("RFL_DB.dat not found.", MessageTranslation.Error_UpdateMiiDb_RFLdbNotFound);

        var allBlocks = LoadAllBlocks(databasePath);
        var updated = false;

        foreach (var t in allBlocks)
        {
            var block = t;
            if (block.Length != MiiLength)
                continue;

            var thisId = BigEndianBinary.BufferToUint32(block, 0x18);
            if (thisId != clientId)
                continue;

            Array.Copy(newBlock, 0, t, 0, MiiLength);
            updated = true;
            break;
        }

        return !updated ? Fail("Mii not found.", MessageTranslation.Error_UpdateMiiDb_MiiNotFound) : SaveAllBlocks(allBlocks, databasePath);
    }

    public bool? HasValidChecksum()
    {
        var db = ReadDatabase(ResolveMiiDbFilePath());
        if (db.Length < CrcOffset + 2)
            return null;
        var stored = (ushort)((db[CrcOffset] << 8) | db[CrcOffset + 1]);
        return stored == Crc.ComputeCrc16Ccitt(db, 0, CrcOffset);
    }

    private byte[] ReadDatabase(string databasePath)
    {
        try
        {
            return fileSystem.File.Exists(databasePath) ? fileSystem.File.ReadAllBytes(databasePath) : [];
        }
        catch
        {
            return [];
        }
    }

    public OperationResult AddMiiToBlocks(byte[]? rawMiiData)
    {
        var databasePath = ResolveMiiDbFilePath();
        if (rawMiiData is not { Length: MiiLength })
            return Fail("Invalid Mii block size.");

        // Load all 100 blocks.
        var blocks = LoadAllBlocks(databasePath);
        var inserted = false;

        // Look for an empty slot.
        for (var i = 0; i < blocks.Count; i++)
        {
            if (!blocks[i].SequenceEqual(EmptyMii))
                continue;

            blocks[i] = rawMiiData;
            inserted = true;
            break;
        }

        return !inserted ? Fail("No empty Mii slot available.") : SaveAllBlocks(blocks, databasePath);
    }
}
