using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace WheelWizard.WiiManagement;

/// <summary>The console MAC address, in the colon-separated form Dolphin writes for <c>WirelessMac</c>.</summary>
public static class MacAddress
{
    public static bool TryParse(string? value, [NotNullWhen(true)] out byte[]? bytes)
    {
        bytes = null;
        var parts = value?.Trim().Split(':');
        if (parts is not { Length: 6 })
            return false;

        var parsed = new byte[6];
        for (var i = 0; i < 6; i++)
        {
            if (
                parts[i].Length is not (1 or 2)
                || !byte.TryParse(parts[i], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out parsed[i])
            )
                return false;
        }

        bytes = parsed;
        return true;
    }

    public static bool IsValid(string? value) => TryParse(value, out _);

    /// <summary>The four bytes a Mii stores to identify the console that made it.</summary>
    public static byte[] ToMiiSystemId(byte[] mac) => [(byte)((mac[0] + mac[1] + mac[2]) & 0xFF), mac[3], mac[4], mac[5]];
}
