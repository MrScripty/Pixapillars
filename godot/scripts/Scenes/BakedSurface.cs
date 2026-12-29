using System.Numerics;
using System.Runtime.InteropServices;

namespace Pixapillars.Scenes;

/// <summary>What was drawn of a surface that is laid out flat, as four half floats for each pixel. The fourth says whether there was a surface.</summary>
/// <param name="Color">In linear light.</param>
/// <param name="Finish">How opaque it is, its roughness, and its metal.</param>
/// <param name="Glow">Its own light.</param>
/// <param name="Coat">The clear layer on top, and the roughness of that.</param>
/// <param name="Facing">Which way it faces, seen from the surface without its bumps.</param>
public sealed record DrawnSurface(byte[] Color, byte[] Finish, byte[] Glow, byte[] Coat, byte[] Facing);

/// <summary>
/// The images of a surface that is made of nodes, for programs that don't know those. What is the same everywhere is a number instead.
/// </summary>
public sealed record BakedSurface
{
    /// <summary>Smaller differences can't be seen.</summary>
    private const float Same = 1.5f / 255;

    /// <summary>Without its images, which get their names when they are saved.</summary>
    public UsdSurface Surface { get; private init; } = new();

    /// <summary>Four bytes for each pixel, as screens have colors, and with how opaque it is.</summary>
    public byte[]? Colors { get; private init; }

    /// <summary>Four bytes for each pixel: roughness in green, and metal in blue.</summary>
    public byte[]? Rough { get; private init; }

    public byte[]? Shine { get; private init; }

    public byte[]? Bumps { get; private init; }

    /// <summary>Whether each part of an image belongs to only one part of the surface, going by how much of it was covered.</summary>
    /// <param name="places">Where the points are in images.</param>
    /// <param name="corners">Which points are the triangles.</param>
    /// <param name="drawn">What was drawn that way.</param>
    public static bool IsLaidOut(IReadOnlyList<Vector2> places, IReadOnlyList<int> corners, DrawnSurface drawn)
    {
        const float Rim = 0.002f;
        if (places.Count == 0 || places.Any(place => !(place.X >= -Rim && place.Y >= -Rim && place.X <= 1 + Rim && place.Y <= 1 + Rim)))
        {
            return false;
        }

        var all = 0.0;
        for (var at = 0; at + 2 < corners.Count; at += 3)
        {
            var (a, b, c) = (places[corners[at]], places[corners[at + 1]], places[corners[at + 2]]);
            all += Math.Abs(((b.X - a.X) * (double)(c.Y - a.Y)) - ((b.Y - a.Y) * (double)(c.X - a.X))) / 2;
        }

        var pixels = Pixels(drawn.Color);
        var covered = 0;
        for (var at = 3; at < pixels.Length; at += 4)
        {
            covered += (float)pixels[at] > 0.5f ? 1 : 0;
        }

        // Thin triangles lie between the middles of pixels, so a little more than what is covered is fine.
        return covered > 0 && all <= (covered / (pixels.Length / 4.0) * 1.05) + 0.002;
    }

    /// <summary>Makes images of what was drawn, or null when nothing was.</summary>
    /// <param name="drawn">The surface.</param>
    /// <param name="size">How many pixels are in a row, and how many rows there are.</param>
    /// <param name="hasImages">Whether the places in it are those of images. Otherwise only means are taken.</param>
    /// <param name="cut">What is less opaque than this is a hole. At 0 it is glass.</param>
    public static BakedSurface? Of(DrawnSurface drawn, int size, bool hasImages, float cut)
    {
        var from = Nearest(Pixels(drawn.Color), size);
        if (from.Length == 0)
        {
            return null;
        }

        var (color, finish, glow, coat, facing) = (Mean(drawn.Color), Mean(drawn.Finish), Mean(drawn.Glow), Mean(drawn.Coat), Mean(drawn.Facing));
        var most = Math.Max(1, Math.Max(glow.High.X, Math.Max(glow.High.Y, glow.High.Z)));
        var hasHoles = hasImages && !IsSame(finish.Low.X, finish.High.X);
        var hasColors = hasHoles || (hasImages && !AreSame(color));
        var hasRough = hasImages && !(IsSame(finish.Low.Y, finish.High.Y) && IsSame(finish.Low.Z, finish.High.Z));
        var hasShine = hasImages && !AreSame(glow);
        return new BakedSurface
        {
            Colors = hasColors ? Image(drawn.Color, (pixel, at) => (Screen(pixel.X), Screen(pixel.Y), Screen(pixel.Z), Byte((float)Pixels(drawn.Finish)[at * 4]))) : null,
            Rough = hasRough ? Image(drawn.Finish, (pixel, _) => (0, Byte(pixel.Y), Byte(pixel.Z), 255)) : null,
            Shine = hasShine ? Image(drawn.Glow, (pixel, _) => (Screen(pixel.X / most), Screen(pixel.Y / most), Screen(pixel.Z / most), 255)) : null,
            Bumps = hasImages && !AreSame(facing) ? Image(drawn.Facing, (pixel, _) => (Byte(pixel.X), Byte(pixel.Y), Byte(pixel.Z), 255)) : null,
            Surface = new UsdSurface
            {
                Tint = hasColors ? Vector3.One : Vector3.Clamp(color.Mean, Vector3.Zero, Vector3.One),
                Roughness = hasRough ? 1 : Math.Clamp(finish.Mean.Y, 0, 1),
                Metallic = hasRough ? 1 : Math.Clamp(finish.Mean.Z, 0, 1),
                IsCutOut = hasHoles,
                Cut = cut,
                Opacity = hasHoles || finish.Mean.X > 1 - Same ? 1 : Math.Max(0, finish.Mean.X),
                ShineColor = hasShine ? new Vector3(most) : Vector3.Max(Vector3.Zero, glow.Mean),
                Coat = Math.Clamp(coat.Mean.X, 0, 1),
                CoatRoughness = Math.Clamp(coat.Mean.Y, 0, 1),
            },
        };

        (Vector3 Mean, Vector3 Low, Vector3 High) Mean(byte[] data)
        {
            var pixels = Pixels(data);
            var (sum, low, high) = (Vector3.Zero, new Vector3(float.MaxValue), new Vector3(float.MinValue));
            var count = 0;
            for (var at = 0; at < from.Length; at++)
            {
                if (from[at] == at)
                {
                    var pixel = Pixel(pixels, at);
                    (sum, low, high) = (sum + pixel, Vector3.Min(low, pixel), Vector3.Max(high, pixel));
                    count++;
                }
            }

            return (sum / count, low, high);
        }

        byte[] Image(byte[] data, Func<Vector3, int, (byte, byte, byte, byte)> made)
        {
            var result = new byte[from.Length * 4];
            for (var at = 0; at < from.Length; at++)
            {
                (result[at * 4], result[(at * 4) + 1], result[(at * 4) + 2], result[(at * 4) + 3]) = made(Pixel(Pixels(data), from[at]), from[at]);
            }

            return result;
        }
    }

    /// <summary>
    /// For each pixel the nearest one with a surface, which is the pixel itself where there is one. Otherwise what is between the parts
    /// would show at their rims. Empty when there is none at all.
    /// </summary>
    private static int[] Nearest(ReadOnlySpan<Half> pixels, int size)
    {
        var from = new int[size * size];
        var next = new Queue<int>();
        for (var at = 0; at < from.Length; at++)
        {
            from[at] = (float)pixels[(at * 4) + 3] > 0.5f ? at : -1;
            if (from[at] >= 0)
            {
                next.Enqueue(at);
            }
        }

        if (next.Count == 0)
        {
            return [];
        }

        while (next.TryDequeue(out var at))
        {
            var (x, y) = (at % size, at / size);
            Give(x - 1, y);
            Give(x + 1, y);
            Give(x, y - 1);
            Give(x, y + 1);

            void Give(int x, int y)
            {
                if (x >= 0 && y >= 0 && x < size && y < size && from[(y * size) + x] < 0)
                {
                    from[(y * size) + x] = from[at];
                    next.Enqueue((y * size) + x);
                }
            }
        }

        return from;
    }

    private static ReadOnlySpan<Half> Pixels(byte[] data) => MemoryMarshal.Cast<byte, Half>(data);

    private static Vector3 Pixel(ReadOnlySpan<Half> pixels, int at)
    {
        return new Vector3(Of(pixels[at * 4]), Of(pixels[(at * 4) + 1]), Of(pixels[(at * 4) + 2]));

        static float Of(Half value) => Half.IsFinite(value) ? (float)value : 0;
    }

    private static bool IsSame(float low, float high) => high - low <= Same;

    private static bool AreSame((Vector3 Mean, Vector3 Low, Vector3 High) found) => IsSame(found.Low.X, found.High.X) && IsSame(found.Low.Y, found.High.Y) && IsSame(found.Low.Z, found.High.Z);

    private static byte Byte(float value) => (byte)((Math.Clamp(value, 0, 1) * 255) + 0.5f);

    private static byte Screen(float value) => Byte(value <= 0.0031308f ? value * 12.92f : (1.055f * MathF.Pow(Math.Min(value, 1), 1 / 2.4f)) - 0.055f);
}
