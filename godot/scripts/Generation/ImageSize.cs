using Pixapillars.Pumas;

namespace Pixapillars.Generation;

public sealed record AspectRatio(string Name, int X, int Y)
{
    public static readonly IReadOnlyList<AspectRatio> Common =
    [
        new("1:1", 1, 1), new("4:3", 4, 3), new("3:2", 3, 2), new("16:9", 16, 9),
        new("3:4", 3, 4), new("2:3", 2, 3), new("9:16", 9, 16),
    ];

    public double Value => (double)X / Y;
}

/// <summary>Size presets are pixel areas, so every shape costs about the same time.</summary>
public sealed record SizePreset(string Name, int Edge)
{
    public static readonly IReadOnlyList<SizePreset> Common =
    [
        new("Draft", 512), new("Medium", 768), new("Standard", 1024), new("Large", 1536), new("Huge", 2048),
    ];
}

public static class ImageSize
{
    public static (int Width, int Height) For(ImageModel model, AspectRatio aspect, SizePreset preset)
    {
        var area = (double)preset.Edge * preset.Edge;
        var width = Math.Sqrt(area * aspect.Value);
        var height = width / aspect.Value;

        // Shrink both sides together when one would pass the model's limit.
        var scale = Math.Min(1, Math.Min(model.Width.Maximum / width, model.Height.Maximum / height));
        return ((int)model.Width.Clamp(width * scale), (int)model.Height.Clamp(height * scale));
    }

    public static (AspectRatio? Aspect, SizePreset? Preset) Match(ImageModel model, int width, int height)
    {
        foreach (var aspect in AspectRatio.Common)
        {
            foreach (var preset in SizePreset.Common)
            {
                if (For(model, aspect, preset) == (width, height))
                {
                    return (aspect, preset);
                }
            }
        }

        return (null, null);
    }
}
