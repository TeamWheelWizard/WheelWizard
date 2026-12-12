using WheelWizard.Shared.Binary;

namespace WheelWizard.WiiManagement.GameLicense;

// Both formats keep friend entries and DWC tokens in separate arrays.
internal sealed class FriendRoster
{
    private const int LegacyCount = 30;
    private const int ExpandedCount = 120;
    private const int CompactEntrySize = 0x70;
    public const int TokenSize = 0x0C;
    private const int RosterSize = ExpandedCount * (CompactEntrySize + TokenSize);
    public const int FileSize = 4 * RosterSize;

    // First word of the DWC friend data: bits 11-12 hold the type, bit 13 is set once the friend added you back.
    private const uint DwcFriendTypeMask = 0x1800;
    public const uint DwcFriendTypeFriendKey = 0x1000;
    private const uint DwcFriendTypeProfileId = 0x1800;
    private const uint DwcFriendBuddyFlag = 0x2000;

    public byte[] Data { get; }
    public int Count { get; }
    public int EntrySize { get; }
    private readonly int _entries;
    private readonly int _tokens;

    private FriendRoster(byte[] data, int count, int entrySize, int entries, int tokens)
    {
        Data = data;
        Count = count;
        EntrySize = entrySize;
        _entries = entries;
        _tokens = tokens;
    }

    public static FriendRoster FromSave(byte[] save, int licenseOffset) =>
        new(save, LegacyCount, 0x1C0, licenseOffset + 0x56D0, licenseOffset + 0x8B50);

    public static FriendRoster FromRrFriend(byte[] file, int licenseIndex)
    {
        var offset = licenseIndex * RosterSize;
        return new(file, ExpandedCount, CompactEntrySize, offset, offset + ExpandedCount * CompactEntrySize);
    }

    public int EntryOffset(int index) => _entries + index * EntrySize;

    public int TokenOffset(int index) => _tokens + index * TokenSize;

    private uint TokenType(int index) => BigEndianBinary.BufferToUint32(Data, TokenOffset(index)) & DwcFriendTypeMask;

    public bool HasToken(int index) => TokenType(index) != 0;

    public uint TokenProfileId(int index) =>
        TokenType(index) is DwcFriendTypeFriendKey or DwcFriendTypeProfileId
            ? BigEndianBinary.BufferToUint32(Data, TokenOffset(index) + 4)
            : 0;

    public bool IsRegistered(int index) =>
        TokenType(index) == DwcFriendTypeProfileId
        && (BigEndianBinary.BufferToUint32(Data, TokenOffset(index)) & DwcFriendBuddyFlag) != 0
        && TokenProfileId(index) == BigEndianBinary.BufferToUint32(Data, EntryOffset(index) + 4);

    public bool CopyChangesToSave(byte[] original, FriendRoster save)
    {
        var changed = false;
        for (var i = 0; i < LegacyCount; i++)
        {
            var entry = Data.AsSpan(EntryOffset(i), CompactEntrySize);
            var token = Data.AsSpan(TokenOffset(i), TokenSize);
            var oldEntry = original.AsSpan(EntryOffset(i), CompactEntrySize);
            var oldToken = original.AsSpan(TokenOffset(i), TokenSize);
            var destination = save.Data.AsSpan(save.EntryOffset(i), save.EntrySize);
            var savedToken = save.Data.AsSpan(save.TokenOffset(i), TokenSize);
            if (entry.SequenceEqual(oldEntry))
            {
                // An orphan token can share its slot with a different friend in the save.
                if (token.SequenceEqual(oldToken) || !savedToken.SequenceEqual(oldToken))
                    continue;
                token.CopyTo(savedToken);
            }
            else
            {
                // A legacy token can belong to a friend in another slot.
                var removing = !entry[..8].ContainsAnyExcept((byte)0);
                var profileId = BigEndianBinary.BufferToUint32(removing ? original : Data, EntryOffset(i) + 4);
                if (save.HasToken(i) && (profileId == 0 || save.TokenProfileId(i) != profileId))
                    continue;

                // Other regions can have a different friend in this slot.
                var key = destination[..8];
                if (!key.SequenceEqual(entry[..8]))
                {
                    if (key.ContainsAnyExcept((byte)0) && !key.SequenceEqual(oldEntry[..8]))
                        continue;
                    destination.Clear();
                }
                entry.CopyTo(destination);
                if (removing)
                    savedToken.Clear();
                else
                    token.CopyTo(savedToken);
            }
            changed = true;
        }

        return changed;
    }
}
