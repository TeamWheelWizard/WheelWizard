using WheelWizard.Shared.Binary;
using WheelWizard.WiiManagement.FriendCodes;

namespace WheelWizard.WiiManagement.GameLicense;

public interface IRrRatingReader
{
    /// <summary>
    /// Reads VR and BR values from RRRating.pul file for a given profile ID.
    /// </summary>
    (uint vr, uint br)? ReadRatingFromFile(byte[] fileData, uint profileId);

    /// <summary>
    /// Reads VR and BR values from RRRating.pul file for a given friend code.
    /// </summary>
    (uint vr, uint br)? ReadRatingFromFileByFriendCode(byte[] fileData, string friendCode);
}

public class RrRatingReader : IRrRatingReader
{
    private const uint Magic = 0x52525254; // 'RRRT'
    private const ushort LegacyVersion = 1;
    private const ushort Version = 2;
    private const int MaxProfiles = 100;
    private const int HeaderSize = 8; // IHH = 4 + 2 + 2
    private const int LegacyEntrySize = 16;
    private const int EntrySize = 12;
    private const uint FlagHasData = 0x1;

    /// <summary>
    /// Reads VR and BR values from RRRating.pul file for a given profile ID.
    /// </summary>
    public (uint vr, uint br)? ReadRatingFromFile(byte[] fileData, uint profileId)
    {
        if (profileId == 0 || fileData == null || fileData.Length < HeaderSize)
            return null;

        var magic = BigEndianBinary.BufferToUint32(fileData, 0);
        var version = BigEndianBinary.BufferToUint16(fileData, 4);
        var capacity = BigEndianBinary.BufferToUint16(fileData, 6);
        if (magic != Magic || version is not (LegacyVersion or Version) || capacity != MaxProfiles)
            return null;

        var entrySize = version == LegacyVersion ? LegacyEntrySize : EntrySize;
        var entriesEnd = HeaderSize + entrySize * MaxProfiles;
        if (fileData.Length < entriesEnd)
            return null;

        for (var offset = HeaderSize; offset < entriesEnd; offset += entrySize)
        {
            if (BigEndianBinary.BufferToUint32(fileData, offset) != profileId)
                continue;

            if (version == Version)
                return (BigEndianBinary.BufferToUint32(fileData, offset + 4), BigEndianBinary.BufferToUint32(fileData, offset + 8));

            var flags = BigEndianBinary.BufferToUint32(fileData, offset + 12);
            if ((flags & FlagHasData) == 0)
                continue;

            var vr = BigEndianBinary.BufferToFloat(fileData, offset + 4);
            var br = BigEndianBinary.BufferToFloat(fileData, offset + 8);
            return ((uint)Math.Round(vr * 100), (uint)Math.Round(br * 100));
        }

        return null;
    }

    /// <summary>
    /// Reads VR and BR values from RRRating.pul file for a given friend code.
    /// </summary>
    public (uint vr, uint br)? ReadRatingFromFileByFriendCode(byte[] fileData, string friendCode)
    {
        var profileId = FriendCode.FriendCodeToProfileId(friendCode);
        if (profileId == 0)
            return null;

        return ReadRatingFromFile(fileData, profileId);
    }
}
