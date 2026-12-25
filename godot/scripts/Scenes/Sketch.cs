using System.Text.Json.Serialization;

namespace Pixapillars.Scenes;

/// <summary>One line of a pen on the picture of a shot.</summary>
/// <param name="Color">Six hexadecimal digits.</param>
/// <param name="Size">Its width, as a part of the height of the frame.</param>
/// <param name="Path">Where it went, in fractions of the frame.</param>
public sealed record SketchStroke(string Color, float Size, StrokePath Path)
{
    public const float Thinnest = 0.001f;
    public const float Widest = 0.2f;

    [JsonIgnore]
    public bool IsValid => Sound.IsColor(Color) && Sound.Within(Size, Thinnest, Widest) && Path is not null;
}

public static class Sketching
{
    /// <summary>The strokes without those that an eraser touches at a place.</summary>
    /// <param name="strokes">What is drawn.</param>
    /// <param name="x">Where the eraser is, in fractions of the frame.</param>
    /// <param name="y">The same from the top.</param>
    /// <param name="radius">How large it is, as a part of the height of the frame.</param>
    /// <param name="aspect">Width by height of the frame.</param>
    public static IReadOnlyList<SketchStroke> Erase(IReadOnlyList<SketchStroke> strokes, float x, float y, float radius, float aspect)
    {
        var left = strokes.Where(stroke => !Touches(stroke, x * aspect, y, radius + (stroke.Size / 2), aspect)).ToArray();
        return left.Length == strokes.Count ? strokes : left;
    }

    private static bool Touches(SketchStroke stroke, float x, float y, float radius, float aspect)
    {
        var last = Point(0);
        for (var index = 0; index < stroke.Path.Count; index++)
        {
            var next = Point(index);
            var (wayX, wayY) = (next.X - last.X, next.Y - last.Y);
            var length = (wayX * wayX) + (wayY * wayY);
            var along = length == 0 ? 0 : Math.Clamp((((x - last.X) * wayX) + ((y - last.Y) * wayY)) / length, 0, 1);
            var (awayX, awayY) = (last.X + (wayX * along) - x, last.Y + (wayY * along) - y);
            if ((awayX * awayX) + (awayY * awayY) <= radius * radius)
            {
                return true;
            }

            last = next;
        }

        return false;

        (float X, float Y) Point(int index) => (stroke.Path[index].X * aspect, stroke.Path[index].Y);
    }
}
