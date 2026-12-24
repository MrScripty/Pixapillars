using Pixapillars.Pumas;

namespace Pixapillars.Generation;

/// <summary>The size and length a model is asked for. Pumas names no upper limit for some models, so this keeps to what they are made for.</summary>
public sealed record VideoPlan(int Width, int Height, int Frames, int Fps)
{
    /// <summary>What models of today keep consistent. Longer ones mostly run out of memory.</summary>
    public const double LongestSeconds = 10;
    private const double UsualWidth = 768;
    private const double UsualHeight = 448;
    private const double UsualFps = 24;

    public double Seconds => Frames / (double)Fps;

    /// <summary>As many pixels as the model makes by itself, in this shape, and about this long.</summary>
    public static VideoPlan For(VideoModel model, double aspect, double seconds)
    {
        var area = (model.Width.Default ?? UsualWidth) * (model.Height.Default ?? UsualHeight);
        var width = Math.Sqrt(area * aspect);
        var fps = model.Fps?.Clamp(model.Fps.Default ?? UsualFps) ?? UsualFps;
        return new VideoPlan(
            (int)model.Width.Clamp(width),
            (int)model.Height.Clamp(width / aspect),
            (int)model.Frames.Clamp(Math.Clamp(seconds, 0, LongestSeconds) * fps),
            (int)Math.Round(fps));
    }
}
