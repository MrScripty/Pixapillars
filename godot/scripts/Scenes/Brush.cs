using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pixapillars.Scenes;

/// <summary>
/// The points a brush went through, in fractions of an image from its top
/// left. They may lie a little outside of it. In a file they are one text,
/// since there can be thousands.
/// </summary>
[JsonConverter(typeof(StrokePathConverter))]
public sealed class StrokePath
{
    public const int MostPoints = 20_000;
    private const float Lowest = -0.5f;
    private const float Span = 2;
    private readonly ushort[] _values;

    private StrokePath(ushort[] values) => _values = values;

    public int Count => _values.Length / 2;

    public (float X, float Y) this[int index] => (Fraction(_values[index * 2]), Fraction(_values[(index * 2) + 1]));

    public static StrokePath From(float x, float y) => new([Value(x), Value(y)]);

    /// <summary>The path with one more point, or the same when it can't get longer.</summary>
    public StrokePath To(float x, float y) => Count >= MostPoints ? this : new([.. _values, Value(x), Value(y)]);

    public bool StartsWith(StrokePath other) => _values.AsSpan().StartsWith(other._values);

    public override string ToString() => Convert.ToBase64String(MemoryMarshal.AsBytes(_values.AsSpan()));

    /// <summary>Returns null for a text that isn't a path.</summary>
    public static StrokePath? Read(string? text)
    {
        const int PointSize = 2 * sizeof(ushort);
        var bytes = new byte[(text?.Length ?? 0) / 4 * 3];
        return text is { Length: > 0 and <= (MostPoints * PointSize * 4 / 3) + 4 } && Convert.TryFromBase64String(text, bytes, out var length)
            && length > 0 && length % PointSize == 0 && length <= MostPoints * PointSize
            ? new StrokePath(MemoryMarshal.Cast<byte, ushort>(bytes.AsSpan(0, length)).ToArray())
            : null;
    }

    private static float Fraction(ushort value) => Lowest + (value * Span / ushort.MaxValue);

    private static ushort Value(float fraction) => (ushort)MathF.Round(Math.Clamp((fraction - Lowest) / Span, 0, 1) * ushort.MaxValue);
}

public sealed class StrokePathConverter : JsonConverter<StrokePath>
{
    public override StrokePath Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        (reader.TokenType == JsonTokenType.String ? StrokePath.Read(reader.GetString()) : null) ?? throw new JsonException("This isn't the path of a brush.");

    public override void Write(Utf8JsonWriter writer, StrokePath value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
}

/// <summary>One stroke of a brush that cuts parts of an image away or brings them back.</summary>
/// <param name="Keeps">Whether it brings back what was cut away.</param>
/// <param name="Size">Its radius, as a part of the longer edge of the image.</param>
/// <param name="MatchesColor">Whether it only takes what has about the color it began on.</param>
/// <param name="Path">Where it went.</param>
public sealed record BrushStroke(bool Keeps, float Size, bool MatchesColor, StrokePath Path)
{
    public const float Thinnest = 0.0001f;
    public const float Widest = 2;

    [JsonIgnore]
    public bool IsValid => Path is not null && Sound.Within(Size, Thinnest, Widest);

    /// <summary>Whether this is the other stroke, or the same stroke gone on.</summary>
    public bool Continues(BrushStroke other) => Path.StartsWith(other.Path) && this with { Path = other.Path } == other;
}

/// <summary>Draws strokes on a mask.</summary>
public static class MaskBrush
{
    /// <summary>The longest edge of a mask that is drawn on. More would hardly be seen in a scene.</summary>
    public const int LargestMask = 2048;

    /// <summary>How far a color may be from the one the stroke began on: up to the first it is taken fully, from the second on not at all.</summary>
    private const float Alike = 34;
    private const float Unlike = 50;
    private const int RowsAtOnce = 32;

    /// <summary>The size of the mask that strokes on an image of this size are drawn on.</summary>
    public static (int Width, int Height) SizeFor(int width, int height)
    {
        var scale = Math.Min(1, LargestMask / (float)Math.Max(width, height));
        return (Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(height * scale)));
    }

    /// <summary>The same mask with other proportions of pixels, or one that keeps everything when there is none yet.</summary>
    public static Mask Enlarge(Mask? mask, int width, int height)
    {
        var values = new byte[width * height];
        if (mask is null)
        {
            Array.Fill(values, (byte)255);
            return new Mask(values, width, height);
        }

        Parallel.For(0, height, y =>
        {
            for (var x = 0; x < width; x++)
            {
                values[(y * width) + x] = (byte)MathF.Round(mask.At((x + 0.5f) / width, (y + 0.5f) / height));
            }
        });
        return new Mask(values, width, height);
    }

    /// <summary>
    /// Draws strokes, one over the other. Drawing one at once or piece by
    /// piece comes to the same.
    /// </summary>
    /// <param name="mask">What is drawn on. Its values change.</param>
    /// <param name="rgb">The colors of the image in the size of the mask, for strokes that match them.</param>
    /// <param name="strokes">The strokes.</param>
    /// <param name="drawn">How many points of the first one were drawn before.</param>
    /// <param name="window">What of the painted image the mask is of. Without it, all.</param>
    public static void Draw(Mask mask, byte[]? rgb, IReadOnlyList<BrushStroke> strokes, int drawn = 0, Bounds? window = null)
    {
        var part = window ?? Bounds.All;
        if (strokes.Any(stroke => stroke.MatchesColor) && rgb?.Length != mask.Values.Length * 3)
        {
            throw new ArgumentException("The colors don't match the size.", nameof(rgb));
        }

        var begun = strokes.Select(stroke => stroke.MatchesColor ? ColorAt(mask, rgb!, stroke.Path[0]) : default).ToArray();

        // Strokes only matter to each other where they cover the same pixel, so parts of the mask can be drawn at the same time.
        Parallel.For(0, (mask.Height + RowsAtOnce - 1) / RowsAtOnce, band =>
        {
            var rows = (First: band * RowsAtOnce, Last: Math.Min(mask.Height, (band + 1) * RowsAtOnce) - 1);
            for (var index = 0; index < strokes.Count; index++)
            {
                var path = strokes[index].Path;
                var next = index == 0 ? drawn : 0;
                if (next == 0)
                {
                    Line(mask, rgb, strokes[index], begun[index], path[0], path[0], rows, part);
                }

                for (var point = Math.Max(1, next); point < path.Count; point++)
                {
                    Line(mask, rgb, strokes[index], begun[index], path[point - 1], path[point], rows, part);
                }
            }
        });
    }

    /// <summary>Draws a straight part of a stroke in some rows of the mask.</summary>
    private static void Line(
        Mask mask,
        byte[]? rgb,
        BrushStroke stroke,
        (float Red, float Green, float Blue) begun,
        (float X, float Y) from,
        (float X, float Y) to,
        (int First, int Last) rows,
        Bounds part)
    {
        // Places are those of the middles of pixels.
        var (scaleX, scaleY) = (mask.Width / part.Width, mask.Height / part.Height);
        var radius = Math.Max(0.5f, stroke.Size * Math.Max(scaleX, scaleY));
        var reach = radius + 1;
        var (fromX, fromY) = (((from.X - part.Left) * scaleX) - 0.5f, ((from.Y - part.Top) * scaleY) - 0.5f);
        var (alongX, alongY) = ((to.X - from.X) * scaleX, (to.Y - from.Y) * scaleY);
        var length = (alongX * alongX) + (alongY * alongY);
        var top = Math.Max(rows.First, (int)MathF.Floor(Math.Min(fromY, fromY + alongY) - reach));
        var bottom = Math.Min(rows.Last, (int)MathF.Ceiling(Math.Max(fromY, fromY + alongY) + reach));
        var left = Math.Max(0, (int)MathF.Floor(Math.Min(fromX, fromX + alongX) - reach));
        var right = Math.Min(mask.Width - 1, (int)MathF.Ceiling(Math.Max(fromX, fromX + alongX) + reach));
        var full = stroke.Keeps ? byte.MaxValue : byte.MinValue;
        for (var y = top; y <= bottom; y++)
        {
            for (var x = left; x <= right; x++)
            {
                var at = (y * mask.Width) + x;
                if (mask.Values[at] == full)
                {
                    // Mostly from the part of the stroke before.
                    continue;
                }

                var (awayX, awayY) = (x - fromX, y - fromY);
                var share = length > 0 ? Math.Clamp(((awayX * alongX) + (awayY * alongY)) / length, 0, 1) : 0;
                awayX -= alongX * share;
                awayY -= alongY * share;
                var cover = Math.Clamp(radius + 0.5f - MathF.Sqrt((awayX * awayX) + (awayY * awayY)), 0, 1);
                if (cover <= 0)
                {
                    continue;
                }

                if (stroke.MatchesColor)
                {
                    cover *= Likeness(rgb!, at, begun);
                }

                mask.Values[at] = stroke.Keeps
                    ? Math.Max(mask.Values[at], (byte)(255 * cover))
                    : Math.Min(mask.Values[at], (byte)(255 * (1 - cover)));
            }
        }
    }

    private static float Likeness(byte[] rgb, int at, (float Red, float Green, float Blue) color)
    {
        var away = Cutout.Distance(rgb[at * 3] - color.Red, rgb[(at * 3) + 1] - color.Green, rgb[(at * 3) + 2] - color.Blue);
        return Math.Clamp((Unlike - away) / (Unlike - Alike), 0, 1);
    }

    /// <summary>The color around a place, so that a single odd pixel under the pointer doesn't count.</summary>
    private static (float Red, float Green, float Blue) ColorAt(Mask mask, byte[] rgb, (float X, float Y) place)
    {
        var (middleX, middleY) = (Math.Clamp((int)(place.X * mask.Width), 0, mask.Width - 1), Math.Clamp((int)(place.Y * mask.Height), 0, mask.Height - 1));
        var (red, green, blue, count) = (0f, 0f, 0f, 0);
        for (var y = Math.Max(0, middleY - 1); y <= Math.Min(mask.Height - 1, middleY + 1); y++)
        {
            for (var x = Math.Max(0, middleX - 1); x <= Math.Min(mask.Width - 1, middleX + 1); x++)
            {
                var at = ((y * mask.Width) + x) * 3;
                (red, green, blue, count) = (red + rgb[at], green + rgb[at + 1], blue + rgb[at + 2], count + 1);
            }
        }

        return (red / count, green / count, blue / count);
    }
}
