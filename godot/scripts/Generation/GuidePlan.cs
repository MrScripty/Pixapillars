using Pixapillars.Pumas;
using Pixapillars.Scenes;

namespace Pixapillars.Generation;

/// <summary>The part of an asset's sheet to make a picture of, and how large that picture is.</summary>
public sealed record GuidePlan(Bounds Frame, int Width, int Height)
{
    /// <summary>Models get worse at longer strips.</summary>
    private const double Longest = 3;

    /// <summary>Plans a picture around a shape, in proportions and a size the model can make.</summary>
    /// <param name="model">The image model.</param>
    /// <param name="pixels">About how many pixels it is to have.</param>
    /// <param name="shape">The part of the sheet with the shape in it.</param>
    /// <param name="aspect">The width of the sheet by its height.</param>
    /// <param name="margin">The room around the shape, as a part of its longer edge.</param>
    public static GuidePlan For(ImageModel model, double pixels, Bounds shape, float aspect, float margin)
    {
        // In units in which the sheet is 1 high.
        var room = 2 * margin * Math.Max(shape.Width * aspect, shape.Height);
        var (width, height) = ((shape.Width * aspect) + room, shape.Height + room);
        var ratio = Math.Clamp(width / height, 1 / Longest, Longest);
        if (model.Reference is { } limits)
        {
            pixels = Math.Min(pixels, limits.Pixels);
        }

        var across = Math.Sqrt(pixels * ratio);
        var down = across / ratio;
        var most = (Width: Math.Min(model.Width.Maximum, model.Reference?.Edge ?? double.MaxValue), Height: Math.Min(model.Height.Maximum, model.Reference?.Edge ?? double.MaxValue));
        var scale = Math.Min(1, Math.Min(most.Width / across, most.Height / down));
        var size = (Width: (int)model.Width.Clamp(across * scale), Height: (int)model.Height.Clamp(down * scale));
        return new GuidePlan(Grown(shape, aspect, width, height, size.Width / (float)size.Height), size.Width, size.Height);
    }

    /// <summary>The same frame in the proportions of the picture that was really made.</summary>
    public static Bounds Fitted(Bounds frame, float aspect, int width, int height) => Grown(frame, aspect, frame.Width * aspect, frame.Height, width / (float)height);

    private static Bounds Grown(Bounds around, float aspect, float width, float height, float ratio)
    {
        (width, height) = width / height < ratio ? (height * ratio, height) : (width, width / ratio);
        var (x, y) = around.At(0.5f, 0.5f);
        return new Bounds(x - (width / aspect / 2), y - (height / 2), x + (width / aspect / 2), y + (height / 2));
    }
}

/// <summary>How the picture is to be made from what the model is shown.</summary>
public enum GuideWay
{
    /// <summary>The model makes pictures from words alone.</summary>
    Words,

    /// <summary>It is shown the shape, plain on a plain background.</summary>
    Shape,

    /// <summary>It is shown the scene with the shape painted in it.</summary>
    Scene,

    /// <summary>It is shown the scene, and a mask of where it may change.</summary>
    Mask,

    /// <summary>It is shown the object as it is seen from here.</summary>
    Object,
}

/// <summary>Tells an image model what to make for an asset, and how it is seen in the scene.</summary>
public static class GuideWords
{
    /// <summary>What the shape is painted with when it is shown alone. A color would show up in the picture.</summary>
    public const string ShapeColor = "5a5a5a";

    /// <summary>What is behind an asset that is cut out.</summary>
    public const string Background = "e2e2e2";

    private const string Alone = "The background is plain, even light grey with nothing else on it, no floor and no shadow";

    public static string For(GuideWay way, string prompt, string style, string color, Sight sight) => string.Join(' ', new[]
    {
        way switch
        {
            GuideWay.Shape => $"Turn the flat dark grey shape into this: {Ended(prompt)}",
            GuideWay.Scene => $"Replace the flat {color} shape in this scene with this: {Ended(prompt)}",
            GuideWay.Object => $"Draw this object again, as a finished picture: {Ended(prompt)}",
            _ => Ended(prompt),
        },
        Ended(style),
        way switch
        {
            GuideWay.Shape => "It fills exactly the outline of that shape, in the same place and size.",
            GuideWay.Scene => "It fills the outline of that shape. Everything else stays as it is. Its light, shadows and colors match the scene.",
            GuideWay.Mask => "It belongs in this scene, with the same light, shadows and colors.",
            GuideWay.Object => "It keeps its design, its materials and exactly the outline and angle it has here.",
            _ => "A single whole object that fills the picture.",
        },
        Ended(Seen(sight)),
        way is GuideWay.Scene or GuideWay.Mask ? string.Empty : Ended(Alone),
    }.Where(part => part.Length > 0));

    /// <summary>The perspective in words that photographers use.</summary>
    public static string Seen(Sight sight)
    {
        var degrees = Math.Round(Math.Abs(sight.Down) / 5) * 5;
        var height = sight.Down switch
        {
            > 65 => "Seen from almost straight above",
            > 25 => $"Seen from above, with the camera looking down at about {degrees} degrees",
            > 6 => $"Seen from slightly above, with the camera looking down at about {degrees} degrees",
            >= -6 => "Seen at its own height, with a level camera",
            >= -25 => $"Seen from slightly below, with the camera looking up at about {degrees} degrees",
            >= -65 => $"Seen from below, with the camera looking up at about {degrees} degrees",
            _ => "Seen from almost straight below",
        };
        return sight.Angle switch
        {
            > 50 => $"{height}, from very near with strong perspective",
            < 10 => $"{height}, from far away with flat perspective",
            _ => height,
        };
    }

    private static string Ended(string words)
    {
        words = words.Trim();
        return words.Length == 0 || words[^1] is '.' or '!' or '?' ? words : $"{words}.";
    }
}
