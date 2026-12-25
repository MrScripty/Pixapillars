using System.Numerics;
using System.Text.Json.Serialization;

namespace Pixapillars.Scenes;

/// <summary>Puts what a model changed back into the image it was changed from.</summary>
public static class Retouch
{
    /// <summary>How wide the change fades out around the painted area, as a part of the longer edge.</summary>
    private const float Fade = 0.012f;

    /// <summary>The longest edge of the mask an area is painted on.</summary>
    public const int AreaEdge = 512;

    /// <summary>The painted area, 255 where the image is to change.</summary>
    public static Mask AreaOf(IReadOnlyList<BrushStroke> strokes, int width, int height)
    {
        var scale = Math.Min(1, AreaEdge / (float)Math.Max(width, height));
        var (across, down) = (Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(height * scale)));
        var mask = new Mask(new byte[across * down], across, down);
        MaskBrush.Draw(mask, null, strokes);
        return mask;
    }

    /// <summary>
    /// Mixes two images of one size, four bytes a pixel. Outside of the area the first stays as it
    /// was to the bit, and everywhere it keeps what is transparent.
    /// </summary>
    /// <param name="before">The image as it was.</param>
    /// <param name="changed">What the model made of it.</param>
    /// <param name="width">In pixels.</param>
    /// <param name="height">In pixels.</param>
    /// <param name="area">Where it is to change, or null for everywhere.</param>
    public static byte[] Blend(byte[] before, byte[] changed, int width, int height, Mask? area)
    {
        if (before.Length != width * height * 4 || changed.Length != before.Length)
        {
            throw new ArgumentException("The pixels don't match the size.", nameof(changed));
        }

        var soft = area is null ? null : Soften(area);
        var result = new byte[before.Length];
        Parallel.For(0, height, y =>
        {
            for (var x = 0; x < width; x++)
            {
                var at = ((y * width) + x) * 4;
                var share = soft?.At((x + 0.5f) / width, (y + 0.5f) / height) / 255 ?? 1;
                for (var channel = 0; channel < 3; channel++)
                {
                    result[at + channel] = (byte)MathF.Round(before[at + channel] + ((changed[at + channel] - before[at + channel]) * share));
                }

                result[at + 3] = before[at + 3];
            }
        });
        return result;
    }

    /// <summary>The same area with a border that fades outwards, so that all of what was painted changes.</summary>
    private static Mask Soften(Mask area)
    {
        var reach = Math.Max(1, (int)(Fade * Math.Max(area.Width, area.Height)));
        var spread = Pass(Pass(area.Values, area.Width, area.Height, reach, false, isSum: false), area.Width, area.Height, reach, true, isSum: false);
        return new Mask(Pass(Pass(spread, area.Width, area.Height, reach, false, isSum: true), area.Width, area.Height, reach, true, isSum: true), area.Width, area.Height);
    }

    /// <summary>Gives every pixel the most, or the average, of those beside or above and below it.</summary>
    private static byte[] Pass(byte[] values, int width, int height, int reach, bool isDown, bool isSum)
    {
        var result = new byte[values.Length];
        Parallel.For(0, height, y =>
        {
            for (var x = 0; x < width; x++)
            {
                var (most, sum) = (0, 0);
                for (var away = -reach; away <= reach; away++)
                {
                    var value = isDown ? values[(Math.Clamp(y + away, 0, height - 1) * width) + x] : values[(y * width) + Math.Clamp(x + away, 0, width - 1)];
                    most = Math.Max(most, value);
                    sum += value;
                }

                result[(y * width) + x] = (byte)(isSum ? sum / ((2 * reach) + 1) : most);
            }
        });
        return result;
    }
}

/// <summary>What of an image an object covers, in fractions from its top left.</summary>
public readonly record struct Bounds(float Left, float Top, float Right, float Bottom)
{
    public static readonly Bounds All = new(0, 0, 1, 1);

    [JsonIgnore]
    public float Width => Right - Left;

    [JsonIgnore]
    public float Height => Bottom - Top;

    /// <summary>Whether it is a box, and not absurdly far away or small.</summary>
    [JsonIgnore]
    public bool IsValid => Sound.Within(Left, -20, 20) && Sound.Within(Top, -20, 20) && Sound.Within(Width, 1e-4f, 40) && Sound.Within(Height, 1e-4f, 40);

    /// <summary>A place in the box, given in fractions of it.</summary>
    public (float X, float Y) At(float x, float y) => (Left + (x * Width), Top + (y * Height));

    /// <summary>A part of the box, given in fractions of it.</summary>
    public Bounds Part(Bounds part) => new(Left + (part.Left * Width), Top + (part.Top * Height), Left + (part.Right * Width), Top + (part.Bottom * Height));

    /// <summary>The smallest box around what a mask lets show, or all when it shows nothing.</summary>
    public static Bounds Of(Mask mask) => Find(mask, 128) ?? All;

    /// <summary>The smallest box around all pixels of at least a value, or null when there are none.</summary>
    public static Bounds? Find(Mask mask, byte least)
    {
        var (left, top, right, bottom) = (mask.Width, mask.Height, -1, -1);
        for (var y = 0; y < mask.Height; y++)
        {
            for (var x = 0; x < mask.Width; x++)
            {
                if (mask.Values[(y * mask.Width) + x] >= least)
                {
                    (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
                }
            }
        }

        return right < 0 ? null : new Bounds(left / (float)mask.Width, top / (float)mask.Height, (right + 1) / (float)mask.Width, (bottom + 1) / (float)mask.Height);
    }
}

/// <summary>Puts a 3D model where the image it was made from stood.</summary>
public static class Standing
{
    /// <summary>How far a foot may be from the floor, as a part of the size, and still stand on it.</summary>
    private const float Near = 0.02f;

    /// <param name="image">How the image stands.</param>
    /// <param name="aspect">The width of the image by its height.</param>
    /// <param name="covers">What of the image the object covers.</param>
    /// <param name="box">The size of the 3D model along its axes as it was made.</param>
    public static Placement For(Placement image, float aspect, Bounds covers, Triple box)
    {
        var (width, height) = (image.Size * Math.Min(1, aspect), image.Size * Math.Min(1, 1 / aspect));
        var size = (covers.Bottom - covers.Top) * height * Math.Max(box.X, Math.Max(box.Y, box.Z)) / box.Y;
        var isOnFloor = MathF.Abs(image.Position.Y) < Near * image.Size && image.Turn is { X: 0, Z: 0 };
        var away = new Vector3(
            (((covers.Left + covers.Right) / 2) - 0.5f) * width * image.Stretch.X,
            isOnFloor ? 0 : (1 - covers.Bottom) * height * image.Stretch.Y,
            0);
        const float Radians = MathF.PI / 180;
        away = Vector3.Transform(away, Quaternion.CreateFromYawPitchRoll(image.Turn.Y * Radians, image.Turn.X * Radians, image.Turn.Z * Radians));
        return image with
        {
            Size = Math.Clamp(size, Placement.Smallest, Placement.Largest),
            Position = image.Position + new Triple(away.X, away.Y, away.Z),
        };
    }

    /// <summary>Shows the 3D model in place of the image everywhere: in the scene and at every key of every shot.</summary>
    public static Scene Replace(Scene scene, string id, PictureName picture, float aspect, Bounds covers, Triple box) =>
        scene.Replace(id, placement => For(placement, aspect, covers, box)).With(
            piece => piece.Id == id,
            piece => piece with { Kind = PieceKind.Shape, Picture = picture, Cutout = 0, Strokes = [], Block = null });
}
