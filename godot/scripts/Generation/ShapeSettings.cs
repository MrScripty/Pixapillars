using Pixapillars.Pumas;

namespace Pixapillars.Generation;

/// <summary>
/// The settings one 3D model is made with. Null means the model doesn't offer
/// the setting. Pumas always paints its models, so an untextured one is the
/// same job with the texture left out of the saved file.
/// </summary>
public sealed record ShapeSettings(int? Resolution, string? Background, string? Unwrap, string? TextureFormat, bool Textured = true)
{
    private const int UsualResolution = 1024;

    public static ShapeSettings DefaultsFor(ShapeModel model) => new(
        model.Resolution is { } resolution ? (int)resolution.Clamp(resolution.Default ?? UsualResolution) : null,
        model.Background?.Default,
        model.Unwrap?.Default,
        model.TextureFormat?.Default);

    /// <summary>Keeps what the model accepts and replaces the rest with its defaults.</summary>
    public ShapeSettings FitTo(ShapeModel model)
    {
        var defaults = DefaultsFor(model);
        return new ShapeSettings(
            model.Resolution is { } resolution ? (int)resolution.Clamp(Resolution ?? defaults.Resolution ?? UsualResolution) : null,
            model.Background.Allow(Background) ?? defaults.Background,
            model.Unwrap.Allow(Unwrap) ?? defaults.Unwrap,
            model.TextureFormat.Allow(TextureFormat) ?? defaults.TextureFormat,
            Textured);
    }
}
