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
            }
            else
            {
                // Other regions can have a different friend in this slot.
                var key = destination[..8];
                if (!key.SequenceEqual(entry[..8]))
                {
                    if (key.ContainsAnyExcept((byte)0) && !key.SequenceEqual(oldEntry[..8]))
                        continue;
                    destination.Clear();
                }
                entry.CopyTo(destination);
            }
            token.CopyTo(savedToken);
            changed = true;
        }

        return changed;
    }
}
