using System.Numerics;
using WheelWizard.MiiRendering.Services;

namespace WheelWizard.MiiRendering;

/// <summary>
/// The Santa hat (santa_hat.rmdl) every Mii wears in December. The Mii's name decides which way the tip hangs and how
/// crooked the hat sits, so a Mii always wears it the same way. The model's brim is around the origin, its tip hangs to +x.
/// </summary>
public static class SantaHat
{
    // Where the brim sits on a head, and how much of the hair above it is flattened to stay inside (head model units).
    private static readonly Vector3 BrimCenter = new(0f, 46f, 0f);
    private const float TuckRadius = 29f;
    private const float TuckFrom = -3f;
    private const float TuckTo = 3f;

    /// <summary>How a Mii with this name wears its hat (never 0, which means no hat). The same on every run.</summary>
    public static byte StyleFor(string name)
    {
        var hash = 2166136261u;
        foreach (var letter in name)
            hash = (hash ^ letter) * 16777619u;
        hash ^= hash >> 15;
        return (byte)(1 + hash % 255);
    }

    /// <summary>The head with the hat on (new meshes; the given ones stay as they are).</summary>
    public static List<HeadMeshData> PutOn(IReadOnlyList<HeadMeshData> head, IEnumerable<HeadMeshData> hat, byte style)
    {
        const float degrees = MathF.PI / 180f;
        // The tip hangs to the left or right, somewhat to the front or back, but never over the face.
        var flop = (style % 2 == 0 ? 1f : -1f) * (60f + style / 2 % 8 * 8f);
        var roll = (style / 16 / 15f * 2f - 1f) * 12f;
        var worn =
            Matrix4x4.CreateRotationX(-12f * degrees) * Matrix4x4.CreateRotationZ(roll * degrees) * Matrix4x4.CreateTranslation(BrimCenter);
        var turned = Matrix4x4.CreateRotationY((90f - flop) * degrees) * worn;

        return
        [
            .. head.Select(mesh => Tuck(mesh, worn)),
            .. hat.Select(mesh =>
                mesh with
                {
                    Positions = [.. mesh.Positions.Select(p => Vector3.Transform(p, turned))],
                    Normals = [.. mesh.Normals.Select(n => Vector3.TransformNormal(n, turned))],
                }
            ),
        ];
    }

    /// <summary>The mesh with everything above the brim pulled inside the hat.</summary>
    private static HeadMeshData Tuck(HeadMeshData mesh, Matrix4x4 worn)
    {
        if (mesh.Shape is HeadShape.Mask or HeadShape.Glass or HeadShape.Nose or HeadShape.NoseLine)
            return mesh;

        Matrix4x4.Invert(worn, out var toHat);
        return mesh with
        {
            Positions =
            [
                .. mesh.Positions.Select(position =>
                {
                    var point = Vector3.Transform(position, toHat);
                    if (point.Y <= TuckFrom)
                        return position;
                    var inward = MathF.Min(1f, TuckRadius / MathF.Max(new Vector2(point.X, point.Z).Length(), 1e-3f));
                    return Vector3.Transform(new Vector3(point.X * inward, MathF.Min(point.Y, TuckTo), point.Z * inward), worn);
                }),
            ],
        };
    }
}
