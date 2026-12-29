using System.Numerics;

namespace Pixapillars.Scenes;

/// <summary>
/// Where things are, as matrices for other programs. A point goes on the
/// left, so what comes first in a product happens first. The stage places
/// things in the same way with the engine's own types.
/// </summary>
public static class Places
{
    private const float PerDegree = MathF.PI / 180;

    /// <summary>The turn of a placement: about Z first, then X, then Y.</summary>
    public static Matrix4x4 TurnOf(Triple degrees) =>
        Matrix4x4.CreateFromYawPitchRoll(degrees.Y * PerDegree, degrees.X * PerDegree, degrees.Z * PerDegree);

    /// <summary>The angles of a turn, in degrees.</summary>
    public static Triple AnglesOf(Matrix4x4 turn)
    {
        const float Upright = 0.99999f;
        var sine = Math.Clamp(-turn.M32, -1, 1);
        var (x, y, z) = MathF.Abs(sine) < Upright
            ? (MathF.Asin(sine), MathF.Atan2(turn.M31, turn.M33), MathF.Atan2(turn.M12, turn.M22))
            : (MathF.CopySign(MathF.PI / 2, sine), MathF.Atan2(-turn.M13, turn.M11), 0);
        return new Triple(x / PerDegree, y / PerDegree, z / PerDegree);
    }

    /// <summary>Where something with this box stands: on its foot, as large as its longest edge is to be.</summary>
    public static Matrix4x4 Of(Placement placement, Triple low, Triple high)
    {
        var (from, to) = (Vector(low), Vector(high));
        var size = to - from;
        var scale = Vector(placement.Stretch) * (placement.Size / Math.Max(size.X, Math.Max(size.Y, size.Z)));
        return Matrix4x4.CreateTranslation(-(from + to) / 2) * Matrix4x4.CreateScale(scale) * TurnOf(placement.Turn)
            * Matrix4x4.CreateTranslation(Vector(placement.Position) + new Vector3(0, size.Y * scale.Y / 2, 0));
    }

    /// <summary>From where a point of a model is in its file to where it is for nodes: from the middle of its foot, with its longest edge as 1.</summary>
    public static Matrix4x4 Home(Triple low, Triple high)
    {
        var (from, to) = (Vector(low), Vector(high));
        var (size, middle) = (to - from, (from + to) / 2);
        return Matrix4x4.CreateTranslation(-middle.X, -from.Y, -middle.Z) * Matrix4x4.CreateScale(1 / Math.Max(size.X, Math.Max(size.Y, size.Z)));
    }

    /// <summary>How something is placed that is made larger by a size, then turned and moved. It isn't stretched.</summary>
    public static Placement From(Matrix4x4 place, float size, Triple low, Triple high)
    {
        var (from, to) = (Vector(low), Vector(high));
        var box = (to - from) * size;
        var middle = Vector3.Transform((from + to) / 2 * size, place);
        return new Placement(new Triple(middle.X, middle.Y - (box.Y / 2), middle.Z), AnglesOf(place), Math.Max(box.X, Math.Max(box.Y, box.Z)));
    }

    public static Vector3 Vector(Triple value) => new(value.X, value.Y, value.Z);

    public static Triple Triple(Vector3 value) => new(value.X, value.Y, value.Z);

    /// <summary>A matrix from its sixteen numbers, row by row.</summary>
    public static Matrix4x4 Matrix(IReadOnlyList<float> rows) => new(
        rows[0], rows[1], rows[2], rows[3], rows[4], rows[5], rows[6], rows[7], rows[8], rows[9], rows[10], rows[11], rows[12], rows[13], rows[14], rows[15]);

    public static float[] Rows(Matrix4x4 matrix) =>
    [
        matrix.M11, matrix.M12, matrix.M13, matrix.M14, matrix.M21, matrix.M22, matrix.M23, matrix.M24,
        matrix.M31, matrix.M32, matrix.M33, matrix.M34, matrix.M41, matrix.M42, matrix.M43, matrix.M44,
    ];

    /// <summary>Six hexadecimal digits for a color in linear light.</summary>
    public static string Hex(Vector3 linear)
    {
        return $"{Channel(linear.X):x2}{Channel(linear.Y):x2}{Channel(linear.Z):x2}";

        static int Channel(float value) =>
            (int)MathF.Round(255 * (Math.Clamp(value, 0, 1) is var level && level <= 0.0031308f ? level * 12.92f : (1.055f * MathF.Pow(level, 1 / 2.4f)) - 0.055f));
    }

    /// <summary>The same color in linear light.</summary>
    public static Vector3 Linear(string hex)
    {
        var value = Convert.ToInt32(hex, 16);
        return Linear(new Vector3((value >> 16) & 255, (value >> 8) & 255, value & 255) / 255);
    }

    /// <summary>A color as screens have it, in linear light.</summary>
    public static Vector3 Linear(Vector3 color)
    {
        return new Vector3(Channel(color.X), Channel(color.Y), Channel(color.Z));

        static float Channel(float level) => level <= 0.04045f ? level / 12.92f : MathF.Pow((level + 0.055f) / 1.055f, 2.4f);
    }
}
