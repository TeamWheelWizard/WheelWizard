using System.IO.Abstractions;
using System.Numerics;
using System.Text;

namespace WheelWizard.Recomp;

internal static class NandSettings
{
    public static string FilePath(IFileSystem fs, string root) =>
        fs.Path.Combine(root, "title", "00000001", "00000002", "data", "setting.txt");

    public static byte[]? Read(IFileSystem fs, string path)
    {
        using var stream = fs.File.OpenRead(path);
        if (stream.Length != 256)
            return null;
        var bytes = new byte[256];
        stream.ReadExactly(bytes);
        return bytes;
    }

    // match wiicompiled's setting.txt format without ever logging identity fields.
    private static Dictionary<string, string> Decode(byte[] bytes)
    {
        var key = 0x73B5DBFAu;
        Span<byte> text = stackalloc byte[256];
        var length = 0;
        foreach (var b in bytes)
        {
            var value = (byte)(b ^ key);
            if (value == 0)
                break;
            if (value != '\r')
                text[length++] = value;
            key = BitOperations.RotateLeft(key, 1);
        }

        var fields = new Dictionary<string, string>();
        foreach (var line in Encoding.Latin1.GetString(text[..length]).Split('\n'))
        {
            var index = line.IndexOf('=');
            if (index > 0)
                fields.TryAdd(line[..index], line[(index + 1)..]);
        }
        return fields;
    }

    public static bool? CanRegenerate(byte[] bytes)
    {
        if (!bytes.AsSpan().ContainsAnyExcept((byte)0))
            return true;
        return Decode(bytes).GetValueOrDefault("SERNO") is { Length: > 9 } ? false : null;
    }

    public static bool IsValidBackup(byte[] bytes)
    {
        var fields = Decode(bytes);
        return fields.GetValueOrDefault("SERNO") is { Length: > 0 and <= 9 } serial
            && serial.All(char.IsAsciiDigit)
            && serial.Any(c => c != '0')
            && fields.GetValueOrDefault("CODE") is { Length: > 0 and <= 5 }
            && fields.GetValueOrDefault("AREA") is { Length: > 0 and <= 3 }
            && fields.GetValueOrDefault("GAME") is { Length: > 0 and <= 2 };
    }
}
