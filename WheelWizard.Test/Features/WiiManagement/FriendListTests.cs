using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Testably.Abstractions.Testing;
using WheelWizard.CustomDistributions;
using WheelWizard.Dolphin.Paths;
using WheelWizard.Models.Enums;
using WheelWizard.RrRooms;
using WheelWizard.Settings;
using WheelWizard.Shared.Binary;
using WheelWizard.Shared.Platform;
using WheelWizard.Shared.Polling;
using WheelWizard.Shared.Processes;
using WheelWizard.WiiManagement;
using WheelWizard.WiiManagement.FriendCodes;
using WheelWizard.WiiManagement.GameLicense;
using WheelWizard.WiiManagement.MiiManagement;
using WheelWizard.WiiManagement.MiiManagement.Domain.Mii;

namespace WheelWizard.Test.Features.WiiManagement;

public class FriendListTests
{
    private const string SavePath = "/saves/RMCP/rksys.dat";
    private const string RosterPath = "/nand/shared2/Pulsar/RRFriend/RRFriend.pul";
    private const int RosterSize = 0x3A20;
    private const int RkpdOffset = 0x08;
    private const uint LicenseProfileId = 12345;

    private const string FriendFc = "3484-8484-8484";
    private const uint FriendPid = 592497508;
    private const uint FriendChecksum = 81;

    // Friend code checksum (MD5) of 0
    private const string ZeroChecksumFc = "0009-9999-9999";
    private const uint ZeroChecksumPid = 999999999;

    private static readonly Mii FriendMii = MiiSerializer
        .Deserialize("AAAAQgBlAGUAAAAAAAAAAAAAAAAAAEBAgeGIAcKv7BAABEJBMb0oogiMCEgUTbiNAIoAiiUFAAAAAAAAAAAAAAAAAAAAAAAAAAA=")
        .Value;

    [Fact]
    public void AddFriend_WritesTheEntryTheGameWritesForAFriendCode()
    {
        var (service, fs, _) = Create(NewSave());

        Assert.True(service.AddFriend(0, FriendFc, FriendMii, 29_367).IsSuccess);

        var data = fs.File.ReadAllBytes(SavePath);
        var main = MainOffset(0);
        Assert.Equal(new byte[] { 0x00, 0x00, 0x00, 0x51, 0x23, 0x50, 0xCB, 0x64 }, data[main..(main + 8)]);
        Assert.Equal(0x0003u, BigEndianBinary.BufferToUint16(data, main + 0x10));
        Assert.Equal(293u, BigEndianBinary.BufferToUint16(data, main + 0x16));
        Assert.Equal(0, data[main + 0x66]);
        Assert.All(data[(main + 0x67)..(main + 0x1C0)], b => Assert.Equal(0, b));
        Assert.Equal(
            new byte[] { 0x00, 0x00, 0x10, 0x00, 0x23, 0x50, 0xCB, 0x64, 0x00, 0x00, 0x00, 0x51 },
            data[DwcOffset(0)..(DwcOffset(0) + 12)]
        );

        var friend = Assert.Single(service.ActiveCurrentFriends);
        Assert.Equal(FriendFc, friend.FriendCode);
        Assert.True(friend.IsPending);
    }

    [Fact]
    public void AddFriend_RejectsProfileIdsTheGamesFriendKeyResolverCannotUse()
    {
        var save = NewSave();
        var (service, fs, _) = Create(save);

        Assert.True(service.AddFriend(0, FriendCodeOf((uint)int.MaxValue + 1), FriendMii).IsFailure);

        Assert.Equal(save, fs.File.ReadAllBytes(SavePath));
        Assert.Empty(service.ActiveCurrentFriends);
    }

    [Fact]
    public void AddFriend_KeepsAZeroChecksumInTheFriendKey()
    {
        var (service, fs, _) = Create(NewSave());

        Assert.True(service.AddFriend(0, ZeroChecksumFc, FriendMii).IsSuccess);

        var data = fs.File.ReadAllBytes(SavePath);
        Assert.Equal(0x1000u, BigEndianBinary.BufferToUint32(data, DwcOffset(0)));
        Assert.Equal(ZeroChecksumPid, BigEndianBinary.BufferToUint32(data, DwcOffset(0) + 4));
        Assert.Equal(0u, BigEndianBinary.BufferToUint32(data, DwcOffset(0) + 8));
        Assert.Equal(0x0003u, BigEndianBinary.BufferToUint16(data, MainOffset(0) + 0x10));
    }

    [Theory]
    [InlineData((ushort)0x0003, 0x1000u, false, true)] // Added by the game, waiting for its info
    [InlineData((ushort)0x0003, 0x3800u, false, false)] // Registered, info not downloaded yet
    [InlineData((ushort)0x0001, 0x3800u, true, false)] // Registered
    [InlineData((ushort)0x0001, 0x1000u, true, true)] // Waiting for the friend to add back
    [InlineData((ushort)0x0001, 0x1800u, true, true)] // Known profile ID, but not added back
    public void LoadLicense_ListsFriendsByFlagsAndDerivesPendingFromDwc(ushort flags, uint dwcType, bool withMii, bool pending)
    {
        var save = NewSave();
        PutFriend(save, 0, FriendPid, flags, dwcType, withMii);

        var (service, _, _) = Create(save);

        var friend = Assert.Single(service.ActiveCurrentFriends);
        Assert.Equal(FriendFc, friend.FriendCode);
        Assert.Equal(pending, friend.IsPending);
        Assert.Equal(withMii, friend.Mii != null);
    }

    [Fact]
    public void AddFriend_RepairsAnExistingFriendWhenTheListIsFull()
    {
        var save = NewSave();
        PutReleasedWheelWizardFriend(save, 0, FriendPid);
        for (var slot = 1; slot < 30; slot++)
            PutFriend(save, slot, 1000 + (uint)slot, 0x0003, 0x1000, withMii: false);
        var (service, fs, _) = Create(save);

        Assert.True(service.AddFriend(0, FriendFc, FriendMii).IsSuccess);

        Assert.Equal(30, service.ActiveCurrentFriends.Count);
        Assert.Equal(FriendChecksum, BigEndianBinary.BufferToUint32(fs.File.ReadAllBytes(SavePath), DwcOffset(0) + 8));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(255)]
    public void LoadLicense_UsesTheDwcSlotEvenWhenTheStoredIndexDiffers(int dwcIndex)
    {
        var save = NewSave();
        PutFriend(save, 0, FriendPid, 0x0001, 0x3800, withMii: false);
        PutFriend(save, 1, 2001, 0x0001, 0x3800, withMii: false);
        save[MainOffset(0) + 0x66] = (byte)dwcIndex;
        var (service, _, _) = Create(save);

        Assert.False(service.ActiveCurrentFriends[0].IsPending);
        Assert.False(service.ActiveCurrentFriends[1].IsPending);
    }

    [Fact]
    public void LoadLicense_KeepsFriendsPendingWhenTheirDwcTokenBelongsToSomeoneElse()
    {
        var save = NewSave();
        PutFriend(save, 0, FriendPid, 0x0001, 0x3800, withMii: false);
        PutFriend(save, 1, 2001, 0x0001, 0x3800, withMii: false);
        BigEndianBinary.WriteUInt32BigEndian(save, DwcOffset(0) + 4, 2001);
        var (service, _, _) = Create(save);

        Assert.True(service.ActiveCurrentFriends[0].IsPending);
        Assert.False(service.ActiveCurrentFriends[1].IsPending);
    }

    [Fact]
    public void LoadLicense_SkipsEntriesThatAreNotInUse()
    {
        var save = NewSave();
        PutFriend(save, 0, FriendPid, 0x0000, 0x3800, withMii: true);

        var (service, _, _) = Create(save);

        Assert.Empty(service.ActiveCurrentFriends);
    }

    [Fact]
    public void AddFriend_RejectsAFriendThatIsStillWaitingForItsInfo()
    {
        var save = NewSave();
        PutFriend(save, 0, FriendPid, 0x0003, 0x1000, withMii: false);
        var (service, fs, _) = Create(save);

        var result = service.AddFriend(0, FriendFc, FriendMii);

        Assert.True(result.IsFailure);
        Assert.Equal(save, fs.File.ReadAllBytes(SavePath));
    }

    [Fact]
    public void AddFriend_CountsFriendsWithoutMiiForAFullList()
    {
        var save = NewSave();
        for (var slot = 0; slot < 30; slot++)
            PutFriend(save, slot, 1000 + (uint)slot, 0x0003, 0x1000, withMii: false);
        var (service, fs, _) = Create(save);

        Assert.Equal(30, service.ActiveCurrentFriends.Count);
        Assert.True(service.AddFriend(0, FriendFc, FriendMii).IsFailure);
        Assert.Equal(save, fs.File.ReadAllBytes(SavePath));
    }

    [Fact]
    public void AddFriend_SkipsSlotsWhoseDwcDataIsInUse()
    {
        var save = NewSave();
        PutFriend(save, 0, 1000, 0x0001, 0x3800, withMii: true);
        // DWC data left behind without a friend entry
        BigEndianBinary.WriteUInt32BigEndian(save, DwcOffset(1), 0x3800);
        BigEndianBinary.WriteUInt32BigEndian(save, DwcOffset(1) + 4, 1001);
        PutFriend(save, 3, 1002, 0x0001, 0x3800, withMii: true);
        var (service, fs, _) = Create(save);

        Assert.True(service.AddFriend(0, FriendFc, FriendMii).IsSuccess);

        var data = fs.File.ReadAllBytes(SavePath);
        Assert.Equal(FriendPid, BigEndianBinary.BufferToUint32(data, MainOffset(2) + 4));
        Assert.Equal(save[DwcOffset(1)..(DwcOffset(1) + 12)], data[DwcOffset(1)..(DwcOffset(1) + 12)]);
        Assert.Equal(save[DwcOffset(3)..(DwcOffset(3) + 12)], data[DwcOffset(3)..(DwcOffset(3) + 12)]);
    }

    [Fact]
    public void AddFriend_ReplacesOrphanTokensAndPreservesOtherFriends()
    {
        var save = NewSave();
        PutFriend(save, 0, 1000, 0x0001, 0x3800, withMii: true);
        PutFriend(save, 3, 1003, 0x0003, 0x1000, withMii: false);
        foreach (var slot in new[] { 1, 4 })
        {
            BigEndianBinary.WriteUInt32BigEndian(save, DwcOffset(slot), 0x3800);
            BigEndianBinary.WriteUInt32BigEndian(save, DwcOffset(slot) + 4, FriendPid);
        }
        var (service, fs, _) = Create(save);

        fs.Directory.CreateDirectory(SavePath + ".tmp");
        Assert.True(service.AddFriend(0, FriendFc, FriendMii).IsFailure);
        Assert.Equal(save, fs.File.ReadAllBytes(SavePath));
        fs.Directory.Delete(SavePath + ".tmp");

        Assert.True(service.AddFriend(0, FriendFc, FriendMii).IsSuccess);

        var data = fs.File.ReadAllBytes(SavePath);
        Assert.Equal(FriendPid, BigEndianBinary.BufferToUint32(data, MainOffset(1) + 4));
        Assert.Equal(FriendChecksum, BigEndianBinary.BufferToUint32(data, DwcOffset(1) + 8));
        Assert.All(data[DwcOffset(4)..(DwcOffset(4) + 12)], b => Assert.Equal(0, b));
        foreach (var slot in new[] { 0, 3 })
        {
            Assert.Equal(save[MainOffset(slot)..(MainOffset(slot) + 0x1C0)], data[MainOffset(slot)..(MainOffset(slot) + 0x1C0)]);
            Assert.Equal(save[DwcOffset(slot)..(DwcOffset(slot) + 12)], data[DwcOffset(slot)..(DwcOffset(slot) + 12)]);
        }
    }

    [Fact]
    public void AddFriend_DoesNotClearTokensWhenAMainEntryExistsInAnotherSlot()
    {
        var save = NewSave();
        PutFriend(save, 3, FriendPid, 0x0003, 0x1000, withMii: false, dwcIndex: 1);
        var (service, fs, _) = Create(save);

        Assert.True(service.AddFriend(0, FriendFc, FriendMii).IsFailure);

        Assert.Equal(save, fs.File.ReadAllBytes(SavePath));
    }

    [Fact]
    public void AddFriend_RepairsFriendKeysWrittenWithoutChecksum_AndLeavesOtherEntriesAlone()
    {
        var crc8ZeroPid = Enumerable
            .Range(1, 100_000)
            .Select(pid => (uint)pid)
            .First(pid => FriendCode.ProfileIdToCrc8Checksum(pid) == 0 && FriendCode.ProfileIdToFriendCode(pid) >> 32 != 0);

        var save = NewSave();
        PutReleasedWheelWizardFriend(save, 0, FriendPid);
        PutFriend(save, 1, 2001, 0x0001, 0x3800, withMii: true);
        PutReleasedWheelWizardFriend(save, 2, 2002);
        // Older friend entries without DWC data, the game makes those itself
        BigEndianBinary.WriteUInt32BigEndian(save, DwcOffset(2), 0);
        BigEndianBinary.WriteUInt32BigEndian(save, DwcOffset(2) + 4, 0);
        PutFriend(save, 3, 2003, 0x0001, 0x3800, withMii: true);
        // Development builds wrote the profile ID without the checksum in the friend entry
        BigEndianBinary.WriteUInt32BigEndian(save, MainOffset(3), 0);
        PutReleasedWheelWizardFriend(save, 4, ZeroChecksumPid);
        PutReleasedWheelWizardFriend(save, 5, crc8ZeroPid);
        var (service, fs, _) = Create(save);

        Assert.Equal(save, fs.File.ReadAllBytes(SavePath));
        Assert.True(service.AddFriend(0, FriendCodeOf(2001), FriendMii).IsFailure);
        Assert.Equal(save, fs.File.ReadAllBytes(SavePath));

        var newFriendFc = FriendCodeOf(3000);
        Assert.True(service.AddFriend(0, newFriendFc, FriendMii).IsSuccess);

        var data = fs.File.ReadAllBytes(SavePath);
        Assert.Equal(FriendChecksum, BigEndianBinary.BufferToUint32(data, DwcOffset(0) + 8));
        Assert.Equal(0x0003u, BigEndianBinary.BufferToUint16(data, MainOffset(0) + 0x10));
        for (var slot = 1; slot <= 5; slot++)
        {
            Assert.Equal(save[MainOffset(slot)..(MainOffset(slot) + 0x1C0)], data[MainOffset(slot)..(MainOffset(slot) + 0x1C0)]);
            Assert.Equal(save[DwcOffset(slot)..(DwcOffset(slot) + 12)], data[DwcOffset(slot)..(DwcOffset(slot) + 12)]);
        }
        Assert.Equal(3000u, BigEndianBinary.BufferToUint32(data, MainOffset(6) + 4));
    }

    [Fact]
    public void AddFriend_OfAFriendWrittenWithoutChecksum_RepairsIt()
    {
        var save = NewSave();
        PutReleasedWheelWizardFriend(save, 0, FriendPid);
        var (service, fs, _) = Create(save);

        Assert.True(service.AddFriend(0, FriendFc, FriendMii).IsSuccess);

        var data = fs.File.ReadAllBytes(SavePath);
        Assert.Equal(FriendChecksum, BigEndianBinary.BufferToUint32(data, DwcOffset(0) + 8));
        Assert.Equal(0u, BigEndianBinary.BufferToUint32(data, MainOffset(1) + 4));
        Assert.Single(service.ActiveCurrentFriends);
    }

    [Fact]
    public void AddFriend_KeepsChangesTheGameSavedAfterLoading()
    {
        var (service, fs, _) = Create(NewSave());
        var updated = fs.File.ReadAllBytes(SavePath);
        PutFriend(updated, 0, 2001, 0x0003, 0x1000, withMii: false);
        Encoding.BigEndianUnicode.GetBytes("Renamed").CopyTo(updated, RkpdOffset + 0x14);
        fs.File.WriteAllBytes(SavePath, updated);

        Assert.True(service.AddFriend(0, FriendFc, FriendMii).IsSuccess);

        var data = fs.File.ReadAllBytes(SavePath);
        Assert.Equal(updated[MainOffset(0)..(MainOffset(0) + 0x1C0)], data[MainOffset(0)..(MainOffset(0) + 0x1C0)]);
        Assert.Equal(updated[(RkpdOffset + 0x14)..(RkpdOffset + 0x28)], data[(RkpdOffset + 0x14)..(RkpdOffset + 0x28)]);
        Assert.Equal(FriendPid, BigEndianBinary.BufferToUint32(data, MainOffset(1) + 4));
        Assert.Equal(2, service.ActiveCurrentFriends.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddFriend_DoesNothingWhenTheSaveOnDiskIsInvalid(bool truncated)
    {
        var save = NewSave();
        PutFriend(save, 0, 2001, 0x0001, 0x3800, withMii: true);
        var (service, fs, _) = Create(save);
        var invalid = truncated ? save[..0x1000] : (byte[])save.Clone();
        if (!truncated)
            Encoding.ASCII.GetBytes("XXXX").CopyTo(invalid, 0);
        fs.File.WriteAllBytes(SavePath, invalid);

        Assert.True(service.AddFriend(0, FriendFc, FriendMii).IsFailure);
        Assert.True(service.RemoveFriend(0, FriendCodeOf(2001)).IsFailure);

        Assert.Equal(invalid, fs.File.ReadAllBytes(SavePath));
        Assert.Single(service.ActiveCurrentFriends);
    }

    [Theory]
    [InlineData("/opt/rr/Dolphin", "/opt/rr/Dolphin", true)]
    [InlineData("/opt/rr space/Dolphin", "/opt/rr space/Dolphin", true)]
    [InlineData("/opt/rr's/Dolphin", "/opt/rr's/Dolphin", true)]
    [InlineData("/opt/rr/Dolphin", "/usr/bin/dolphin", false)]
    public void FriendChanges_OnLinuxDecodePickerPaths(string selectedPath, string processPath, bool blocked)
    {
        var save = NewSave();
        PutFriend(save, 0, 2001, 0x0001, 0x3800, withMii: true);
        var (service, fs, processes) = Create(save, linux: true, executable: ShellQuoting.QuoteUnixArgument(selectedPath));
        processes.GetProcessIds("Dolphin").Returns([1234]);
        processes.GetExecutablePath(1234).Returns(processPath);

        Assert.Equal(blocked, service.AddFriend(0, FriendFc, FriendMii).IsFailure);
        Assert.Equal(blocked, service.RemoveFriend(0, FriendCodeOf(2001)).IsFailure);
        if (blocked)
            Assert.Equal(save, fs.File.ReadAllBytes(SavePath));
    }

    [Theory]
    [InlineData("dolphin", "/usr/bin/dolphin", false)]
    [InlineData("Dolphin", "/opt/rr/Dolphin", true)]
    [InlineData("dolphin-emu", "/usr/bin/dolphin-emu", true)]
    [InlineData("Dolphin", "", true)]
    public void FriendChanges_OnLinuxDistinguishTheFileManagerFromTheEmulator(string processName, string processPath, bool blocked)
    {
        var save = NewSave();
        PutFriend(save, 0, 2001, 0x0001, 0x3800, withMii: true);
        var (service, fs, processes) = Create(save, linux: true, executable: "/opt/rr/Dolphin");
        processes
            .GetProcessIds(Arg.Any<string>())
            .Returns(call => call.Arg<string>().Equals(processName, StringComparison.OrdinalIgnoreCase) ? new[] { 1234 } : []);
        processes.GetExecutablePath(1234).Returns(processPath);

        Assert.Equal(blocked, service.AddFriend(0, FriendFc, FriendMii).IsFailure);
        Assert.Equal(blocked, service.RemoveFriend(0, FriendCodeOf(2001)).IsFailure);
        if (blocked)
            Assert.Equal(save, fs.File.ReadAllBytes(SavePath));
    }

    [Fact]
    public void FriendChanges_OnLinuxRecognizeASymlinkToTheConfiguredEmulator()
    {
        var save = NewSave();
        var (service, fs, processes) = Create(
            save,
            linux: true,
            executable: "/opt/rr/Dolphin",
            unixProcesses: CanonicalPathResolver("/opt/native/rr-dolphin")
        );
        fs.Directory.CreateDirectory("/opt/rr");
        fs.Directory.CreateDirectory("/opt/native");
        fs.File.WriteAllText("/opt/native/rr-dolphin", "");
        fs.File.CreateSymbolicLink("/opt/rr/Dolphin", "/opt/native/rr-dolphin");
        processes.GetProcessIds("Dolphin").Returns([1234]);
        processes.GetExecutablePath(1234).Returns("/opt/native/rr-dolphin");

        Assert.True(service.AddFriend(0, FriendFc, FriendMii).IsFailure);
        Assert.Equal(save, fs.File.ReadAllBytes(SavePath));
    }

    [Fact]
    public void FriendChanges_OnLinuxRecognizeASymlinkedParentDirectory()
    {
        var save = NewSave();
        var resolver = CanonicalPathResolver("/opt/native/Dolphin");
        var (service, fs, processes) = Create(save, linux: true, executable: "/opt/current/Dolphin", unixProcesses: resolver);
        fs.Directory.CreateDirectory("/opt/native");
        fs.File.WriteAllText("/opt/native/Dolphin", "");
        fs.Directory.CreateSymbolicLink("/opt/current", "/opt/native");
        processes.GetProcessIds("Dolphin").Returns([1234]);
        processes.GetExecutablePath(1234).Returns("/opt/native/Dolphin");

        Assert.True(service.AddFriend(0, FriendFc, FriendMii).IsFailure);
        Assert.Equal(save, fs.File.ReadAllBytes(SavePath));
        resolver
            .Received(1)
            .Run(
                "/usr/bin/env",
                Arg.Is<IEnumerable<string>>(args => args.SequenceEqual(new[] { "realpath", "-e", "-z", "--", "/opt/current/Dolphin" })),
                out Arg.Any<string>(),
                out Arg.Any<string>()
            );
    }

    [Theory]
    [InlineData("/opt/rr/Dolphin", 1)]
    [InlineData("", 0)]
    public void FriendChanges_AreRefusedWhenTheConfiguredPathCannotBeResolved(string resolvedPath, int exitCode)
    {
        var save = NewSave();
        PutFriend(save, 0, 2001, 0x0001, 0x3800, withMii: true);
        var (service, fs, processes) = Create(
            save,
            linux: true,
            executable: "/opt/rr/Dolphin",
            unixProcesses: CanonicalPathResolver(resolvedPath, exitCode)
        );
        processes.GetProcessIds("Dolphin").Returns([1234]);
        processes.GetExecutablePath(1234).Returns("/opt/native/Dolphin");

        Assert.True(service.AddFriend(0, FriendFc, FriendMii).IsFailure);
        Assert.True(service.RemoveFriend(0, FriendCodeOf(2001)).IsFailure);
        Assert.Equal(save, fs.File.ReadAllBytes(SavePath));
    }

    [Fact]
    public void FriendChanges_AreRefusedWhenTheProcessIdentityCannotBeRead()
    {
        var save = NewSave();
        PutFriend(save, 0, 2001, 0x0001, 0x3800, withMii: true);
        var (service, fs, processes) = Create(save, linux: true, executable: "/opt/rr/Dolphin");
        processes.GetProcessIds("Dolphin").Returns([1234]);
        processes.GetExecutablePath(1234).Returns(_ => throw new IOException());

        Assert.True(service.AddFriend(0, FriendFc, FriendMii).IsFailure);
        Assert.True(service.RemoveFriend(0, FriendCodeOf(2001)).IsFailure);
        Assert.Equal(save, fs.File.ReadAllBytes(SavePath));
    }

    [Fact]
    public void FriendChanges_AreRefusedWhileDolphinIsRunning()
    {
        var save = NewSave();
        PutFriend(save, 0, 2001, 0x0001, 0x3800, withMii: true);
        var (service, fs, processes) = Create(save);
        processes.GetProcessIds("Dolphin").Returns([1234]);

        Assert.True(service.AddFriend(0, FriendFc, FriendMii).IsFailure);
        Assert.True(service.RemoveFriend(0, FriendCodeOf(2001)).IsFailure);

        Assert.Equal(save, fs.File.ReadAllBytes(SavePath));
        Assert.Single(service.ActiveCurrentFriends);
    }

    [Fact]
    public void FriendChanges_KeepLoadedDataWhenTheAtomicWriteFails()
    {
        var save = NewSave();
        PutReleasedWheelWizardFriend(save, 0, FriendPid);
        var (service, fs, _) = Create(save);
        var loadedFriend = Assert.Single(service.ActiveCurrentFriends);
        fs.Directory.CreateDirectory(SavePath + ".tmp");

        Assert.True(service.AddFriend(0, FriendCodeOf(3000), FriendMii).IsFailure);
        Assert.True(service.RemoveFriend(0, FriendFc).IsFailure);

        Assert.Equal(save, fs.File.ReadAllBytes(SavePath));
        Assert.Same(loadedFriend, Assert.Single(service.ActiveCurrentFriends));
        Assert.True(loadedFriend.IsPending);
    }

    [Fact]
    public void RemoveFriend_ClearsTheEntryAndItsDwcData_AndKeepsTheOtherSlots()
    {
        var save = NewSave();
        PutFriend(save, 0, 2001, 0x0001, 0x3800, withMii: true);
        PutFriend(save, 2, 2002, 0x0001, 0x3800, withMii: true);
        // Friend without Mii whose DWC data is in slot 1
        PutFriend(save, 3, FriendPid, 0x0003, 0x1000, withMii: false, dwcIndex: 1);
        var (service, fs, _) = Create(save);
        Assert.Equal(3, service.ActiveCurrentFriends.Count);

        Assert.True(service.RemoveFriend(0, FriendFc).IsSuccess);

        var data = fs.File.ReadAllBytes(SavePath);
        Assert.All(data[MainOffset(3)..(MainOffset(3) + 0x1C0)], b => Assert.Equal(0, b));
        Assert.All(data[DwcOffset(1)..(DwcOffset(1) + 12)], b => Assert.Equal(0, b));
        foreach (var slot in new[] { 0, 2 })
        {
            Assert.Equal(save[MainOffset(slot)..(MainOffset(slot) + 0x1C0)], data[MainOffset(slot)..(MainOffset(slot) + 0x1C0)]);
            Assert.Equal(save[DwcOffset(slot)..(DwcOffset(slot) + 12)], data[DwcOffset(slot)..(DwcOffset(slot) + 12)]);
        }
        Assert.Equal(new[] { FriendCodeOf(2001), FriendCodeOf(2002) }, service.ActiveCurrentFriends.Select(friend => friend.FriendCode));
    }

    [Theory]
    [InlineData(30)]
    [InlineData(119)]
    public void ExpandedRoster_AddsAndRemovesBeyondTheLegacySlots(int slot)
    {
        var save = NewSave();
        PutFriend(save, 0, FriendPid, 1, 0x3800, withMii: true);
        var (service, fs, _) = Create(save);
        var original = NewRoster(slot);
        WriteRoster(fs, original);

        Assert.True(service.AddFriend(0, FriendFc, FriendMii, 29367).IsSuccess);
        var roster = fs.File.ReadAllBytes(RosterPath);
        var main = slot * 0x70;
        var token = 120 * 0x70 + slot * 12;
        Assert.Equal(FriendPid, BigEndianBinary.BufferToUint32(roster, main + 4));
        Assert.Equal(3u, BigEndianBinary.BufferToUint16(roster, main + 0x10));
        Assert.Equal(slot, roster[main + 0x66]);
        Assert.Equal(0x1000u, BigEndianBinary.BufferToUint32(roster, token));
        Assert.Equal(FriendPid, BigEndianBinary.BufferToUint32(roster, token + 4));
        Assert.Equal(FriendChecksum, BigEndianBinary.BufferToUint32(roster, token + 8));
        Assert.True(service.LoadLicense().IsSuccess);
        var friends = service.ActiveCurrentFriends;
        Assert.Equal(slot + 1, friends.Count);
        Assert.False(friends[0].IsPending);
        Assert.Equal(FriendFc, friends[slot].FriendCode);
        Assert.True(friends[slot].IsPending);
        Assert.NotNull(friends[slot].Mii);
        Assert.Equal(29300u, friends[slot].Vr);
        Assert.True(service.AddFriend(0, FriendFc, FriendMii).IsFailure);
        if (slot == 119)
            Assert.True(service.AddFriend(0, FriendCodeOf(4000), FriendMii).IsFailure);

        Assert.True(service.RemoveFriend(0, FriendFc).IsSuccess);
        Assert.True(service.LoadLicense().IsSuccess);
        Assert.Equal(slot, service.ActiveCurrentFriends.Count);
        Assert.Equal(original, fs.File.ReadAllBytes(RosterPath));
        Assert.Equal(save, fs.File.ReadAllBytes(SavePath));
    }

    [Fact]
    public void ExpandedRoster_SyncsSharedSlotsOnlyForTheSelectedLicense()
    {
        var save = NewSave();
        var lastLicense = 3 * 0x8CC0;
        Array.Copy(save, RkpdOffset, save, RkpdOffset + lastLicense, 0x8CC0);
        BigEndianBinary.WriteUInt32BigEndian(save, RkpdOffset + lastLicense + 0x5C, 6789);
        var (service, fs, _) = Create(save);
        var original = NewRoster(120);
        WriteRoster(fs, original);
        Assert.True(service.LoadLicense().IsSuccess);
        Assert.Equal(120, service.GetUserData(0).Friends.Count);
        Assert.Empty(service.GetUserData(3).Friends);

        Assert.True(service.AddFriend(3, FriendFc, FriendMii).IsSuccess);
        var roster = fs.File.ReadAllBytes(RosterPath);
        var updated = fs.File.ReadAllBytes(SavePath);
        Assert.Equal(FriendFc, Assert.Single(service.GetUserData(3).Friends).FriendCode);
        Assert.Equal(roster.AsSpan(3 * RosterSize, 0x70).ToArray(), updated.AsSpan(lastLicense + MainOffset(0), 0x70).ToArray());
        Assert.Equal(roster.AsSpan(3 * RosterSize + 120 * 0x70, 12).ToArray(), updated.AsSpan(lastLicense + DwcOffset(0), 12).ToArray());
        Assert.Equal(Crc.ComputeCrc32(updated, 0, 0x27FFC), BigEndianBinary.BufferToUint32(updated, 0x27FFC));
        Assert.True(service.RemoveFriend(3, FriendFc).IsSuccess);
        Assert.Equal(original, fs.File.ReadAllBytes(RosterPath));
        GameLicenseSingletonService.FixRksysCrc(save);
        Assert.Equal(save, fs.File.ReadAllBytes(SavePath));
    }

    [Fact]
    public void ExpandedRoster_ClearingAnOrphanTokenPreservesAnUnrelatedLegacyFriend()
    {
        var save = NewSave();
        PutFriend(save, 5, 4000, 1, 0x3800, withMii: true);
        save[MainOffset(5) + 0x70] = 42;
        var (service, fs, _) = Create(save);
        var roster = NewRoster(0);
        var token = 120 * 0x70 + 5 * 12;
        BigEndianBinary.WriteUInt32BigEndian(roster, token, 0x3800);
        BigEndianBinary.WriteUInt32BigEndian(roster, token + 4, FriendPid);
        WriteRoster(fs, roster);

        Assert.True(service.AddFriend(0, FriendFc, FriendMii).IsSuccess);
        Assert.Equal(new byte[12], fs.File.ReadAllBytes(RosterPath).AsSpan(token, 12).ToArray());
        var updated = fs.File.ReadAllBytes(SavePath);
        Assert.Equal(save[MainOffset(5)..MainOffset(6)], updated[MainOffset(5)..MainOffset(6)]);
        Assert.Equal(save[DwcOffset(5)..DwcOffset(6)], updated[DwcOffset(5)..DwcOffset(6)]);
    }

    [Theory]
    [InlineData(false, 0x3800)]
    [InlineData(true, 0x3800)]
    [InlineData(false, 0x1000)]
    [InlineData(true, 0x1000)]
    [InlineData(false, 0x0800)]
    [InlineData(true, 0x0800)]
    public void ExpandedRoster_PreservesSharedSlotWhenAnotherFriendUsesItsToken(bool remove, uint tokenType)
    {
        var save = NewSave();
        var roster = NewRoster(0);
        if (remove)
        {
            PutFriend(save, 0, FriendPid, 1, 0x3800, withMii: true);
            Array.Copy(save, MainOffset(0), roster, 0, 0x70);
            Array.Copy(save, DwcOffset(0), roster, 120 * 0x70, 12);
        }
        PutFriend(save, 5, 4000, 1, tokenType, withMii: true, dwcIndex: 0);
        var (service, fs, _) = Create(save);
        WriteRoster(fs, roster);
        Assert.True(service.LoadLicense().IsSuccess);

        var result = remove ? service.RemoveFriend(0, FriendFc) : service.AddFriend(0, FriendFc, FriendMii);

        Assert.True(result.IsSuccess);
        Assert.Equal(save, fs.File.ReadAllBytes(SavePath));
        Assert.True(service.LoadLicense().IsSuccess);
        if (remove)
            Assert.Empty(service.ActiveCurrentFriends);
        else
            Assert.Equal(FriendFc, Assert.Single(service.ActiveCurrentFriends).FriendCode);
    }

    [Fact]
    public void ExpandedRoster_RemovalDoesNotCopyAnotherFriendsTokenIntoTheSave()
    {
        var save = NewSave();
        PutFriend(save, 0, FriendPid, 1, 0x3800, withMii: true);
        var roster = NewRoster(1);
        Array.Copy(save, MainOffset(0), roster, 0, 0x70);
        var (service, fs, _) = Create(save);
        WriteRoster(fs, roster);

        Assert.True(service.RemoveFriend(0, FriendFc).IsSuccess);

        Assert.Equal(new byte[12], fs.File.ReadAllBytes(SavePath)[DwcOffset(0)..DwcOffset(1)]);
        Assert.Equal(1000u, BigEndianBinary.BufferToUint32(fs.File.ReadAllBytes(RosterPath), 120 * 0x70 + 4));
    }

    [Fact]
    public void ExpandedRoster_SyncsMatchingTokensAcrossRegistrationStates()
    {
        var save = NewSave();
        BigEndianBinary.WriteUInt32BigEndian(save, DwcOffset(0), 0x3800);
        BigEndianBinary.WriteUInt32BigEndian(save, DwcOffset(0) + 4, FriendPid);
        var (service, fs, _) = Create(save);
        WriteRoster(fs, NewRoster(0));

        Assert.True(service.AddFriend(0, FriendFc, FriendMii).IsSuccess);
        var updated = fs.File.ReadAllBytes(SavePath);
        Assert.Equal(FriendPid, BigEndianBinary.BufferToUint32(updated, MainOffset(0) + 4));
        Assert.Equal(0x1000u, BigEndianBinary.BufferToUint32(updated, DwcOffset(0)));

        BigEndianBinary.WriteUInt32BigEndian(updated, DwcOffset(0), 0x3800);
        fs.File.WriteAllBytes(SavePath, updated);
        Assert.True(service.RemoveFriend(0, FriendFc).IsSuccess);
        var removed = fs.File.ReadAllBytes(SavePath);
        Assert.Equal(0u, BigEndianBinary.BufferToUint32(removed, MainOffset(0) + 4));
        Assert.Equal(new byte[12], removed[DwcOffset(0)..DwcOffset(1)]);
    }

    [Fact]
    public void ExpandedRoster_LeavesADifferentLegacyFriendInTheSameSlotAlone()
    {
        var save = NewSave();
        PutFriend(save, 0, 4000, 1, 0x3800, withMii: true);
        var (service, fs, _) = Create(save);
        WriteRoster(fs, NewRoster(0));

        Assert.True(service.AddFriend(0, FriendFc, FriendMii).IsSuccess);
        Assert.Equal(FriendFc, Assert.Single(service.ActiveCurrentFriends).FriendCode);
        Assert.Equal(save, fs.File.ReadAllBytes(SavePath));
        Assert.True(service.RemoveFriend(0, FriendFc).IsSuccess);
        Assert.Empty(service.ActiveCurrentFriends);
        Assert.Equal(save, fs.File.ReadAllBytes(SavePath));
    }

    [Fact]
    public void ExpandedRoster_RepairsAnExistingFriendInTheLastSlotWhenFull()
    {
        var save = NewSave();
        var (service, fs, _) = Create(save);
        var roster = NewRoster(120);
        var main = 119 * 0x70;
        var token = RosterSize - 12;
        BigEndianBinary.WriteUInt32BigEndian(roster, main, FriendChecksum);
        BigEndianBinary.WriteUInt32BigEndian(roster, main + 4, FriendPid);
        BigEndianBinary.WriteUInt32BigEndian(roster, token, 0x1000);
        BigEndianBinary.WriteUInt32BigEndian(roster, token + 4, FriendPid);
        WriteRoster(fs, roster);

        Assert.True(service.AddFriend(0, FriendFc, FriendMii).IsSuccess);
        var updated = fs.File.ReadAllBytes(RosterPath);
        Assert.Equal(FriendChecksum, BigEndianBinary.BufferToUint32(updated, token + 8));
        Assert.Equal(3u, BigEndianBinary.BufferToUint16(updated, main + 0x10));
        Assert.Equal(120, service.ActiveCurrentFriends.Count);
        Assert.Equal(save, fs.File.ReadAllBytes(SavePath));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void ExpandedRoster_RefusesToEditAnInvalidFile(int difference)
    {
        var save = NewSave();
        PutFriend(save, 0, FriendPid, 1, 0x3800, withMii: false);
        var (service, fs, _) = Create(save);
        var broken = new byte[4 * RosterSize + difference];
        WriteRoster(fs, broken);

        Assert.True(service.LoadLicense().IsSuccess);
        Assert.Equal(FriendFc, Assert.Single(service.ActiveCurrentFriends).FriendCode);
        Assert.True(service.RemoveFriend(0, FriendFc).IsFailure);
        Assert.True(service.AddFriend(0, FriendCodeOf(4000), FriendMii).IsFailure);
        Assert.Equal(save, fs.File.ReadAllBytes(SavePath));
        Assert.Equal(broken, fs.File.ReadAllBytes(RosterPath));
    }

    [Theory]
    [InlineData(SavePath)]
    [InlineData(RosterPath)]
    public void ExpandedRoster_FailedWriteKeepsBothFilesAndLoadedFriends(string blockedPath)
    {
        var save = NewSave();
        var (service, fs, _) = Create(save);
        var roster = NewRoster(1);
        WriteRoster(fs, roster);
        Assert.True(service.LoadLicense().IsSuccess);
        var friend = Assert.Single(service.ActiveCurrentFriends);
        fs.Directory.CreateDirectory(blockedPath + ".tmp");

        Assert.True(service.AddFriend(0, FriendFc, FriendMii).IsFailure);
        Assert.Same(friend, Assert.Single(service.ActiveCurrentFriends));
        Assert.Equal(save, fs.File.ReadAllBytes(SavePath));
        Assert.Equal(roster, fs.File.ReadAllBytes(RosterPath));
    }

    private static void WriteRoster(MockFileSystem fs, byte[] roster)
    {
        fs.Directory.CreateDirectory("/nand/shared2/Pulsar/RRFriend");
        fs.File.WriteAllBytes(RosterPath, roster);
    }

    private static byte[] NewRoster(int count)
    {
        var roster = new byte[4 * RosterSize];
        for (var i = 0; i < count; i++)
        {
            var pid = 1000u + (uint)i;
            var key = FriendCode.ProfileIdToFriendCode(pid);
            BigEndianBinary.WriteUInt32BigEndian(roster, i * 0x70, (uint)(key >> 32));
            BigEndianBinary.WriteUInt32BigEndian(roster, i * 0x70 + 4, pid);
            BigEndianBinary.WriteUInt16BigEndian(roster, i * 0x70 + 0x10, 1);
            roster[i * 0x70 + 0x66] = (byte)i;
            BigEndianBinary.WriteUInt32BigEndian(roster, 120 * 0x70 + i * 12, 0x3800);
            BigEndianBinary.WriteUInt32BigEndian(roster, 120 * 0x70 + i * 12 + 4, pid);
        }
        return roster;
    }

    private static int MainOffset(int slot) => RkpdOffset + 0x56D0 + slot * 0x1C0;

    private static int DwcOffset(int slot) => RkpdOffset + 0x8B50 + slot * 0x0C;

    private static string FriendCodeOf(uint profileId)
    {
        var digits = FriendCode.ProfileIdToFriendCode(profileId).ToString("D12");
        return $"{digits[..4]}-{digits[4..8]}-{digits[8..]}";
    }

    private static void PutFriend(byte[] data, int slot, uint profileId, ushort flags, uint dwcType, bool withMii, int? dwcIndex = null)
    {
        var main = MainOffset(slot);
        var friendKey = FriendCode.ProfileIdToFriendCode(profileId);
        BigEndianBinary.WriteUInt32BigEndian(data, main, (uint)(friendKey >> 32));
        BigEndianBinary.WriteUInt32BigEndian(data, main + 4, profileId);
        BigEndianBinary.WriteUInt16BigEndian(data, main + 0x10, flags);
        BigEndianBinary.WriteUInt16BigEndian(data, main + 0x16, 5000);
        BigEndianBinary.WriteUInt16BigEndian(data, main + 0x18, 5000);
        if (withMii)
            MiiSerializer.Serialize(FriendMii).Value.CopyTo(data, main + 0x1A);
        data[main + 0x66] = (byte)(dwcIndex ?? slot);

        var dwc = DwcOffset(dwcIndex ?? slot);
        BigEndianBinary.WriteUInt32BigEndian(data, dwc, dwcType);
        BigEndianBinary.WriteUInt32BigEndian(data, dwc + 4, profileId);
        BigEndianBinary.WriteUInt32BigEndian(data, dwc + 8, dwcType == 0x1000 ? (uint)(friendKey >> 32) : 0);
    }

    // The entry WheelWizard 2.4.0 and later wrote: no checksum in the DWC friend key.
    private static void PutReleasedWheelWizardFriend(byte[] data, int slot, uint profileId)
    {
        PutFriend(data, slot, profileId, 0x0001, 0x1000, withMii: true);
        var main = MainOffset(slot);
        data[main + 0x68] = 0xFF;
        data[main + 0x69] = 0xFF;
        for (var i = 0; i < 10; i++)
            BigEndianBinary.WriteUInt32BigEndian(data, main + 0x70 + i * 8, 0xFFFFFFFF);
        BigEndianBinary.WriteUInt32BigEndian(data, DwcOffset(slot) + 8, 0);
    }

    private static byte[] NewSave()
    {
        var data = new byte[0x2BC000];
        Encoding.ASCII.GetBytes("RKSD0006").CopyTo(data, 0);
        Encoding.ASCII.GetBytes("RKPD").CopyTo(data, RkpdOffset);
        BigEndianBinary.WriteUInt32BigEndian(data, RkpdOffset + 0x5C, LicenseProfileId);
        return data;
    }

    private static IUnixProcessService CanonicalPathResolver(string path, int exitCode = 0)
    {
        var resolver = Substitute.For<IUnixProcessService>();
        resolver
            .Run(
                "/usr/bin/env",
                Arg.Is<IEnumerable<string>>(args => args.Take(4).SequenceEqual(new[] { "realpath", "-e", "-z", "--" })),
                out Arg.Any<string>(),
                out Arg.Any<string>()
            )
            .Returns(call =>
            {
                call[2] = path + "\0";
                call[3] = "";
                return Ok(exitCode);
            });
        return resolver;
    }

    private static (GameLicenseSingletonService, MockFileSystem, IProcessLauncher) Create(
        byte[] save,
        bool linux = false,
        string executable = "",
        IUnixProcessService? unixProcesses = null
    )
    {
        var fs = new MockFileSystem();
        fs.Directory.CreateDirectory("/saves/RMCP");
        fs.File.WriteAllBytes(SavePath, save);
        var paths = Substitute.For<ICustomDistributionPaths>();
        paths.SaveFolderPath.Returns("/saves");
        var settings = Substitute.For<ISettingsManager>();
        settings.PathsSetupCorrectly().Returns(true);
        settings.Get(settings.RR_REGION).Returns(MarioKartWiiEnums.Regions.Europe);
        var saveRegions = Substitute.For<ISaveRegionService>();
        saveRegions.ResolveActiveRegion(Arg.Any<string>()).Returns(MarioKartWiiEnums.Regions.Europe);
        var miis = Substitute.For<IMiiDbService>();
        miis.GetByAvatarId(Arg.Any<uint>()).Returns(Fail("Missing Mii"));
        var environment = Substitute.For<IRuntimeEnvironment>();
        environment.IsLinux.Returns(linux);
        var dolphinPaths = Substitute.For<IDolphinPaths>();
        dolphinPaths.ExecutablePath.Returns(executable);
        var gameNand = Substitute.For<IGameNandLocator>();
        gameNand.Current.Returns(new GameNand("/nand", GameNandKind.Dolphin));
        var processes = Substitute.For<IProcessLauncher>();
        processes.GetProcessIds(Arg.Any<string>()).Returns([]);
        if (unixProcesses == null)
        {
            unixProcesses = Substitute.For<IUnixProcessService>();
            unixProcesses
                .Run("/usr/bin/env", Arg.Any<IEnumerable<string>>(), out Arg.Any<string>(), out Arg.Any<string>())
                .Returns(call =>
                {
                    call[2] = call.Arg<IEnumerable<string>>().Last() + "\0";
                    call[3] = "";
                    return Ok(0);
                });
        }
        var service = new GameLicenseSingletonService(
            miis,
            fs,
            Substitute.For<IRrBadgeSingletonService>(),
            Substitute.For<IRrRatingReader>(),
            settings,
            saveRegions,
            dolphinPaths,
            gameNand,
            paths,
            Substitute.For<IRoomPresence>(),
            processes,
            environment,
            unixProcesses,
            Substitute.For<IPollingScheduler>(),
            System.TimeProvider.System,
            NullLogger<GameLicenseSingletonService>.Instance
        );
        Assert.True(service.LoadLicense().IsSuccess);
        return (service, fs, processes);
    }
}
